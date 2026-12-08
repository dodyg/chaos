using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>The web app on a shared space: what an editor sees and changes, and what a viewer and a non-member cannot.</summary>
[Conformance]
public sealed class WebSharedTests
{
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement.Clone();

    private sealed record Shared(SeededAccount Owner, SeededAccount Guest, Guid Space, Guid List, Guid Task, string Title);

    /// <summary>An owner with a shared space holding one list and one task; the guest joined with the given role.</summary>
    private static async Task<Shared> SharedAsync(short role)
    {
        var owner = await SeededAccount.CreateAsync();
        var guest = await SeededAccount.CreateAsync();
        var space = Guid.NewGuid();
        var created = await owner.CallAsync(HttpMethod.Post, "/v2/spaces", Json(new { spaceId = space, name = "Shared web" }));
        if (created.Status != HttpStatusCode.OK) throw new InvalidOperationException($"Space {(int)created.Status}: {created.Body}");

        var list = Guid.NewGuid();
        var task = Guid.NewGuid();
        var title = "Shared " + Guid.NewGuid().ToString("N")[..8];
        var pushed = await owner.PushAsync(
            SeededAccount.Change("container", list.ToString("D"),
                ("create", new { SpaceId = space.ToString("D"), Kind = 1L, IsInbox = 0L, CreatedAtUtc = SeededAccount.Now() }),
                ("name", new { Name = "Shared list" }), ("position", new { Position = 1L })),
            SeededAccount.Change("task", task.ToString("D"),
                ("create", new { SpaceId = space.ToString("D"), CreatedAtUtc = SeededAccount.Now(), RecurrenceOccurrenceKey = (string?)null }),
                ("title", new { Title = title }),
                ("notes", new { Notes = "" }),
                ("place", new { ContainerId = list.ToString("D"), SectionId = (string?)null }),
                ("status", new { Status = 1L, CustomStateId = (string?)null, CompletedAtUtc = (string?)null, CancelledAtUtc = (string?)null }),
                ("position", new { Position = 0L }),
                ("priority", new { Priority = 2L }),
                ("estimate", new { EstimateMinutes = (long?)null }),
                ("category", new { CapacityCategory = 0L }),
                ("planned", new { PlannedDate = (string?)null, PlannedTime = (string?)null, PlannedZoneId = (string?)null }),
                ("due", new { DueDate = (string?)null, DueTime = (string?)null, DueZoneId = (string?)null }),
                ("deleted", new { DeletedAtUtc = (string?)null })));
        if (pushed.Status != HttpStatusCode.OK || Parse(pushed.Body).GetProperty("rejected").GetArrayLength() != 0)
            throw new InvalidOperationException($"Push {(int)pushed.Status}: {pushed.Body}");

        var invite = await owner.CallAsync(HttpMethod.Post, $"/v2/spaces/{space}/invites", Json(new { role }));
        var link = Parse(invite.Body).GetProperty("link").GetString()!;
        var token = Uri.UnescapeDataString(link[(link.LastIndexOf('/') + 1)..]);
        var accepted = await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token }));
        if (accepted.Status != HttpStatusCode.OK) throw new InvalidOperationException($"Accept {(int)accepted.Status}: {accepted.Body}");
        return new Shared(owner, guest, space, list, task, title);
    }

    [Test]
    public async Task Editor_SeesTheSharedList_AndItsTasks_WithTheSpaceId()
    {
        var s = await SharedAsync(2);
        using var web = await WebClient.SignInAsync(s.Guest.Email);

        var lists = await web.GetJsonAsync("/lists");
        using var tasks = await web.GetAsync($"/lists/{s.List}/tasks");
        using var detail = await web.GetAsync($"/tasks/{s.Task}");
        var task = await detail.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);

        await Assert.That(ContractShape.Problems("WebLists", lists)).IsEmpty();
        await Assert.That(lists.ToString()).Contains(s.List.ToString("D"));
        await Assert.That(tasks.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await tasks.Content.ReadAsStringAsync()).Contains(s.Task.ToString("D"));
        await Assert.That(detail.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(ContractShape.Problems("WebTask", task)).IsEmpty();
        await Assert.That(task.GetProperty("spaceId").GetGuid()).IsEqualTo(s.Space);
    }

    [Test]
    public async Task Search_FindsASharedTask_ForAMember_ButNotForAStranger()
    {
        var s = await SharedAsync(3);
        using var member = await WebClient.SignInAsync(s.Guest.Email);
        using var stranger = await WebClient.SeededAsync();

        var found = await member.GetJsonAsync($"/search?q={s.Title}");
        var missed = await stranger.GetJsonAsync($"/search?q={s.Title}");
        using var hidden = await stranger.GetAsync($"/tasks/{s.Task}");

        await Assert.That(ContractShape.Problems("WebSearchResult", found)).IsEmpty();
        await Assert.That(found.GetProperty("items").GetArrayLength()).IsGreaterThanOrEqualTo(1);
        await Assert.That(missed.GetProperty("items").GetArrayLength()).IsEqualTo(0);
        await Assert.That(hidden.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Editor_CanEditAndComplete_ASharedTask()
    {
        var s = await SharedAsync(2);
        using var web = await WebClient.SignInAsync(s.Guest.Email);

        using var edit = await web.PostAsync($"/tasks/{s.Task}/edit", new { title = "Edited by an editor", setPlannedDate = false, setDueDate = false });
        using var complete = await web.PostAsync($"/tasks/{s.Task}/complete");
        var task = await web.GetJsonAsync($"/tasks/{s.Task}");

        await Assert.That(edit.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(complete.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(task.GetProperty("title").GetString()).IsEqualTo("Edited by an editor");
        await Assert.That(task.GetProperty("isTerminal").GetBoolean()).IsTrue();
    }

    [Test]
    public async Task Viewer_CanReadAndReply_ButEditAndCompleteAreForbidden()
    {
        var s = await SharedAsync(3);
        using var web = await WebClient.SignInAsync(s.Guest.Email);

        using var read = await web.GetAsync($"/tasks/{s.Task}");
        using var edit = await web.PostAsync($"/tasks/{s.Task}/edit", new { title = "Nope", setPlannedDate = false, setDueDate = false });
        using var complete = await web.PostAsync($"/tasks/{s.Task}/complete");
        using var reply = await web.PostAsync($"/tasks/{s.Task}/reply", new { markdown = "Nope", requestId = Guid.NewGuid() });

        await Assert.That(read.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(edit.StatusCode).IsEqualTo(HttpStatusCode.Forbidden).Because("edit");
        await Assert.That(complete.StatusCode).IsEqualTo(HttpStatusCode.Forbidden).Because("complete");
        await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK).Because("a viewer may reply: a diary entry is not an edit");
    }

    [Test]
    public async Task NonMember_CannotWriteASharedTask_ItIsNotFound()
    {
        var s = await SharedAsync(2);
        using var stranger = await WebClient.SeededAsync();

        using var edit = await stranger.PostAsync($"/tasks/{s.Task}/edit", new { title = "Nope", setPlannedDate = false, setDueDate = false });
        using var complete = await stranger.PostAsync($"/tasks/{s.Task}/complete");

        await Assert.That(edit.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(complete.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task APersonRemovedFromTheSpace_LosesTheSharedTaskOnTheWeb()
    {
        var s = await SharedAsync(2);
        using var web = await WebClient.SignInAsync(s.Guest.Email);
        using var before = await web.GetAsync($"/tasks/{s.Task}");
        var members = Parse((await s.Owner.CallAsync(HttpMethod.Get, $"/v2/spaces/{s.Space}/members")).Body);
        var guest = members.EnumerateArray().First(m => m.GetProperty("role").GetInt32() != 1).GetProperty("memberId").GetGuid();
        await s.Owner.CallAsync(HttpMethod.Delete, $"/v2/spaces/{s.Space}/members/{guest}");

        using var after = await web.GetAsync($"/tasks/{s.Task}");

        await Assert.That(before.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(after.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }
}
