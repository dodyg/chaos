using System.Net;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>Reads server-sent events: the first <c>data:</c> lines of a stream, with a time limit.</summary>
internal static class Sse
{
    public static async Task<IReadOnlyList<string>> ReadAsync(HttpClient http, HttpRequestMessage request, int wanted, Func<Task>? afterFirst = null, int seconds = 15)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"The event stream answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(cancel.Token)}");
        }

        if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
        {
            throw new InvalidOperationException("The stream is not text/event-stream: " + response.Content.Headers.ContentType);
        }

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancel.Token));
        var data = new List<string>();
        try
        {
            while (data.Count < wanted && await reader.ReadLineAsync(cancel.Token) is { } line)
            {
                if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    data.Add(line["data:".Length..].Trim());
                    if (data.Count == 1 && afterFirst is not null) await afterFirst();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }

        return data;
    }
}

/// <summary>The v1 sync endpoints (account stream only) and the event streams of both sync versions and the PWA.</summary>
[Conformance]
public sealed class SyncV1AndEventsTests
{
    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement.Clone();

    private static RawChange Tag(SeededAccount a, string name) =>
        SeededAccount.Change("tag", Guid.NewGuid().ToString("D"), ("create", new { OwnerProfileId = a.ProfileId.ToString("D"), CreatedAtUtc = SeededAccount.Now() }), ("name", new { Name = name }));

    private static async Task<(HttpStatusCode Status, string Body)> V1Async(SeededAccount a, HttpMethod method, string path, string? json = null)
    {
        using var http = Pages.NewBrowser();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", a.Token);
        request.Headers.TryAddWithoutValidation("Chaos-Protocol", "1");
        request.Headers.TryAddWithoutValidation("Chaos-Client-Schema", "4");
        request.Headers.TryAddWithoutValidation("Chaos-Device", a.DeviceId.ToString("D"));
        if (json is not null) request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static HttpRequestMessage Stream(SeededAccount a, string path, string protocol)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", a.Token);
        request.Headers.TryAddWithoutValidation("Chaos-Protocol", protocol);
        request.Headers.TryAddWithoutValidation("Chaos-Client-Schema", "4");
        request.Headers.TryAddWithoutValidation("Chaos-Device", a.DeviceId.ToString("D"));
        return request;
    }

    [Test]
    public async Task V1Push_AcceptsAChangeAsAListOfIds_AndPullReturnsIt()
    {
        var a = await SeededAccount.CreateAsync();
        var change = Tag(a, "v1 tag");

        var (status, body) = await V1Async(a, HttpMethod.Post, "/v1/sync/push", JsonSerializer.Serialize(new { changes = new[] { change } }));
        var (pull, pulled) = await V1Async(a, HttpMethod.Get, "/v1/sync/pull?after=0");

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        var json = Parse(body);
        await Assert.That(json.GetProperty("accepted")[0].GetString()).IsEqualTo(change.ChangeId);
        await Assert.That(json.GetProperty("rejected").GetArrayLength()).IsEqualTo(0);
        await Assert.That(pull).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(pulled).Contains(change.Key);
    }

    [Test]
    public async Task V1Pull_AfterTheHead_IsEmpty_AndPageFieldsArePresent()
    {
        var a = await SeededAccount.CreateAsync();
        var (_, first) = await V1Async(a, HttpMethod.Get, "/v1/sync/pull?after=0");
        var next = Parse(first).GetProperty("next").GetInt64();

        var (status, body) = await V1Async(a, HttpMethod.Get, $"/v1/sync/pull?after={next}");

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        var json = Parse(body);
        await Assert.That(json.GetProperty("changes").GetArrayLength()).IsEqualTo(0);
        await Assert.That(json.GetProperty("more").GetBoolean()).IsFalse();
        await Assert.That(json.GetProperty("snapshotRequired").GetBoolean()).IsFalse();
    }

