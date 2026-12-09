using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>Web cases that need data only a desktop can create: saved views, attachments and delegations; and presence reaching a second member.</summary>
[Conformance]
public sealed class WebReferenceTests
{
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement.Clone();

    private static async Task Pushed(SeededAccount who, params RawChange[] changes)
    {
        var (status, body) = await who.PushAsync(changes);
        if (status != HttpStatusCode.OK || Parse(body).GetProperty("rejected").GetArrayLength() != 0)
            throw new InvalidOperationException($"Push {(int)status}: {body}");
    }

    private static RawChange SavedView(SeededAccount a, Guid id, string name, string text) =>
        SeededAccount.Change("saved_view", id.ToString("D"),
            ("create", new { SpaceId = a.PersonalSpaceId.ToString("D"), CreatedAtUtc = SeededAccount.Now() }),
            ("name", new { Name = name }),
            ("look", new { Icon = "list", Color = (string?)null }),
            ("pinned", new { Pinned = 0L }),
            ("position", new { Position = 1L }),
            ("definition", new { DefinitionJson = $$"""{"v":1,"match":"all","items":[{"field":"text","op":"contains","value":"{{text}}"}]}""" }),
            ("layout", new { LayoutJson = """{"v":1}""" }),
            ("deleted", new { DeletedAtUtc = (string?)null }));

    [Test]
    public async Task SavedView_IsListed_AndRunsOverTheTasksItMatches()
    {
        var a = await SeededAccount.CreateAsync();
        using var web = await WebClient.SignInAsync(a.Email);
        var marker = "view" + Guid.NewGuid().ToString("N")[..8];
        using var hit = await web.PostAsync("/tasks", new { title = "Match " + marker, requestId = Guid.NewGuid() });
        using var miss = await web.PostAsync("/tasks", new { title = "Other", requestId = Guid.NewGuid() });
        var view = Guid.NewGuid();
        await Pushed(a, SavedView(a, view, "My view", marker));

        var views = await web.GetJsonAsync("/views");
        using var run = await web.GetAsync($"/views/{view}");
        var page = await run.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);

        await Assert.That(views.GetArrayLength()).IsEqualTo(1);
        await Assert.That(ContractShape.Problems("WebSavedView", views[0])).IsEmpty();
        await Assert.That(run.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(ContractShape.Problems("WebSavedViewPage", page)).IsEmpty();
        await Assert.That(page.GetProperty("total").GetInt32()).IsEqualTo(1);
        await Assert.That(page.GetProperty("tasks")[0].GetProperty("title").GetString()).Contains(marker);
    }

    [Test]
    public async Task SavedView_WithAnUnreadableDefinition_IsA422()
    {
        var a = await SeededAccount.CreateAsync();
        using var web = await WebClient.SignInAsync(a.Email);
        var view = Guid.NewGuid();
        var bad = SeededAccount.Change("saved_view", view.ToString("D"),
            ("create", new { SpaceId = a.PersonalSpaceId.ToString("D"), CreatedAtUtc = SeededAccount.Now() }),
            ("name", new { Name = "Broken" }),
            ("definition", new { DefinitionJson = """{"v":99}""" }),
            ("layout", new { LayoutJson = """{"v":1}""" }),
            ("deleted", new { DeletedAtUtc = (string?)null }));
        await Pushed(a, bad);

        using var run = await web.GetAsync($"/views/{view}");

        await Assert.That((int)run.StatusCode).IsEqualTo(422);
    }

    private static async Task<HttpResponseMessage> BlobAsync(SeededAccount a, HttpMethod method, string path, byte[]? body = null, string? json = null)
    {
        var http = Pages.NewBrowser();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", a.Token);
        request.Headers.TryAddWithoutValidation("Chaos-Protocol", "1");
        request.Headers.TryAddWithoutValidation("Chaos-Client-Schema", "4");
        request.Headers.TryAddWithoutValidation("Chaos-Device", a.DeviceId.ToString("D"));
        if (body is not null) request.Content = new ByteArrayContent(body);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await http.SendAsync(request);
    }

