using System.Net;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>The desktop-facing account and sync v2 endpoints, as the desktop calls them.</summary>
[Conformance]
public sealed class SyncAccountTests
{
    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement.Clone();

    [Test]
    public async Task Account_ReturnsCanonicalIds_Devices_AndCounts()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, body) = await a.CallAsync(HttpMethod.Get, "/v1/account");

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        var json = Parse(body);
        await Assert.That(json.GetProperty("email").GetString()).IsEqualTo(a.Email);
        await Assert.That(json.GetProperty("devices").GetArrayLength()).IsEqualTo(1);
        await Assert.That(json.GetProperty("devices")[0].GetProperty("current").GetBoolean()).IsTrue();
        await Assert.That(json.GetProperty("canonical").GetProperty("inboxId").GetGuid()).IsEqualTo(a.InboxId);
    }

    [Test]
    public async Task Account_WithoutToken_IsUnauthorized()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync("/v1/account");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Bind_Again_KeepsTheFirstIds_AndReportsNotBound()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, body) = await a.CallAsync(HttpMethod.Post, "/v1/account/bind",
            System.Text.Json.JsonSerializer.Serialize(new { profileId = Guid.NewGuid(), personalSpaceId = Guid.NewGuid(), inboxId = Guid.NewGuid() }));

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        var json = Parse(body);
        await Assert.That(json.GetProperty("bound").GetBoolean()).IsFalse();
        await Assert.That(json.GetProperty("canonical").GetProperty("profileId").GetGuid()).IsEqualTo(a.ProfileId);
    }

    [Test]
    public async Task Bind_WithRepeatedIds_IsRejected()
    {
        var flow = new DesktopClient();
        var tokens = await flow.SignInAsync(Pages.Unique("bind"));
        using var http = Pages.NewBrowser();
        var same = Guid.NewGuid();
        using var request = flow.Api(HttpMethod.Post, "/v1/account/bind", tokens.AccessToken, new { profileId = same, personalSpaceId = same, inboxId = Guid.NewGuid() });
        using var response = await http.SendAsync(request);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Bind_IdsOfAnotherAccount_AreRefused()
    {
        var a = await SeededAccount.CreateAsync();
        var flow = new DesktopClient();
        var tokens = await flow.SignInAsync(Pages.Unique("bind2"));
        using var http = Pages.NewBrowser();
        using var request = flow.Api(HttpMethod.Post, "/v1/account/bind", tokens.AccessToken,
            new { profileId = a.ProfileId, personalSpaceId = Guid.NewGuid(), inboxId = Guid.NewGuid() });
        using var response = await http.SendAsync(request);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
    }

    [Test]
    public async Task Delete_WithoutTheConfirmationPhrase_IsRefused()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, body) = await a.CallAsync(HttpMethod.Delete, "/v1/account", """{"confirmation":"nope"}""");

        await Assert.That(status).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(body).Contains("confirmation-required");
    }

    [Test]
    public async Task Delete_WithPhrase_RemovesTheAccount_AndLaterCallsAreUnauthorized()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, _) = await a.CallAsync(HttpMethod.Delete, "/v1/account", """{"confirmation":"DELETE"}""");
        var (after, body) = await a.CallAsync(HttpMethod.Get, "/v1/account");

        await Assert.That(status).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(after).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(body).Contains("account-deleted");
    }

    [Test]
    public async Task RevokeDevice_ThenCall_SaysDeviceRevoked_AndUnknownIsNotFound()
    {
        var a = await SeededAccount.CreateAsync();
        var (missing, _) = await a.CallAsync(HttpMethod.Delete, $"/v1/devices/{Guid.NewGuid()}");
        var (revoked, _) = await a.CallAsync(HttpMethod.Delete, $"/v1/devices/{a.DeviceId}");
        var (after, body) = await a.CallAsync(HttpMethod.Get, "/v1/account");

        await Assert.That(missing).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(revoked).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(after).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(body).Contains("device-revoked");
    }

    [Test]
    public async Task Streams_ListsThePersonalStream_WithAHead()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, body) = await a.CallAsync(HttpMethod.Get, "/v2/streams");

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        var json = Parse(body);
        var streams = json.GetProperty("streams");
        await Assert.That(streams.GetArrayLength()).IsGreaterThanOrEqualTo(1);
        await Assert.That(streams[0].GetProperty("head").GetInt64()).IsGreaterThan(0L);
        await Assert.That(json.TryGetProperty("membershipVersion", out _)).IsTrue();
    }

    [Test]
    public async Task Push_WithoutProtocolHeader_IsRefused()
    {
        var a = await SeededAccount.CreateAsync();
        using var http = Pages.NewBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v2/sync/push") { Content = new StringContent("""{"changes":[]}""", System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", a.Token);
        using var response = await http.SendAsync(request);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await response.Content.ReadAsStringAsync()).Contains("protocol-unsupported");
    }

    [Test]
    public async Task Push_WithAnotherDevicesHeader_IsForbidden()
    {
        var a = await SeededAccount.CreateAsync();
        using var http = Pages.NewBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v2/sync/push") { Content = new StringContent("""{"changes":[]}""", System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", a.Token);
        request.Headers.TryAddWithoutValidation("Chaos-Protocol", "2");
        request.Headers.TryAddWithoutValidation("Chaos-Client-Schema", "4");
        request.Headers.TryAddWithoutValidation("Chaos-Device", Guid.NewGuid().ToString("D"));
        using var response = await http.SendAsync(request);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(await response.Content.ReadAsStringAsync()).Contains("device-mismatch");
    }

    [Test]
    public async Task Push_NotAJsonList_IsInvalid()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, body) = await a.CallAsync(HttpMethod.Post, "/v2/sync/push", "[1,2,3]");

        await Assert.That(status).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(body).Contains("invalid");
    }

    [Test]
    public async Task Push_AcceptsAChange_AndRepeatIsStillAccepted()
    {
        var a = await SeededAccount.CreateAsync();
        var change = SeededAccount.Change("tag", Guid.NewGuid().ToString("D"),
            ("create", new { OwnerProfileId = a.ProfileId.ToString("D"), CreatedAtUtc = SeededAccount.Now() }), ("name", new { Name = "conformance" }));

        var (first, firstBody) = await a.PushAsync(change);
        var (second, secondBody) = await a.PushAsync(change);

        await Assert.That(first).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(second).IsEqualTo(HttpStatusCode.OK);
        var one = Parse(firstBody);
        await Assert.That(one.GetProperty("accepted").GetArrayLength()).IsEqualTo(1);
        await Assert.That(one.GetProperty("accepted")[0].GetProperty("changeId").GetString()).IsEqualTo(change.ChangeId);
        await Assert.That(one.GetProperty("rejected").GetArrayLength()).IsEqualTo(0);
        await Assert.That(Parse(secondBody).GetProperty("rejected").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task Pull_ReturnsPushedChange_AndAfterTheHeadIsEmpty()
    {
        var a = await SeededAccount.CreateAsync();
        var tag = Guid.NewGuid().ToString("D");
        await a.PushAsync(SeededAccount.Change("tag", tag, ("create", new { OwnerProfileId = a.ProfileId.ToString("D"), CreatedAtUtc = SeededAccount.Now() }), ("name", new { Name = "pulled" })));
        var streams = Parse((await a.CallAsync(HttpMethod.Get, "/v2/streams")).Body);
        var stream = streams.GetProperty("streams")[0];
        var id = stream.GetProperty("id").GetGuid();
        var head = stream.GetProperty("head").GetInt64();

        var (status, body) = await a.CallAsync(HttpMethod.Get, $"/v2/sync/pull?stream={id}&after=0");
        var (_, tail) = await a.CallAsync(HttpMethod.Get, $"/v2/sync/pull?stream={id}&after={head}");

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(body).Contains(tag);
        await Assert.That(Parse(tail).GetProperty("changes").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task Pull_WithoutStream_IsInvalid_AndForeignStreamIsForbidden()
    {
        var a = await SeededAccount.CreateAsync();
        var (noStream, body) = await a.CallAsync(HttpMethod.Get, "/v2/sync/pull");
        var (foreign, foreignBody) = await a.CallAsync(HttpMethod.Get, $"/v2/sync/pull?stream={Guid.NewGuid()}&after=0");

        await Assert.That(noStream).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(body).Contains("invalid-stream");
        await Assert.That(foreign).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(foreignBody).Contains("not-member");
    }

    [Test]
    public async Task Snapshot_ListsEntitiesOfAKind_AndRejectsUnknownKinds()
    {
        var a = await SeededAccount.CreateAsync();
        var stream = a.PersonalSpaceId;
        var streams = Parse((await a.CallAsync(HttpMethod.Get, "/v2/streams")).Body).GetProperty("streams");
        var id = streams[0].GetProperty("id").GetGuid();

        var (status, body) = await a.CallAsync(HttpMethod.Get, $"/v2/sync/snapshot?stream={id}&kind=container");
        var (bad, badBody) = await a.CallAsync(HttpMethod.Get, $"/v2/sync/snapshot?stream={id}&kind=nonsense");

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(body).Contains(a.InboxId.ToString("D"));
        await Assert.That(bad).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(badBody).Contains("unknown-kind");
        _ = stream;
    }

    [Test]
    public async Task Presence_OnPersonalWork_IsAcceptedAndNotRecorded_AndBadStateIsRefused()
    {
        var a = await SeededAccount.CreateAsync();
        var account = Parse((await a.CallAsync(HttpMethod.Get, "/v1/account")).Body).GetProperty("id").GetGuid();
        var (ok, _) = await a.CallAsync(HttpMethod.Post, "/v2/presence",
            JsonSerializer.Serialize(new { spaceId = account, entityKind = "task", entityId = Guid.NewGuid().ToString("D"), state = "viewing" }));
        var (bad, badBody) = await a.CallAsync(HttpMethod.Post, "/v2/presence",
            JsonSerializer.Serialize(new { spaceId = account, entityKind = "task", entityId = "x", state = "dancing" }));

        await Assert.That(ok).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(bad).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(badBody).Contains("invalid-presence");
    }

    [Test]
    public async Task Presence_InASpaceYouAreNotIn_IsForbidden()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, body) = await a.CallAsync(HttpMethod.Post, "/v2/presence",
            JsonSerializer.Serialize(new { spaceId = Guid.NewGuid(), entityKind = "task", entityId = "x", state = "viewing" }));

        await Assert.That(status).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(body).Contains("not-member");
    }
}
