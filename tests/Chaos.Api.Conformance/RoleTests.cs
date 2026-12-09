using System.Net;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>What each role in a shared space may and may not do: the wrong-role (403) cases.</summary>
[Conformance]
public sealed class RoleTests
{
    private const short Editor = 2;
    private const short Viewer = 3;

    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement.Clone();
    private static string Json(object value) => JsonSerializer.Serialize(value);

    private sealed record Team(SeededAccount Owner, SeededAccount Guest, Guid Space);

    private static async Task<Team> TeamAsync(short role)
    {
        var owner = await SeededAccount.CreateAsync();
        var guest = await SeededAccount.CreateAsync();
        var space = Guid.NewGuid();
        var created = await owner.CallAsync(HttpMethod.Post, "/v2/spaces", Json(new { spaceId = space, name = "Roles" }));
        if (created.Status != HttpStatusCode.OK) throw new InvalidOperationException($"Space {(int)created.Status}: {created.Body}");
        var invite = await owner.CallAsync(HttpMethod.Post, $"/v2/spaces/{space}/invites", Json(new { role }));
        var link = Parse(invite.Body).GetProperty("link").GetString()!;
        var token = Uri.UnescapeDataString(link[(link.LastIndexOf('/') + 1)..]);
        var accepted = await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token }));
        if (accepted.Status != HttpStatusCode.OK) throw new InvalidOperationException($"Accept {(int)accepted.Status}: {accepted.Body}");
        return new Team(owner, guest, space);
    }

    private static RawChange List(Guid space, string name) =>
        SeededAccount.Change("container", Guid.NewGuid().ToString("D"),
            ("create", new { SpaceId = space.ToString("D"), Kind = 1L, IsInbox = 0L, CreatedAtUtc = SeededAccount.Now() }),
            ("name", new { Name = name }), ("position", new { Position = 1L }));

    private static async Task<string?> RejectionAsync(SeededAccount who, RawChange change)
    {
        var (status, body) = await who.PushAsync(change);
        if (status != HttpStatusCode.OK) throw new InvalidOperationException($"Push {(int)status}: {body}");
        var rejected = Parse(body).GetProperty("rejected");
        return rejected.GetArrayLength() == 0 ? null : rejected[0].GetProperty("reason").GetString();
    }

    [Test]
    public async Task Viewer_CannotPushAList_ButAnEditorCan()
    {
        var viewer = await TeamAsync(Viewer);
        var editor = await TeamAsync(Editor);

        var byViewer = await RejectionAsync(viewer.Guest, List(viewer.Space, "Viewer list"));
        var byEditor = await RejectionAsync(editor.Guest, List(editor.Space, "Editor list"));

        await Assert.That(byViewer).IsEqualTo("forbidden");
        await Assert.That(byEditor).IsNull();
    }

    [Test]
    public async Task Editor_CannotPurge_ButTheOwnerCan()
    {
        var team = await TeamAsync(Editor);
        var list = List(team.Space, "To purge");
        await team.Owner.PushAsync(list);
        var purge = new RawChange(Guid.NewGuid().ToString("D"), "container", list.Key, "purge", new Dictionary<string, RawGroup>());

        var byEditor = await RejectionAsync(team.Guest, purge);
        var byOwner = await RejectionAsync(team.Owner, purge with { ChangeId = Guid.NewGuid().ToString("D") });

        await Assert.That(byEditor).IsEqualTo("forbidden");
        await Assert.That(byOwner).IsNull();
    }

    [Test]
    public async Task ASharedSpace_CannotBeDeletedThroughASyncChange()
    {
        var team = await TeamAsync(Editor);
        var delete = SeededAccount.Change("space", team.Space.ToString("D"), ("deleted", new { DeletedAtUtc = SeededAccount.Now() }));

        var byOwner = await RejectionAsync(team.Owner, delete);

        await Assert.That(byOwner).IsEqualTo("forbidden");
    }

    [Test]
    public async Task Editor_CannotListOrRevokeInvites_Or_ChangeRoles()
    {
        var team = await TeamAsync(Editor);
        var invites = await team.Owner.CallAsync(HttpMethod.Get, $"/v2/spaces/{team.Space}/invites");
        var inviteId = Parse(invites.Body)[0].GetProperty("id").GetGuid();

        var list = await team.Guest.CallAsync(HttpMethod.Get, $"/v2/spaces/{team.Space}/invites");
        var revoke = await team.Guest.CallAsync(HttpMethod.Delete, $"/v2/spaces/{team.Space}/invites/{inviteId}");
        var ownerId = Parse((await team.Guest.CallAsync(HttpMethod.Get, $"/v2/spaces/{team.Space}/members")).Body)
            .EnumerateArray().First(m => m.GetProperty("role").GetInt32() == 1).GetProperty("memberId").GetGuid();
        var demote = await team.Guest.CallAsync(HttpMethod.Patch, $"/v2/spaces/{team.Space}/members/{ownerId}", Json(new { role = Viewer }));

        await Assert.That(list.Status).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(revoke.Status).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(demote.Status).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task Viewer_CannotCreateAnInvite_Or_MoveTasksIn()
    {
        var team = await TeamAsync(Viewer);

        var invite = await team.Guest.CallAsync(HttpMethod.Post, $"/v2/spaces/{team.Space}/invites", Json(new { role = Viewer }));
        var move = await team.Guest.CallAsync(HttpMethod.Post, $"/v2/spaces/{team.Space}/moves", Json(new { moveId = Guid.NewGuid(), containerId = Guid.NewGuid() }));

        await Assert.That(invite.Status).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(move.Status).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task NonMember_CannotListInvites_Move_Or_ChangeAgents()
    {
        var team = await TeamAsync(Editor);
        var stranger = await SeededAccount.CreateAsync();

        var invites = await stranger.CallAsync(HttpMethod.Get, $"/v2/spaces/{team.Space}/invites");
        var move = await stranger.CallAsync(HttpMethod.Post, $"/v2/spaces/{team.Space}/moves", Json(new { moveId = Guid.NewGuid(), containerId = Guid.NewGuid() }));
        var agent = await stranger.CallAsync(HttpMethod.Post, $"/v2/spaces/{team.Space}/agents", Json(new { agentId = Guid.NewGuid() }));

        await Assert.That(invites.Status).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(move.Status).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((int)agent.Status).IsGreaterThanOrEqualTo(400);
        await Assert.That((int)agent.Status).IsLessThan(500);
    }

    [Test]
    public async Task Editor_CannotAddAnAgent_ToTheSpace()
    {
        var team = await TeamAsync(Editor);
        await team.Owner.PushAsync(SeededAccount.Change("space", team.Space.ToString("D"), ("settings", new { AgentsAllowed = 1L })));
        var made = await team.Guest.CallAsync(HttpMethod.Post, "/v2/agents", Json(new { name = "Guest agent" }));
        var agent = Parse(made.Body).GetProperty("id").GetGuid();

        var add = await team.Guest.CallAsync(HttpMethod.Post, $"/v2/spaces/{team.Space}/agents", Json(new { agentId = agent }));

        await Assert.That(add.Status).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(add.Body).Contains("forbidden");
    }

    [Test]
    public async Task Presence_ByAMember_IsAccepted_AfterLeavingItIsForbidden()
    {
        var team = await TeamAsync(Viewer);
        var report = Json(new { spaceId = team.Space, entityKind = "task", entityId = Guid.NewGuid().ToString("D"), state = "viewing" });

        var member = await team.Guest.CallAsync(HttpMethod.Post, "/v2/presence", report);
        await team.Guest.CallAsync(HttpMethod.Post, $"/v2/spaces/{team.Space}/leave");
        var left = await team.Guest.CallAsync(HttpMethod.Post, "/v2/presence", report);

        await Assert.That(member.Status).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(left.Status).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task Blobs_ForAStreamYouAreNotIn_AreNotFound()
    {
        var team = await TeamAsync(Editor);
        var stranger = await SeededAccount.CreateAsync();
        var hash = new string('b', 64);
        var (status, _) = await stranger.CallAsync(HttpMethod.Post, $"/v1/blobs/{hash}?stream={team.Space}", """{"size":3}""");

        await Assert.That(status).IsEqualTo(HttpStatusCode.NotFound);
    }
}
