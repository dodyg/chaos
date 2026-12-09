using System.Net;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>Shared spaces, members and invites over <c>/v2</c>.</summary>
[Conformance]
public sealed class SpaceTests
{
    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement.Clone();
    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static async Task<Guid> CreateSpaceAsync(SeededAccount owner, string name = "Team")
    {
        var id = Guid.NewGuid();
        var (status, body) = await owner.CallAsync(HttpMethod.Post, "/v2/spaces", Json(new { spaceId = id, name }));
        if (status != HttpStatusCode.OK) throw new InvalidOperationException($"Create space {(int)status}: {body}");
        return id;
    }

    private static async Task<string> InviteLinkAsync(SeededAccount owner, Guid space, short role = 2)
    {
        var (status, body) = await owner.CallAsync(HttpMethod.Post, $"/v2/spaces/{space}/invites", Json(new { role }));
        if (status != HttpStatusCode.OK) throw new InvalidOperationException($"Invite {(int)status}: {body}");
        var link = Parse(body).GetProperty("link").GetString()!;
        return Uri.UnescapeDataString(link[(link.LastIndexOf('/') + 1)..]);
    }

    [Test]
    public async Task CreateSpace_MakesTheCallerOwner_AndAppearsInStreams()
    {
        var owner = await SeededAccount.CreateAsync();
        var id = await CreateSpaceAsync(owner);
        var (status, body) = await owner.CallAsync(HttpMethod.Get, $"/v2/spaces/{id}/members");
        var streams = Parse((await owner.CallAsync(HttpMethod.Get, "/v2/streams")).Body).GetProperty("streams");

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        var members = Parse(body);
        await Assert.That(members.GetArrayLength()).IsEqualTo(1);
        await Assert.That(members[0].GetProperty("role").GetInt32()).IsEqualTo(1);
        await Assert.That(streams.EnumerateArray().Any(s => s.GetProperty("id").GetGuid() == id)).IsTrue();
    }

    [Test]
    public async Task Members_OfASpaceYouAreNotIn_AreForbidden()
    {
        var owner = await SeededAccount.CreateAsync();
        var other = await SeededAccount.CreateAsync();
        var id = await CreateSpaceAsync(owner);
        var (status, body) = await other.CallAsync(HttpMethod.Get, $"/v2/spaces/{id}/members");

        await Assert.That(status).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(body).Contains("not-member");
    }

