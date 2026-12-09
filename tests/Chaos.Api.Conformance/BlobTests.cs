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
    public async Task MultiPartUpload_RoundTrips_AndARangeCanCrossAChunkBoundary()
    {
        var a = await SeededAccount.CreateAsync();
        var bytes = RandomNumberGenerator.GetBytes((3 * 1024 * 1024) + 12345);
        var hash = Hash(bytes);
        using var start = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}", json: $$"""{"size":{{bytes.Length}}}""");
        var status = JsonDocument.Parse(await start.Content.ReadAsStringAsync()).RootElement;
        var partSize = status.GetProperty("partSize").GetInt32();
        var parts = status.GetProperty("partCount").GetInt32();
        await Assert.That(parts).IsEqualTo(4);
        for (var i = parts - 1; i >= 0; i--)
        {
            var part = bytes.AsSpan(i * partSize, Math.Min(partSize, bytes.Length - (i * partSize))).ToArray();
            using var put = await SendAsync(a, HttpMethod.Put, $"/v1/blobs/{hash}?part={i}", body: part);
            await Assert.That(put.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        }

        using var again = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}", json: $$"""{"size":{{bytes.Length}}}""");
        await Assert.That(JsonDocument.Parse(await again.Content.ReadAsStringAsync()).RootElement.GetProperty("received").GetArrayLength()).IsEqualTo(4);
        using var done = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}/complete");
        await Assert.That(done.StatusCode).IsEqualTo(HttpStatusCode.OK);

        using var whole = await SendAsync(a, HttpMethod.Get, $"/v1/blobs/{hash}");
        await Assert.That((await whole.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(bytes)).IsTrue();
        using var across = await SendAsync(a, HttpMethod.Get, $"/v1/blobs/{hash}", range: "bytes=1048000-2097800");
        await Assert.That(across.StatusCode).IsEqualTo(HttpStatusCode.PartialContent);
        await Assert.That((await across.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(bytes.AsSpan(1048000, 2097800 - 1048000 + 1))).IsTrue();
        using var tail = await SendAsync(a, HttpMethod.Get, $"/v1/blobs/{hash}", range: "bytes=-100");
        await Assert.That((await tail.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(bytes.AsSpan(bytes.Length - 100))).IsTrue();
    }

    /// <summary>
    /// Only against a Worker run by <c>wrangler dev</c>, where the bucket is a folder: set CHAOS_CONFORMANCE_R2_DIR to its <c>.wrangler/state/v3/r2/&lt;bucket&gt;/blobs</c>.
    /// A stored chunk that fails its tag must end the download short, never deliver the tampered bytes as a complete body.
    /// </summary>
    [Test]
    public async Task Download_OfATamperedChunk_NeverCompletes()
    {
        if (Environment.GetEnvironmentVariable("CHAOS_CONFORMANCE_R2_DIR") is not { Length: > 0 } folder)
        {
            return;
        }

        var a = await SeededAccount.CreateAsync();
        var bytes = RandomNumberGenerator.GetBytes((2 * 1024 * 1024) + 77);
        var hash = Hash(bytes);
        using var start = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}", json: $$"""{"size":{{bytes.Length}}}""");
        for (var i = 0; i < 3; i++)
        {
            var part = bytes.AsSpan(i * 1048576, Math.Min(1048576, bytes.Length - (i * 1048576))).ToArray();
            using var put = await SendAsync(a, HttpMethod.Put, $"/v1/blobs/{hash}?part={i}", body: part);
        }

        using var done = await SendAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}/complete");
        await Assert.That(done.StatusCode).IsEqualTo(HttpStatusCode.OK);

        // The second chunk of the sealed object is the newest file of exactly one chunk's stored size.
        var sealedChunk = new DirectoryInfo(folder).GetFiles().Where(f => f.Length == (1024 * 1024) + 28 && f.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-2))
            .OrderBy(f => f.LastWriteTimeUtc).ToList();
        await Assert.That(sealedChunk.Count).IsGreaterThanOrEqualTo(2);
        var target = sealedChunk[^1];
        var stored = await File.ReadAllBytesAsync(target.FullName);
        stored[500] ^= 0xFF;
        await File.WriteAllBytesAsync(target.FullName, stored);

        var complete = false;
        try
        {
            using var get = await SendAsync(a, HttpMethod.Get, $"/v1/blobs/{hash}");
            var body = await get.Content.ReadAsByteArrayAsync();
            complete = body.Length == bytes.Length;
        }
        catch (HttpRequestException)
        {
            // The connection was cut short: the expected outcome.
        }

        await Assert.That(complete).IsFalse();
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
