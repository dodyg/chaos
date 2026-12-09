using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>Blobs over <c>/v1/blobs</c>: start, put a part, complete, head, download and ranges. Uses the malware scanner the target is configured with.</summary>
[Conformance]
public sealed class BlobTests
{
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<HttpResponseMessage> SendAsync(SeededAccount a, HttpMethod method, string path, byte[]? body = null, string? json = null, string? range = null)
    {
        var http = Pages.NewBrowser();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", a.Token);
        request.Headers.TryAddWithoutValidation("Chaos-Protocol", "1");
        request.Headers.TryAddWithoutValidation("Chaos-Client-Schema", "4");
        request.Headers.TryAddWithoutValidation("Chaos-Device", a.DeviceId.ToString("D"));
        if (range is not null) request.Headers.TryAddWithoutValidation("Range", range);
        if (body is not null) request.Content = new ByteArrayContent(body);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await http.SendAsync(request);
    }

    private static async Task UploadAsync(SeededAccount a, byte[] bytes)
    {
        var hash = Hash(bytes);
        using var start = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}", json: $$"""{"size":{{bytes.Length}}}""");
        await Assert.That(start.StatusCode).IsEqualTo(HttpStatusCode.OK);
        using var part = await SendAsync(a, HttpMethod.Put, $"/v1/blobs/{hash}?part=0", body: bytes);
        await Assert.That(part.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        using var done = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}/complete");
        var text = await done.Content.ReadAsStringAsync();
        await Assert.That(done.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(JsonDocument.Parse(text).RootElement.GetProperty("state").GetString()).IsEqualTo("Clean");
    }

    [Test]
    public async Task Upload_Complete_Head_AndDownload_RoundTrip()
    {
        var a = await SeededAccount.CreateAsync();
        var bytes = Encoding.UTF8.GetBytes("hello conformance " + Guid.NewGuid());
        await UploadAsync(a, bytes);
        var hash = Hash(bytes);

        using var head = await SendAsync(a, HttpMethod.Head, $"/v1/blobs/{hash}");
        using var get = await SendAsync(a, HttpMethod.Get, $"/v1/blobs/{hash}");

        await Assert.That(head.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(head.Content.Headers.ContentLength).IsEqualTo((long)bytes.Length);
        await Assert.That(head.Headers.GetValues("X-Chaos-Blob-State").Single()).IsEqualTo("Clean");
        await Assert.That(await get.Content.ReadAsByteArrayAsync()).IsEquivalentTo(bytes);
    }

    [Test]
    public async Task Download_WithARange_ReturnsPartialContent_AndAnImpossibleRangeIs416()
    {
        var a = await SeededAccount.CreateAsync();
        var bytes = Encoding.UTF8.GetBytes("0123456789-" + Guid.NewGuid());
        await UploadAsync(a, bytes);
        var hash = Hash(bytes);

        using var partial = await SendAsync(a, HttpMethod.Get, $"/v1/blobs/{hash}", range: "bytes=2-5");
        using var impossible = await SendAsync(a, HttpMethod.Get, $"/v1/blobs/{hash}", range: "bytes=99999-");

        await Assert.That(partial.StatusCode).IsEqualTo(HttpStatusCode.PartialContent);
        await Assert.That(await partial.Content.ReadAsStringAsync()).IsEqualTo("2345");
        await Assert.That(partial.Content.Headers.ContentRange!.ToString()).IsEqualTo($"bytes 2-5/{bytes.Length}");
        await Assert.That((int)impossible.StatusCode).IsEqualTo(416);
    }

    [Test]
    public async Task Complete_WithWrongBytes_IsAHashMismatch()
    {
        var a = await SeededAccount.CreateAsync();
        var real = Encoding.UTF8.GetBytes("real " + Guid.NewGuid());
        var wrong = Encoding.UTF8.GetBytes("wrong" + Guid.NewGuid());
        var hash = Hash(real);
        using var start = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}", json: $$"""{"size":{{wrong.Length}}}""");
        using var part = await SendAsync(a, HttpMethod.Put, $"/v1/blobs/{hash}?part=0", body: wrong);
        using var done = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}/complete");

        await Assert.That((int)done.StatusCode).IsEqualTo(422);
        await Assert.That(await done.Content.ReadAsStringAsync()).Contains("hash-mismatch");
    }

    [Test]
    public async Task InvalidHash_IsBadRequest_AndUnknownBlobIsNotFound()
    {
        var a = await SeededAccount.CreateAsync();
        using var bad = await SendAsync(a, HttpMethod.Get, "/v1/blobs/NOT-A-HASH");
        using var missing = await SendAsync(a, HttpMethod.Get, $"/v1/blobs/{Hash([1, 2, 3, Guid.NewGuid().ToByteArray()[0]])}");
        using var noUpload = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{new string('a', 64)}/complete");

        await Assert.That(bad.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(noUpload.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task AnotherAccount_CannotSeeTheBlob()
    {
        var a = await SeededAccount.CreateAsync();
        var b = await SeededAccount.CreateAsync();
        var bytes = Encoding.UTF8.GetBytes("private " + Guid.NewGuid());
        await UploadAsync(a, bytes);

        using var theirs = await SendAsync(b, HttpMethod.Get, $"/v1/blobs/{Hash(bytes)}");

        await Assert.That(theirs.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Blobs_WithoutToken_AreUnauthorized()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync($"/v1/blobs/{new string('a', 64)}");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }
}