    [Test]
    public async Task V1Snapshot_ListsAKind_AndRejectsUnknownOrMissingKinds()
    {
        var a = await SeededAccount.CreateAsync();

        var (ok, body) = await V1Async(a, HttpMethod.Get, "/v1/sync/snapshot?kind=container");
        var (bad, badBody) = await V1Async(a, HttpMethod.Get, "/v1/sync/snapshot?kind=nonsense");
        var (none, _) = await V1Async(a, HttpMethod.Get, "/v1/sync/snapshot");

        await Assert.That(ok).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(body).Contains(a.InboxId.ToString("D"));
        await Assert.That(bad).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(badBody).Contains("unknown-kind");
        await Assert.That(none).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task V1_RejectsTheV2Marker_AndAMissingToken()
    {
        var a = await SeededAccount.CreateAsync();
        using var http = Pages.NewBrowser();
        using var wrongProtocol = Stream(a, "/v1/sync/pull?after=0", "2");
        using var noToken = new HttpRequestMessage(HttpMethod.Get, "/v1/sync/pull?after=0");
        using var wrong = await http.SendAsync(wrongProtocol);
        using var anonymous = await http.SendAsync(noToken);

        await Assert.That(wrong.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(anonymous.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task CalendarCache_WithoutToken_IsUnauthorized_AndAnEmptyBodyIsNotAccepted()
    {
        var a = await SeededAccount.CreateAsync();
        using var http = Pages.NewBrowser();
        using var anonymous = await http.PostAsync("/v1/sync/calendar-cache", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        var (status, _) = await V1Async(a, HttpMethod.Post, "/v1/sync/calendar-cache", "{}");

        await Assert.That(anonymous.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That((int)status).IsGreaterThanOrEqualTo(400);
        await Assert.That((int)status).IsLessThan(500);
    }

    [Test]
    public async Task V1Events_SendTheCurrentSequence_ThenOneForEachPush()
    {
        var a = await SeededAccount.CreateAsync();
        using var http = Pages.NewBrowser();
        using var request = Stream(a, "/v1/sync/events", "1");

        var events = await Sse.ReadAsync(http, request, wanted: 2, afterFirst: async () => await a.PushAsync(Tag(a, "wake")));

        await Assert.That(events.Count).IsEqualTo(2);
        var first = Parse(events[0]).GetProperty("seq").GetInt64();
        await Assert.That(Parse(events[1]).GetProperty("seq").GetInt64()).IsGreaterThan(first);
    }

    [Test]
    public async Task V2Events_StartWithEachStreamHeadAndTheMembershipVersion_ThenWakeOnPush()
    {
        var a = await SeededAccount.CreateAsync();
        using var http = Pages.NewBrowser();
        using var request = Stream(a, "/v2/sync/events", "2");

        var events = await Sse.ReadAsync(http, request, wanted: 3, afterFirst: async () => await a.PushAsync(Tag(a, "wake v2")));

        await Assert.That(events.Count).IsEqualTo(3);
        await Assert.That(events.Any(e => Parse(e).TryGetProperty("membership", out _))).IsTrue();
        var heads = events.Select(Parse).Where(e => e.TryGetProperty("stream", out _)).ToArray();
        await Assert.That(heads.Length).IsGreaterThanOrEqualTo(1);
        await Assert.That(heads[0].GetProperty("stream").GetGuid()).IsNotEqualTo(Guid.Empty);
    }

    [Test]
    public async Task V2Events_ForAForeignStream_AreForbidden()
    {
        var a = await SeededAccount.CreateAsync();
        using var http = Pages.NewBrowser();
        using var request = Stream(a, $"/v2/sync/events?stream={Guid.NewGuid()}", "2");
        using var response = await http.SendAsync(request);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task Events_WithoutAToken_AreUnauthorized()
    {
        using var http = Pages.NewBrowser();
        using var v1 = await http.GetAsync("/v1/sync/events");
        using var v2 = await http.GetAsync("/v2/sync/events");

        await Assert.That(v1.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(v2.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task WebEvents_SendATickFirst_AndAnotherAfterAChange()
    {
        var account = await SeededAccount.CreateAsync();
        using var web = await WebClient.SignInAsync(account.Email);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/web/events?device={web.Session.DeviceId:D}");
        request.Headers.Add("Chaos-Web-Device", web.Session.DeviceId.ToString("D"));

        var events = await Sse.ReadAsync(web.Browser, request, wanted: 2, afterFirst: async () => await account.PushAsync(Tag(account, "web wake")));

        await Assert.That(events.Count).IsEqualTo(2);
        await Assert.That(events[0]).IsEqualTo("0");
        await Assert.That(long.Parse(events[1])).IsGreaterThan(0L);
    }

    [Test]
    public async Task WebEvents_WithoutSession_AreUnauthorized_AndAWrongDeviceConflicts()
    {
        using var anonymous = Pages.NewBrowser();
        using var refused = await anonymous.GetAsync($"/v1/web/events?device={Guid.NewGuid():D}");
        using var web = await WebClient.SeededAsync();
        using var wrong = await web.Browser.GetAsync($"/v1/web/events?device={Guid.NewGuid():D}");

        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(wrong.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
    }
}
