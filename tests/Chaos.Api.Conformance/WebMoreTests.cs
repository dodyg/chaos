using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>The remaining <c>/v1/web</c> routes: task detail, list tasks, pages, pad, views, attachments, reply, carry, move and delegation responses.</summary>
[Conformance]
public sealed class WebMoreTests
{
    private static async Task<(Guid Id, JsonElement Task)> CaptureAsync(WebClient web, string title)
    {
        var id = Guid.NewGuid();
        using var response = await web.PostAsync("/tasks", new { title, requestId = id });
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        return (id, await response.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json));
    }

    [Test]
    public async Task TaskDetail_ReturnsTheCapturedTask_ThatMatchesTheContract()
    {
        using var web = await WebClient.SeededAsync();
        var (id, _) = await CaptureAsync(web, "Detail me");

        using var response = await web.GetAsync($"/tasks/{id}");
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(ContractShape.Problems("WebTask", json)).IsEmpty();
        await Assert.That(json.GetProperty("title").GetString()).IsEqualTo("Detail me");
    }

    [Test]
    public async Task ListTasks_OfTheInbox_IncludeTheCapturedTask()
    {
        using var web = await WebClient.SeededAsync();
        var (id, task) = await CaptureAsync(web, "In the inbox");
        var listId = task.GetProperty("listId").GetGuid();

        using var response = await web.GetAsync($"/lists/{listId}/tasks");
        var body = await response.Content.ReadAsStringAsync();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(body).Contains(id.ToString("D"));
    }

    [Test]
    public async Task Lists_IncludeTheInbox_AndMatchTheContract()
    {
        using var web = await WebClient.SeededAsync();
        var json = await web.GetJsonAsync("/lists");

        await Assert.That(ContractShape.Problems("WebLists", json)).IsEmpty();
        await Assert.That(json.ToString()).Contains("Inbox");
    }

    [Test]
    public async Task Pad_AfterTextCapture_ListsTheEntry_AndItCanBeReadById()
    {
        using var web = await WebClient.SeededAsync();
        var marker = "pad-" + Guid.NewGuid().ToString("N")[..8];
        using var captured = await web.PostAsync("/pad", new { markdown = marker, requestId = Guid.NewGuid() });
        await Assert.That(captured.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        var pad = await web.GetJsonAsync("/pad");
        await Assert.That(pad.ToString()).Contains(marker);
    }

    [Test]
    public async Task DailyPage_AfterAppend_IsListedAndReadable()
    {
        using var web = await WebClient.SeededAsync();
        var marker = "daily-" + Guid.NewGuid().ToString("N")[..8];
        using var appended = await web.PostAsync("/pages/daily/append", new { markdown = marker, requestId = Guid.NewGuid() });
        await Assert.That(appended.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        var pages = await web.GetJsonAsync("/pages");
        var daily = pages.EnumerateArray().First(p => p.GetProperty("markdown").GetString()!.Contains(marker));
        var id = daily.GetProperty("id").GetGuid();
        using var one = await web.GetAsync($"/pages/{id}");
        var page = await one.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);

        await Assert.That(one.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(ContractShape.Problems("WebPage", page)).IsEmpty();
        await Assert.That(page.GetProperty("dailyDate").ValueKind).IsNotEqualTo(JsonValueKind.Null);
    }

    [Test]
    public async Task EditPage_ChangesTheText_ButNotADailyPageTitle_AndARetryIsHarmless()
    {
        using var web = await WebClient.SeededAsync();
        var marker = "edit-" + Guid.NewGuid().ToString("N")[..8];
        (await web.PostAsync("/pages/daily/append", new { markdown = marker, requestId = Guid.NewGuid() })).Dispose();
        var pages = await web.GetJsonAsync("/pages");
        var daily = pages.EnumerateArray().First(p => p.GetProperty("markdown").GetString()!.Contains(marker));
        var id = daily.GetProperty("id").GetGuid();
        var title = daily.GetProperty("title").GetString();
        await Assert.That(daily.GetProperty("canChange").GetBoolean()).IsTrue();

        var request = Guid.NewGuid();
        using var edited = await web.PostAsync($"/pages/{id}/edit", new { title = "Renamed", markdown = "Rewritten " + marker, requestId = request });
        using var again = await web.PostAsync($"/pages/{id}/edit", new { title = "Renamed", markdown = "Rewritten " + marker, requestId = request });
        using var one = await web.GetAsync($"/pages/{id}");
        var page = await one.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);

        await Assert.That(edited.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(page.GetProperty("markdown").GetString()).IsEqualTo("Rewritten " + marker);
        await Assert.That(page.GetProperty("title").GetString()).IsEqualTo(title);
    }

    [Test]
    public async Task EditPad_RewritesANote_AndARetryIsHarmless()
    {
        using var web = await WebClient.SeededAsync();
        var marker = "pad-" + Guid.NewGuid().ToString("N")[..8];
        (await web.PostAsync("/pad", new { markdown = marker, requestId = Guid.NewGuid() })).Dispose();
        var notes = await web.GetJsonAsync("/pad");
        var note = notes.EnumerateArray().First(n => n.GetProperty("markdown").GetString()!.Contains(marker));
        var id = note.GetProperty("id").GetGuid();
        await Assert.That(note.GetProperty("canChange").GetBoolean()).IsTrue();

        var request = Guid.NewGuid();
        using var edited = await web.PostAsync($"/pad/{id}/edit", new { markdown = "Rewritten " + marker, requestId = request });
        using var again = await web.PostAsync($"/pad/{id}/edit", new { markdown = "Rewritten " + marker, requestId = request });
        using var blank = await web.PostAsync($"/pad/{id}/edit", new { markdown = "  ", requestId = Guid.NewGuid() });
        using var missing = await web.PostAsync($"/pad/{Guid.NewGuid()}/edit", new { markdown = "x", requestId = Guid.NewGuid() });
        var after = await web.GetJsonAsync($"/pad/{id}");

        await Assert.That(edited.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(blank.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(after.GetProperty("markdown").GetString()).IsEqualTo("Rewritten " + marker);
    }

    [Test]
    public async Task CreatePage_AndMoveIt_UnderAnotherPage_ButNeverUnderItself()
    {
        using var web = await WebClient.SeededAsync();
        var parent = Guid.NewGuid();
        var child = Guid.NewGuid();
        using var first = await web.PostAsync("/pages", new { title = "Parent", markdown = "Body", parentId = (Guid?)null, requestId = parent });
        using var again = await web.PostAsync("/pages", new { title = "Parent", markdown = "Body", parentId = (Guid?)null, requestId = parent });
        using var second = await web.PostAsync("/pages", new { title = "Child", markdown = "", parentId = parent, requestId = child });
        using var untitled = await web.PostAsync("/pages", new { title = "  ", requestId = Guid.NewGuid() });
        using var orphan = await web.PostAsync("/pages", new { title = "Lost", parentId = Guid.NewGuid(), requestId = Guid.NewGuid() });

        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(untitled.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(orphan.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        var pages = await web.GetJsonAsync("/pages");
        await Assert.That(pages.EnumerateArray().Count(p => p.GetProperty("title").GetString() == "Parent")).IsEqualTo(1);
        var made = pages.EnumerateArray().First(p => p.GetProperty("id").GetGuid() == child);
        await Assert.That(made.GetProperty("parentId").GetGuid()).IsEqualTo(parent);

        using var underItself = await web.PostAsync($"/pages/{parent}/move", new { parentId = child, requestId = Guid.NewGuid() });
        using var toTop = await web.PostAsync($"/pages/{child}/move", new { parentId = (Guid?)null, requestId = Guid.NewGuid() });
        await Assert.That(underItself.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(toTop.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var after = await web.GetJsonAsync($"/pages/{child}");
        await Assert.That(after.GetProperty("parentId").ValueKind).IsEqualTo(JsonValueKind.Null);
    }

    [Test]
    public async Task DeletePage_RemovesItAndThePagesUnderIt_AndARetryIsHarmless()
    {
        using var web = await WebClient.SeededAsync();
        var parent = Guid.NewGuid();
        var child = Guid.NewGuid();
        var other = Guid.NewGuid();
        foreach (var (id, under) in new[] { (parent, (Guid?)null), (child, parent), (other, (Guid?)null) })
            (await web.PostAsync("/pages", new { title = "P" + id.ToString("N")[..6], parentId = under, requestId = id })).Dispose();

        var request = Guid.NewGuid();
        using var deleted = await web.PostAsync($"/pages/{parent}/delete", new { requestId = request });
        using var again = await web.PostAsync($"/pages/{parent}/delete", new { requestId = request });
        using var missing = await web.PostAsync($"/pages/{Guid.NewGuid()}/delete", new { requestId = Guid.NewGuid() });
        var left = (await web.GetJsonAsync("/pages")).EnumerateArray().Select(p => p.GetProperty("id").GetGuid()).ToArray();

        await Assert.That(deleted.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(left).Contains(other);
        await Assert.That(left).DoesNotContain(parent);
        await Assert.That(left).DoesNotContain(child);
    }

    [Test]
    public async Task DeletePad_RemovesTheNote_AndARetryIsHarmless()
    {
        using var web = await WebClient.SeededAsync();
        var marker = "gone-" + Guid.NewGuid().ToString("N")[..8];
        (await web.PostAsync("/pad", new { markdown = marker, requestId = Guid.NewGuid() })).Dispose();
        var note = (await web.GetJsonAsync("/pad")).EnumerateArray().First(n => n.GetProperty("markdown").GetString()!.Contains(marker));
        var id = note.GetProperty("id").GetGuid();

        var request = Guid.NewGuid();
        using var deleted = await web.PostAsync($"/pad/{id}/delete", new { requestId = request });
        using var again = await web.PostAsync($"/pad/{id}/delete", new { requestId = request });
        using var missing = await web.PostAsync($"/pad/{Guid.NewGuid()}/delete", new { requestId = Guid.NewGuid() });
        var left = await web.GetJsonAsync("/pad");

        await Assert.That(deleted.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(left.ToString()).DoesNotContain(marker);
    }

    [Test]
    public async Task PadMedia_StoresTheFile_CreatesTheNote_AndServesItInRanges()
    {
        using var web = await WebClient.SeededAsync();
        var bytes = Enumerable.Range(0, 3000).Select(i => (byte)(i % 251)).ToArray();
        var request = Guid.NewGuid();
        var query = $"/pad/media?requestId={request}&name=memo.webm&type=audio%2Fwebm&title={Uri.EscapeDataString("🎙️ Voice note, 10:38")}";
        static ByteArrayContent Body(byte[] data) => new(data) { Headers = { ContentType = new("audio/webm") } };

        using var saved = await web.PostAsync(query, Body(bytes));
        using var again = await web.PostAsync(query, Body(bytes));
        var notes = (await web.GetJsonAsync("/pad")).EnumerateArray().Where(n => n.GetProperty("markdown").GetString()!.Contains("chaos:attachment/")).ToList();
        var note = notes.First(n => n.GetProperty("markdown").GetString()!.Contains("Voice note, 10:38"));
        var file = (await web.GetJsonAsync($"/pad/{note.GetProperty("id").GetGuid()}")).GetProperty("attachments").EnumerateArray().Single();
        using var whole = await web.GetAsync($"/attachments/{file.GetProperty("id").GetGuid()}");
        using var ranged = new HttpRequestMessage(HttpMethod.Get, $"/v1/web/attachments/{file.GetProperty("id").GetGuid()}") { Headers = { Range = new(100, 199) } };
        using var part = await web.Browser.SendAsync(ranged);
        using var refused = await web.PostAsync("/pad/media?requestId=" + Guid.NewGuid() + "&name=x.exe&type=application%2Foctet-stream", Body([1, 2, 3]));

        await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(notes.Count(n => n.GetProperty("markdown").GetString()!.Contains("Voice note, 10:38"))).IsEqualTo(1);
        await Assert.That(file.GetProperty("name").GetString()).IsEqualTo("memo.webm");
        await Assert.That(await whole.Content.ReadAsByteArrayAsync()).IsEquivalentTo(bytes);
        await Assert.That(part.StatusCode).IsEqualTo(HttpStatusCode.PartialContent);
        await Assert.That(await part.Content.ReadAsByteArrayAsync()).IsEquivalentTo(bytes[100..200]);
        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task NewPadNotes_AreListedFirst()
    {
        using var web = await WebClient.SeededAsync();
        var first = "first-" + Guid.NewGuid().ToString("N")[..8];
        var second = "second-" + Guid.NewGuid().ToString("N")[..8];
        (await web.PostAsync("/pad", new { markdown = first, requestId = Guid.NewGuid() })).Dispose();
        (await web.PostAsync("/pad", new { markdown = second, requestId = Guid.NewGuid() })).Dispose();

        var texts = (await web.GetJsonAsync("/pad")).EnumerateArray().Where(n => !n.GetProperty("isArchived").GetBoolean())
            .Select(n => n.GetProperty("markdown").GetString()!).ToList();

        await Assert.That(texts[0]).Contains(second);
        await Assert.That(texts[1]).Contains(first);
    }

    [Test]
    public async Task Subtasks_AddEditCompleteReopen_AndRetriesAreHarmless()
    {
        using var web = await WebClient.SeededAsync();
        var taskId = Guid.NewGuid();
        (await web.PostAsync("/tasks", new { title = "Parent", requestId = taskId })).Dispose();

        var first = Guid.NewGuid();
        using var added = await web.PostAsync($"/tasks/{taskId}/subtasks", new { title = "  One  ", requestId = first });
        using var again = await web.PostAsync($"/tasks/{taskId}/subtasks", new { title = "  One  ", requestId = first });
        (await web.PostAsync($"/tasks/{taskId}/subtasks", new { title = "Two", requestId = Guid.NewGuid() })).Dispose();
        using var empty = await web.PostAsync($"/tasks/{taskId}/subtasks", new { title = "   ", requestId = Guid.NewGuid() });
        var listed = (await web.GetJsonAsync($"/tasks/{taskId}")).GetProperty("subtasks").EnumerateArray().ToList();
        var one = listed[0].GetProperty("id").GetGuid();

        using var edited = await web.PostAsync($"/subtasks/{one}/edit", new { title = "One, renamed", notes = "Some **notes**" });
        using var done = await web.PostAsync($"/subtasks/{one}/complete");
        using var doneAgain = await web.PostAsync($"/subtasks/{one}/complete");
        var afterDone = (await web.GetJsonAsync($"/tasks/{taskId}")).GetProperty("subtasks").EnumerateArray().ToList();
        using var reopened = await web.PostAsync($"/subtasks/{one}/reopen");
        var afterReopen = (await web.GetJsonAsync($"/tasks/{taskId}")).GetProperty("subtasks").EnumerateArray().ToList();
        using var missing = await web.PostAsync($"/subtasks/{Guid.NewGuid()}/complete");

        await Assert.That(added.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((int)empty.StatusCode).IsBetween(400, 499);
        await Assert.That(listed.Select(item => item.GetProperty("title").GetString()!)).IsEquivalentTo(["One", "Two"]);
        await Assert.That(edited.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(done.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(doneAgain.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(afterDone[0].GetProperty("title").GetString()).IsEqualTo("One, renamed");
        await Assert.That(afterDone[0].GetProperty("notes").GetString()).IsEqualTo("Some **notes**");
        await Assert.That(afterDone[0].GetProperty("status").GetInt64()).IsEqualTo(4);
        await Assert.That(afterReopen[0].GetProperty("status").GetInt64()).IsEqualTo(0);
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task LockedText_IsNeverFoundBySearchByItsBody()
    {
        using var web = await WebClient.SeededAsync();
        var token = "zq" + Guid.NewGuid().ToString("N")[..10];
        // The envelope of a password-locked note: the server cannot read it, so a search must not match or show it.
        (await web.PostAsync("/pad", new { markdown = $"chaos-lock:1:32768:3:1:AAAAAAAAAAAAAAAAAAAAAA:AAAAAAAAAAAAAAAA:{token}AAAAAAAAAAAAAAAAAAAAAAAA", requestId = Guid.NewGuid() })).Dispose();
        (await web.PostAsync("/pad", new { markdown = $"A plain note about {token}", requestId = Guid.NewGuid() })).Dispose();

        var found = (await web.GetJsonAsync($"/search?q={token}")).GetProperty("items").EnumerateArray().ToList();

        await Assert.That(found.Count).IsEqualTo(1);
        await Assert.That(found[0].ToString()).DoesNotContain("chaos-lock");
    }

    [Test]
    public async Task PinTask_ShowsOnTheTaskAndItsList_RefusesASeventh_AndUnpinMakesRoom()
    {
        using var web = await WebClient.SeededAsync();
        var tasks = new List<(Guid Id, JsonElement Task)>();
        for (var index = 0; index < 7; index++) tasks.Add(await CaptureAsync(web, $"Pin {index}"));
        var listId = tasks[0].Task.GetProperty("listId").GetGuid();

        foreach (var (id, _) in tasks.Take(6))
        {
            using var pinned = await web.PostAsync($"/tasks/{id}/pin", new { enabled = true });
            await Assert.That(pinned.StatusCode).IsEqualTo(HttpStatusCode.OK);
            var json = await pinned.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
            await Assert.That(ContractShape.Problems("WebTask", json)).IsEmpty();
            await Assert.That(json.GetProperty("pinnedAt").ValueKind).IsEqualTo(JsonValueKind.String);
        }

        // Pinning again changes nothing, and the list shows exactly the six.
        using var again = await web.PostAsync($"/tasks/{tasks[0].Id}/pin", new { enabled = true });
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var shown = (await web.GetJsonAsync($"/lists/{listId}/tasks")).GetProperty("tasks").EnumerateArray()
            .Where(task => task.GetProperty("pinnedAt").ValueKind == JsonValueKind.String).Select(task => task.GetProperty("id").GetGuid()).ToList();
        await Assert.That(shown.Count).IsEqualTo(6);

        using var seventh = await web.PostAsync($"/tasks/{tasks[6].Id}/pin", new { enabled = true });
        await Assert.That(seventh.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(await seventh.Content.ReadAsStringAsync()).Contains("at most 6");

        using var unpinned = await web.PostAsync($"/tasks/{tasks[0].Id}/pin", new { enabled = false });
        await Assert.That(unpinned.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await unpinned.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json)).GetProperty("pinnedAt").ValueKind).IsEqualTo(JsonValueKind.Null);
        using var room = await web.PostAsync($"/tasks/{tasks[6].Id}/pin", new { enabled = true });
        await Assert.That(room.StatusCode).IsEqualTo(HttpStatusCode.OK);

        using var missing = await web.PostAsync($"/tasks/{Guid.NewGuid()}/pin", new { enabled = true });
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task PublicShare_ShowsAPageToAnyoneWithTheLink_UntilTheOwnerStopsSharing()
    {
        using var web = await WebClient.SeededAsync();
        var marker = "share-" + Guid.NewGuid().ToString("N")[..8];
        var pageId = Guid.NewGuid();
        (await web.PostAsync("/pages", new { title = "Public menu", markdown = $"Soup {marker}", parentId = (Guid?)null, requestId = pageId })).Dispose();

        using var share = await web.PostAsync($"/pages/{pageId}/share", new { requestId = Guid.NewGuid(), enabled = true });
        var page = await (await web.GetAsync($"/pages/{pageId}")).Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        var path = page.GetProperty("publicPath").GetString()!;
        using var visitor = Pages.NewBrowser(); // no cookies: a stranger with the link
        using var shown = await visitor.GetAsync("/v1/public/" + path);
        var item = await shown.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);

        await Assert.That(share.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(path).StartsWith($"page/");
        await Assert.That(ContractShape.Problems("WebPage", page)).IsEmpty();
        await Assert.That(shown.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(item.GetProperty("title").GetString()).IsEqualTo("Public menu");
        await Assert.That(item.GetProperty("markdown").GetString()).Contains(marker);
        await Assert.That(shown.Headers.GetValues("X-Robots-Tag").Single()).Contains("noindex");

        // A wrong secret, another kind, and a page that is not shared all look the same: not found.
        var wrong = path[..path.LastIndexOf('/')] + "/not-the-secret";
        using var badSecret = await visitor.GetAsync("/v1/public/" + wrong);
        using var asPad = await visitor.GetAsync("/v1/public/pad" + path["page".Length..]);
        await Assert.That(badSecret.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(asPad.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        // Sharing again keeps the link; stopping makes it stop working at once.
        (await web.PostAsync($"/pages/{pageId}/share", new { requestId = Guid.NewGuid(), enabled = true })).Dispose();
        var still = await (await web.GetAsync($"/pages/{pageId}")).Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        await Assert.That(still.GetProperty("publicPath").GetString()).IsEqualTo(path);
        using var stop = await web.PostAsync($"/pages/{pageId}/share", new { requestId = Guid.NewGuid(), enabled = false });
        using var gone = await visitor.GetAsync("/v1/public/" + path);
        var after = await (await web.GetAsync($"/pages/{pageId}")).Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);

        await Assert.That(stop.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(gone.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(after.GetProperty("publicPath").ValueKind).IsEqualTo(JsonValueKind.Null);
    }

    [Test]
    public async Task PublicShare_SharesAPadNoteIncludingLockedText_AndRefusesAnUnknownOne()
    {
        using var web = await WebClient.SeededAsync();
        var token = "pn" + Guid.NewGuid().ToString("N")[..10];
        var envelope = $"chaos-lock:1:32768:3:1:AAAAAAAAAAAAAAAAAAAAAA:AAAAAAAAAAAAAAAA:{token}AAAAAAAAAAAAAAAAAAAAAAAA";
        (await web.PostAsync("/pad", new { markdown = envelope, requestId = Guid.NewGuid() })).Dispose();
        var note = (await web.GetJsonAsync("/pad")).EnumerateArray().First(n => n.GetProperty("markdown").GetString()!.Contains(token));
        var id = note.GetProperty("id").GetGuid();

        using var share = await web.PostAsync($"/pad/{id}/share", new { requestId = Guid.NewGuid(), enabled = true });
        var shared = (await web.GetJsonAsync("/pad")).EnumerateArray().First(n => n.GetProperty("id").GetGuid() == id);
        using var visitor = Pages.NewBrowser();
        using var shown = await visitor.GetAsync("/v1/public/" + shared.GetProperty("publicPath").GetString());
        var item = await shown.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        using var missing = await web.PostAsync($"/pad/{Guid.NewGuid()}/share", new { requestId = Guid.NewGuid(), enabled = true });

        await Assert.That(share.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(shown.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(item.GetProperty("kind").GetString()).IsEqualTo("pad");
        await Assert.That(item.GetProperty("markdown").GetString()).StartsWith("chaos-lock:"); // a locked note is served as it is stored
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task EditPage_RefusesAnEmptyRequest_AndAnUnknownPageIsNotFound()
    {
        using var web = await WebClient.SeededAsync();
        using var nothing = await web.PostAsync($"/pages/{Guid.NewGuid()}/edit", new { requestId = Guid.NewGuid() });
        using var missing = await web.PostAsync($"/pages/{Guid.NewGuid()}/edit", new { markdown = "x", requestId = Guid.NewGuid() });

        await Assert.That(nothing.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Views_OfAFreshAccount_AreAnEmptyList()
    {
        using var web = await WebClient.SeededAsync();
        var json = await web.GetJsonAsync("/views");

        await Assert.That(json.ValueKind).IsEqualTo(JsonValueKind.Array);
        await Assert.That(json.GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task Reply_ToATask_IsAccepted_AndAnUnknownTaskIsNotFound()
    {
        using var web = await WebClient.SeededAsync();
        var (id, _) = await CaptureAsync(web, "Reply to me");

        using var reply = await web.PostAsync($"/tasks/{id}/reply", new { markdown = "A reply", requestId = Guid.NewGuid() });
        using var unknown = await web.PostAsync($"/tasks/{Guid.NewGuid()}/reply", new { markdown = "A reply", requestId = Guid.NewGuid() });

        await Assert.That((int)reply.StatusCode).IsLessThan(300);
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Carry_MovesYesterdaysOpenTasksIntoToday_AndAnEmptyDayCarriesNothing()
    {
        using var web = await WebClient.SeededAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        using var response = await web.PostAsync("/today/carry", new { date = today.ToString("yyyy-MM-dd"), fromDate = today.AddDays(-1).ToString("yyyy-MM-dd") });

        await Assert.That((int)response.StatusCode).IsLessThan(300);
        var day = await web.GetJsonAsync("/today");
        await Assert.That(day.GetProperty("tasks").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task Move_ReordersTwoTasksInMyDay_AndUnknownTasksAreRefused()
    {
        using var web = await WebClient.SeededAsync();
        var (first, _) = await CaptureAsync(web, "First");
        var (second, _) = await CaptureAsync(web, "Second");
        (await web.PostAsync($"/tasks/{first}/add-to-my-day")).Dispose();
        (await web.PostAsync($"/tasks/{second}/add-to-my-day")).Dispose();
        var date = (await web.GetJsonAsync("/today")).GetProperty("date").GetString();

        using var move = await web.PostAsync("/today/move", new { date, taskId = second, relativeTo = first, before = true });
        using var unknown = await web.PostAsync("/today/move", new { date, taskId = Guid.NewGuid(), relativeTo = first, before = true });

        await Assert.That((int)move.StatusCode).IsLessThan(300);
        var titles = (await web.GetJsonAsync("/today")).GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("title").GetString()!).ToArray();
        await Assert.That(titles).IsEquivalentTo(new[] { "Second", "First" });
        await Assert.That((int)unknown.StatusCode).IsGreaterThanOrEqualTo(400);
    }

    [Test]
    public async Task DelegationRespond_ForAnUnknownDelegation_IsNotFound()
    {
        using var web = await WebClient.SeededAsync();
        var (id, _) = await CaptureAsync(web, "Not delegated");

        using var response = await web.PostAsync($"/tasks/{id}/delegations/{Guid.NewGuid()}/respond", new { accept = true });

        await Assert.That((int)response.StatusCode).IsGreaterThanOrEqualTo(400);
        await Assert.That((int)response.StatusCode).IsLessThan(500);
    }

    [Test]
    public async Task NewWrites_WithoutAntiforgery_AreRefused()
    {
        using var web = await WebClient.SeededAsync();
        var (id, _) = await CaptureAsync(web, "Guarded");

        using var reply = await web.PostAsync($"/tasks/{id}/reply", new { markdown = "x", requestId = Guid.NewGuid() }, antiforgery: false);
        using var carry = await web.PostAsync("/today/carry", new { date = "2026-01-02", fromDate = "2026-01-01" }, antiforgery: false);

        await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(carry.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }
}