    [Test]
    public async Task Invite_CanBeListed_AndRevoked_AndARevokedTokenCannotBeAccepted()
    {
        var owner = await SeededAccount.CreateAsync();
        var guest = await SeededAccount.CreateAsync();
        var id = await CreateSpaceAsync(owner);
        var token = await InviteLinkAsync(owner, id);
        var list = Parse((await owner.CallAsync(HttpMethod.Get, $"/v2/spaces/{id}/invites")).Body);
        var inviteId = list[0].GetProperty("id").GetGuid();

        var (revoked, _) = await owner.CallAsync(HttpMethod.Delete, $"/v2/spaces/{id}/invites/{inviteId}");
        var (accept, body) = await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token }));

        await Assert.That(list.GetArrayLength()).IsEqualTo(1);
        await Assert.That(revoked).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(accept).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(body).Contains("invite-");
    }

    [Test]
    public async Task AcceptInvite_AddsTheGuestAsEditor_AndTheGuestCanReadTheStream()
    {
        var owner = await SeededAccount.CreateAsync();
        var guest = await SeededAccount.CreateAsync();
        var id = await CreateSpaceAsync(owner);
        var token = await InviteLinkAsync(owner, id, role: 2);

        var (accept, _) = await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token }));
        var (pull, _) = await guest.CallAsync(HttpMethod.Get, $"/v2/sync/pull?stream={id}&after=0");
        var members = Parse((await owner.CallAsync(HttpMethod.Get, $"/v2/spaces/{id}/members")).Body);

        await Assert.That(accept).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(pull).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(members.GetArrayLength()).IsEqualTo(2);
    }

    [Test]
    public async Task AcceptInvite_WithGarbageToken_IsInvalid()
    {
        var guest = await SeededAccount.CreateAsync();
        var (status, _) = await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token = "not-a-token" }));
        var (blank, body) = await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token = " " }));

        await Assert.That((int)status).IsGreaterThanOrEqualTo(400);
        await Assert.That(blank).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(body).Contains("invite-invalid");
    }

    [Test]
    public async Task ChangeRole_AndRemove_AreOwnerOnly_AndTheOwnerCanDoThem()
    {
        var owner = await SeededAccount.CreateAsync();
        var guest = await SeededAccount.CreateAsync();
        var id = await CreateSpaceAsync(owner);
        await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token = await InviteLinkAsync(owner, id) }));
        var members = Parse((await owner.CallAsync(HttpMethod.Get, $"/v2/spaces/{id}/members")).Body);
        var guestMember = members.EnumerateArray().First(m => m.GetProperty("role").GetInt32() != 1).GetProperty("memberId").GetGuid();

        var (byGuest, _) = await guest.CallAsync(HttpMethod.Patch, $"/v2/spaces/{id}/members/{guestMember}", Json(new { role = 3 }));
        var (byOwner, _) = await owner.CallAsync(HttpMethod.Patch, $"/v2/spaces/{id}/members/{guestMember}", Json(new { role = 3 }));
        var (removed, _) = await owner.CallAsync(HttpMethod.Delete, $"/v2/spaces/{id}/members/{guestMember}");
        var (after, afterBody) = await guest.CallAsync(HttpMethod.Get, $"/v2/sync/pull?stream={id}&after=0");

        await Assert.That(byGuest).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(byOwner).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(removed).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(after).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(afterBody).Contains("not-member");
    }

    [Test]
    public async Task Leave_RemovesTheGuest_ButTheOwnerCannotLeave()
    {
        var owner = await SeededAccount.CreateAsync();
        var guest = await SeededAccount.CreateAsync();
        var id = await CreateSpaceAsync(owner);
        await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token = await InviteLinkAsync(owner, id) }));

        var (ownerLeave, _) = await owner.CallAsync(HttpMethod.Post, $"/v2/spaces/{id}/leave");
        var (guestLeave, _) = await guest.CallAsync(HttpMethod.Post, $"/v2/spaces/{id}/leave");
        var (after, _) = await guest.CallAsync(HttpMethod.Get, $"/v2/sync/pull?stream={id}&after=0");

        await Assert.That(ownerLeave).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(guestLeave).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(after).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task DeleteSpace_IsOwnerOnly_AndRestoreBringsItBack()
    {
        var owner = await SeededAccount.CreateAsync();
        var guest = await SeededAccount.CreateAsync();
        var id = await CreateSpaceAsync(owner);
        await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token = await InviteLinkAsync(owner, id) }));

        var (byGuest, _) = await guest.CallAsync(HttpMethod.Delete, $"/v2/spaces/{id}");
        var (deleted, _) = await owner.CallAsync(HttpMethod.Delete, $"/v2/spaces/{id}");
        var (restored, _) = await owner.CallAsync(HttpMethod.Post, $"/v2/spaces/{id}/restore");

        await Assert.That(byGuest).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(deleted).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(restored).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task InvitePage_AsksUnauthenticatedVisitorsToSignIn()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync("/invite/some-token");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await response.Content.ReadAsStringAsync()).Contains("sign", StringComparison.OrdinalIgnoreCase)).IsTrue();
    }

    [Test]
    public async Task V2Endpoints_RequireTheProtocolHeader()
    {
        var owner = await SeededAccount.CreateAsync();
        using var http = Pages.NewBrowser();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v2/spaces") { Content = new StringContent(Json(new { spaceId = Guid.NewGuid(), name = "x" }), System.Text.Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", owner.Token);
        using var response = await http.SendAsync(request);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }
}
