using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>The <c>/v1/web</c> writes: capture, the My Day actions, edit, and text capture. Writes need the antiforgery header.</summary>
[Conformance]
public sealed class WebWriteTests
{
    [Test]
    public async Task Capture_WithoutAntiforgery_IsRefused()
    {
        using var web = await WebClient.SeededAsync();
        using var response = await web.PostAsync("/tasks", new { title = "x", requestId = Guid.NewGuid() }, antiforgery: false);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Writes_WithoutSession_AreUnauthorized()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.PostAsJsonAsync("/v1/web/tasks", new { title = "x", requestId = Guid.NewGuid() });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Capture_CreatesTheTask_TrimsTheTitle_AndCanBeRetried()
    {
        using var web = await WebClient.SeededAsync();
        var id = Guid.NewGuid();
        var body = new { title = "  Mobile task  ", requestId = id };

        using var added = await web.PostAsync("/tasks", body);
        using var replay = await web.PostAsync("/tasks", body);

        await Assert.That(added.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var task = await added.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        await Assert.That(ContractShape.Problems("WebTask", task)).IsEmpty();
        await Assert.That(task.GetProperty("id").GetGuid()).IsEqualTo(id);
        await Assert.That(task.GetProperty("title").GetString()).IsEqualTo("Mobile task");
        await Assert.That(replay.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var again = await replay.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        await Assert.That(again.GetProperty("id").GetGuid()).IsEqualTo(id);

        var detail = await web.GetJsonAsync($"/tasks/{id}");
        await Assert.That(detail.GetProperty("title").GetString()).IsEqualTo("Mobile task");
    }

    [Test]
    public async Task Capture_WithNoTitle_IsRefused()
    {
        using var web = await WebClient.SeededAsync();
        using var response = await web.PostAsync("/tasks", new { title = "   ", requestId = Guid.NewGuid() });

        await Assert.That((int)response.StatusCode).IsBetween(400, 499);
    }

    [Test]
    public async Task MyDay_AddCompleteReopenRemove_ChangeTheTask()
    {
        using var web = await WebClient.SeededAsync();
        var id = Guid.NewGuid();
        (await web.PostAsync("/tasks", new { title = "Day task", requestId = id })).Dispose();

        using var addedToDay = await web.PostAsync($"/tasks/{id}/add-to-my-day");
        await Assert.That(addedToDay.StatusCode).IsEqualTo(HttpStatusCode.OK);
        using var addAgain = await web.PostAsync($"/tasks/{id}/add-to-my-day");
        await Assert.That(addAgain.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var day = await web.GetJsonAsync("/today");
        await Assert.That(day.GetProperty("tasks").GetArrayLength()).IsEqualTo(1);

        using var complete = await web.PostAsync($"/tasks/{id}/complete");
        await Assert.That(complete.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var finished = await web.GetJsonAsync("/today");
        await Assert.That(finished.GetProperty("tasks")[0].GetProperty("isTerminal").GetBoolean()).IsTrue();

        using var reopen = await web.PostAsync($"/tasks/{id}/reopen");
        await Assert.That(reopen.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var reopened = await web.GetJsonAsync("/today");
        await Assert.That(reopened.GetProperty("tasks")[0].GetProperty("isTerminal").GetBoolean()).IsFalse();

        using var removed = await web.PostAsync($"/tasks/{id}/remove-from-my-day");
        await Assert.That(removed.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var empty = await web.GetJsonAsync("/today");
        await Assert.That(empty.GetProperty("tasks").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task Edit_ChangesTitleAndNotes()
    {
        using var web = await WebClient.SeededAsync();
        var id = Guid.NewGuid();
        (await web.PostAsync("/tasks", new { title = "Before", requestId = id })).Dispose();

        using var edited = await web.PostAsync($"/tasks/{id}/edit", new { title = "After", notes = "Some notes", setPlannedDate = false, setDueDate = false });

        await Assert.That(edited.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var detail = await web.GetJsonAsync($"/tasks/{id}");
        await Assert.That(detail.GetProperty("title").GetString()).IsEqualTo("After");
        await Assert.That(detail.GetProperty("notes").GetString()).IsEqualTo("Some notes");
    }

    [Test]
    public async Task Edit_OfAnUnknownTask_IsNotFound()
    {
        using var web = await WebClient.SeededAsync();
        using var response = await web.PostAsync($"/tasks/{Guid.NewGuid()}/edit", new { title = "x", setPlannedDate = false, setDueDate = false });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Pad_And_DailyPage_AcceptTextCapture_AndRetriesAreRepeatable()
    {
        using var web = await WebClient.SeededAsync();
        var padRequest = Guid.NewGuid();

        using var pad = await web.PostAsync("/pad", new { markdown = "A quick note", requestId = padRequest });
        using var padAgain = await web.PostAsync("/pad", new { markdown = "A quick note", requestId = padRequest });
        using var daily = await web.PostAsync("/pages/daily/append", new { markdown = "Daily line", requestId = Guid.NewGuid() });

        await Assert.That(pad.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(padAgain.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(daily.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
    }

    [Test]
    public async Task OneAccount_CannotWriteToAnothersTask()
    {
        using var one = await WebClient.SeededAsync();
        using var two = await WebClient.SeededAsync();
        var id = Guid.NewGuid();
        (await one.PostAsync("/tasks", new { title = "Mine", requestId = id })).Dispose();

        using var complete = await two.PostAsync($"/tasks/{id}/complete");

        await Assert.That(complete.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        var detail = await one.GetJsonAsync($"/tasks/{id}");
        await Assert.That(detail.GetProperty("isTerminal").GetBoolean()).IsFalse();
    }
}