    private static async Task<string> UploadAsync(SeededAccount a, byte[] bytes)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        (await BlobAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}", json: $$"""{"size":{{bytes.Length}}}""")).Dispose();
        (await BlobAsync(a, HttpMethod.Put, $"/v1/blobs/{hash}?part=0", body: bytes)).Dispose();
        using var done = await BlobAsync(a, HttpMethod.Post, $"/v1/blobs/{hash}/complete");
        if (done.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException("Blob complete: " + await done.Content.ReadAsStringAsync());
        return hash;
    }

    private static RawChange Attachment(SeededAccount a, Guid id, Guid task, string hash, string mediaType, string fileName, long size) =>
        SeededAccount.Change("attachment", id.ToString("D"),
            ("create", new { SpaceId = a.PersonalSpaceId.ToString("D"), OwnerKind = 1L, OwnerId = task.ToString("D"), CreatedAtUtc = SeededAccount.Now() }),
            ("name", new { FileName = fileName }),
            ("file", new { Sha256 = hash, MediaType = mediaType, ByteSize = size }),
            ("deleted", new { DeletedAtUtc = (string?)null }));

    [Test]
    public async Task Attachment_OfATask_IsServedInlineForImages_AndAsADownloadOtherwise()
    {
        var a = await SeededAccount.CreateAsync();
        using var web = await WebClient.SignInAsync(a.Email);
        var task = Guid.NewGuid();
        (await web.PostAsync("/tasks", new { title = "With files", requestId = task })).Dispose();
        var image = Encoding.UTF8.GetBytes("not really a png " + Guid.NewGuid());
        var text = Encoding.UTF8.GetBytes("plain notes " + Guid.NewGuid());
        var imageId = Guid.NewGuid();
        var textId = Guid.NewGuid();
        await Pushed(a,
            Attachment(a, imageId, task, await UploadAsync(a, image), "image/png", "pic.png", image.Length),
            Attachment(a, textId, task, await UploadAsync(a, text), "text/plain", "notes.txt", text.Length));

        using var inline = await web.GetAsync($"/attachments/{imageId}");
        using var download = await web.GetAsync($"/attachments/{textId}");

        await Assert.That(inline.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(inline.Content.Headers.ContentType?.MediaType).IsEqualTo("image/png");
        await Assert.That(inline.Content.Headers.ContentDisposition?.DispositionType).IsEqualTo("inline");
        await Assert.That(await inline.Content.ReadAsByteArrayAsync()).IsEquivalentTo(image);
        await Assert.That(download.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(download.Content.Headers.ContentType?.MediaType).IsEqualTo("application/octet-stream");
        await Assert.That(download.Content.Headers.ContentDisposition?.DispositionType).IsEqualTo("attachment");
        await Assert.That(download.Content.Headers.ContentDisposition?.FileName?.Trim('"')).IsEqualTo("notes.txt");
    }

    [Test]
    public async Task Attachment_OfAnotherAccount_IsNotFound()
    {
        var a = await SeededAccount.CreateAsync();
        using var owner = await WebClient.SignInAsync(a.Email);
        var task = Guid.NewGuid();
        (await owner.PostAsync("/tasks", new { title = "Private file", requestId = task })).Dispose();
        var bytes = Encoding.UTF8.GetBytes("secret " + Guid.NewGuid());
        var id = Guid.NewGuid();
        await Pushed(a, Attachment(a, id, task, await UploadAsync(a, bytes), "image/png", "s.png", bytes.Length));
        using var stranger = await WebClient.SeededAsync();

        using var mine = await owner.GetAsync($"/attachments/{id}");
        using var theirs = await stranger.GetAsync($"/attachments/{id}");

        await Assert.That(mine.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(theirs.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    private sealed record Delegated(SeededAccount Owner, SeededAccount Guest, Guid Space, Guid Task, Guid Delegation);

    private static async Task<Delegated> DelegatedAsync()
    {
        var owner = await SeededAccount.CreateAsync();
        var guest = await SeededAccount.CreateAsync();
        var space = Guid.NewGuid();
        (await owner.CallAsync(HttpMethod.Post, "/v2/spaces", Json(new { spaceId = space, name = "Delegation" }))).Body.ToString();
        var invite = await owner.CallAsync(HttpMethod.Post, $"/v2/spaces/{space}/invites", Json(new { role = 2 }));
        var link = Parse(invite.Body).GetProperty("link").GetString()!;
        var token = Uri.UnescapeDataString(link[(link.LastIndexOf('/') + 1)..]);
        var accepted = await guest.CallAsync(HttpMethod.Post, "/v2/invites/accept", Json(new { token }));
        if (accepted.Status != HttpStatusCode.OK) throw new InvalidOperationException($"Accept {(int)accepted.Status}: {accepted.Body}");
        var members = Parse((await owner.CallAsync(HttpMethod.Get, $"/v2/spaces/{space}/members")).Body);
        var guestMember = members.EnumerateArray().First(m => m.GetProperty("role").GetInt32() != 1).GetProperty("memberId").GetGuid();

        var list = Guid.NewGuid();
        var task = Guid.NewGuid();
        var delegation = Guid.NewGuid();
        await Pushed(owner,
            SeededAccount.Change("container", list.ToString("D"),
                ("create", new { SpaceId = space.ToString("D"), Kind = 1L, IsInbox = 0L, CreatedAtUtc = SeededAccount.Now() }),
                ("name", new { Name = "List" }), ("position", new { Position = 1L })),
            SeededAccount.Change("task", task.ToString("D"),
                ("create", new { SpaceId = space.ToString("D"), CreatedAtUtc = SeededAccount.Now(), RecurrenceOccurrenceKey = (string?)null }),
                ("title", new { Title = "Please take this" }), ("notes", new { Notes = "" }),
                ("place", new { ContainerId = list.ToString("D"), SectionId = (string?)null }),
                ("status", new { Status = 1L, CustomStateId = (string?)null, CompletedAtUtc = (string?)null, CancelledAtUtc = (string?)null }),
                ("position", new { Position = 0L }), ("priority", new { Priority = 2L }), ("estimate", new { EstimateMinutes = (long?)null }),
                ("category", new { CapacityCategory = 0L }),
                ("planned", new { PlannedDate = (string?)null, PlannedTime = (string?)null, PlannedZoneId = (string?)null }),
                ("due", new { DueDate = (string?)null, DueTime = (string?)null, DueZoneId = (string?)null }),
                ("deleted", new { DeletedAtUtc = (string?)null })),
            SeededAccount.Change("task_delegation", delegation.ToString("D"),
                ("create", new { TaskId = task.ToString("D"), FromMemberId = owner.ProfileId.ToString("D"), ToMemberId = guestMember.ToString("D"), CreatedAtUtc = SeededAccount.Now() }),
                ("brief", new { Message = "Can you do this?", DoneDefinition = "It is finished." }),
                ("state", new { State = 0L, StateChangedAtUtc = SeededAccount.Now(), Response = (string?)null }),
                ("deleted", new { DeletedAtUtc = (string?)null })));
        return new Delegated(owner, guest, space, task, delegation);
    }

    [Test]
    public async Task Recipient_SeesTheDelegation_AndCanAcceptIt()
    {
        var d = await DelegatedAsync();
        using var web = await WebClient.SignInAsync(d.Guest.Email);

        var before = await web.GetJsonAsync($"/tasks/{d.Task}");
        using var respond = await web.PostAsync($"/tasks/{d.Task}/delegations/{d.Delegation}/respond", new { accept = true, requestId = Guid.NewGuid() });
        var after = await web.GetJsonAsync($"/tasks/{d.Task}");

        await Assert.That(ContractShape.Problems("WebTask", before)).IsEmpty();
        await Assert.That(before.GetProperty("delegation").GetProperty("id").GetGuid()).IsEqualTo(d.Delegation);
        await Assert.That(before.GetProperty("delegation").GetProperty("state").GetInt32()).IsEqualTo(0);
        await Assert.That(respond.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(after.GetProperty("delegation").GetProperty("state").GetInt32()).IsEqualTo(1);
    }

    [Test]
    public async Task Recipient_CanDecline_OnlyWithAReason()
    {
        var d = await DelegatedAsync();
        using var web = await WebClient.SignInAsync(d.Guest.Email);

        using var noReason = await web.PostAsync($"/tasks/{d.Task}/delegations/{d.Delegation}/respond", new { accept = false, requestId = Guid.NewGuid() });
        using var declined = await web.PostAsync($"/tasks/{d.Task}/delegations/{d.Delegation}/respond", new { accept = false, reason = "No time this week.", requestId = Guid.NewGuid() });

        await Assert.That(noReason.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(declined.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task OnlyTheRecipient_CanRespond()
    {
        var d = await DelegatedAsync();
        using var delegator = await WebClient.SignInAsync(d.Owner.Email);

        using var response = await delegator.PostAsync($"/tasks/{d.Task}/delegations/{d.Delegation}/respond", new { accept = true, requestId = Guid.NewGuid() });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task Presence_ReportedByOneMember_ReachesTheOthersEventStream()
    {
        var d = await DelegatedAsync();
        using var http = Pages.NewBrowser();
        using var stream = new HttpRequestMessage(HttpMethod.Get, "/v2/sync/events");
        stream.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", d.Guest.Token);
        stream.Headers.TryAddWithoutValidation("Chaos-Protocol", "2");
        stream.Headers.TryAddWithoutValidation("Chaos-Client-Schema", "4");
        stream.Headers.TryAddWithoutValidation("Chaos-Device", d.Guest.DeviceId.ToString("D"));
        var report = Json(new { spaceId = d.Space, entityKind = "task", entityId = d.Task.ToString("D"), state = "editing" });

        // Two heads (personal and shared space) and the membership version come first; the presence event follows the report.
        var events = await Sse.ReadAsync(http, stream, wanted: 4, afterFirst: async () => { await Task.Delay(500); await d.Owner.CallAsync(HttpMethod.Post, "/v2/presence", report); });

        await Assert.That(events.Any(e => e.Contains(d.Task.ToString("D")) && e.Contains("editing"))).IsTrue();
    }
}
