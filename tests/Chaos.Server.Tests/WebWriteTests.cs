using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chaos.Application.Abstractions;
using Chaos.Application.Planning;
using Chaos.Domain.Tasks;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Server.Tests.Sync;
using Chaos.Server.Web;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Tests;

[ClassDataSource<PostgresServer>(Shared = SharedType.PerTestSession)]
public sealed class WebWriteTests(PostgresServer postgres)
{
    [Test]
    public async Task PublicShare_IsReadableWithoutSigningIn_SyncsToDesktop_AndStopsWhenUnshared()
    {
        await using var world = await SyncWorld.StartAsync(postgres);
        var desktop = await world.AddDeviceAsync();
        await desktop.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        await world.SettleAsync();
        using var browser = world.Server.NewBrowser();
        using var signedIn = await WebFlow.SignInAsync(world.Server, browser, SyncWorld.Email);
        var session = await WebFlow.SessionAsync(browser);
        var pageId = Guid.NewGuid();
        using var created = await WebFlow.PostAsync(browser, session, "/v1/web/pages", new WebCreatePageRequest("Public menu", "Soup of the day", null, pageId));
        await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        using var shared = await WebFlow.PostAsync(browser, session, $"/v1/web/pages/{pageId}/share", new WebShareRequest(Guid.NewGuid(), true));
        await Assert.That(shared.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        var page = (await browser.GetFromJsonAsync<WebPage>($"/v1/web/pages/{pageId}"))!;
        await Assert.That(page.PublicPath).IsNotNull();

        using var stranger = world.Server.NewBrowser(); // no session
        using var shown = await stranger.GetAsync("/v1/public/" + page.PublicPath);
        await Assert.That(shown.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var item = (await shown.Content.ReadFromJsonAsync<WebPublicItem>())!;
        await Assert.That(item.Title).IsEqualTo("Public menu");
        await Assert.That(item.Markdown).IsEqualTo("Soup of the day");
        await Assert.That(shown.Headers.GetValues("X-Robots-Tag").Single()).Contains("noindex");
        using var wrong = await stranger.GetAsync($"/v1/public/page/{page.PublicPath!.Split('/')[1]}/{pageId}/not-the-secret");
        await Assert.That(wrong.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        await world.SettleAsync();
        var token = page.PublicPath!.Split('/')[3];
        await Assert.That(await desktop.TextAsync($"SELECT ShareToken FROM Pages WHERE Id = '{pageId}';")).IsEqualTo(token);

        using var stopped = await WebFlow.PostAsync(browser, session, $"/v1/web/pages/{pageId}/share", new WebShareRequest(Guid.NewGuid(), false));
        await Assert.That(stopped.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        using var gone = await stranger.GetAsync("/v1/public/" + page.PublicPath);
        await Assert.That(gone.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await world.SettleAsync();
        await Assert.That(await desktop.TextAsync($"SELECT ShareToken FROM Pages WHERE Id = '{pageId}';")).IsNull();
    }

    [Test]
    public async Task PinnedTask_SyncsBothWays_BetweenTheWebAndTheDesktop_AndAListHoldsSix()
    {
        await using var world = await SyncWorld.StartAsync(postgres);
        var desktop = await world.AddDeviceAsync();
        await desktop.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        await world.SettleAsync();
        using var browser = world.Server.NewBrowser();
        using var signedIn = await WebFlow.SignInAsync(world.Server, browser, SyncWorld.Email);
        var session = await WebFlow.SessionAsync(browser);
        var ids = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
        {
            using var added = await WebFlow.PostAsync(browser, session, "/v1/web/tasks", new WebCaptureRequest("Pin me " + id.ToString("N")[..6], null, null, id));
            await Assert.That(added.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }

        // Web to desktop: the pin travels with the task.
        using var pinned = await WebFlow.PostAsync(browser, session, $"/v1/web/tasks/{ids[0]}/pin", new WebPinRequest(true));
        await Assert.That(pinned.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await pinned.Content.ReadFromJsonAsync<WebTask>())!.PinnedAt).IsNotNull();
        await world.SettleAsync();
        await Assert.That((await desktop.Tasks.GetAsync(ids[0].ToString("D")))!.PinnedAtUtc).IsNotNull();

        // Desktop to web: a pin made on the desktop shows in the list the web reads, and counts toward the six.
        var second = (await desktop.Tasks.GetAsync(ids[1].ToString("D")))!;
        var made = await desktop.Tasks.SetPinnedAsync(new($"pin-{Guid.NewGuid():N}", second.Id, second.Version, true));
        await Assert.That(made.Task.PinnedAtUtc).IsNotNull();
        await world.SettleAsync();
        var list = (await browser.GetFromJsonAsync<JsonElement>($"/v1/web/lists/{SharedSeedIds.InboxId}/tasks")).GetProperty("tasks").Deserialize<List<WebTask>>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        await Assert.That(list.Where(task => task.PinnedAt is not null).Select(task => task.Id).Order().ToArray()).IsEquivalentTo(ids.Take(2).Order().ToArray());

        foreach (var id in ids.Skip(2).Take(4))
        {
            using var more = await WebFlow.PostAsync(browser, session, $"/v1/web/tasks/{id}/pin", new WebPinRequest(true));
            await Assert.That(more.StatusCode).IsEqualTo(HttpStatusCode.OK);
        }

        using var seventh = await WebFlow.PostAsync(browser, session, $"/v1/web/tasks/{ids[6]}/pin", new WebPinRequest(true));
        await Assert.That(seventh.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await world.SettleAsync();
        var last = (await desktop.Tasks.GetAsync(ids[6].ToString("D")))!;
        await Assert.That(last.PinnedAtUtc).IsNull();

        // The desktop refuses the seventh too, and unpinning there reaches the web.
        var refused = await Assert.ThrowsAsync<AppException>(() => desktop.Tasks.SetPinnedAsync(new($"pin-{Guid.NewGuid():N}", last.Id, last.Version, true)));
        await Assert.That(refused!.Message).Contains("at most 6");
        var first = (await desktop.Tasks.GetAsync(ids[0].ToString("D")))!;
        await desktop.Tasks.SetPinnedAsync(new($"unpin-{Guid.NewGuid():N}", first.Id, first.Version, false));
        await world.SettleAsync();
        var after = (await browser.GetFromJsonAsync<WebTask>($"/v1/web/tasks/{ids[0]}"))!;
        await Assert.That(after.PinnedAt).IsNull();
        await world.AssertConvergedAsync();
    }

    [Test]
    public async Task MobileWrites_SyncToDesktop_AndCaptureCanBeRetried()
    {
        await using var world = await SyncWorld.StartAsync(postgres);
        var desktop = await world.AddDeviceAsync();
        await desktop.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        await world.SettleAsync();
        using var browser = world.Server.NewBrowser();
        using var signedIn = await WebFlow.SignInAsync(world.Server, browser, SyncWorld.Email);
        var session = await WebFlow.SessionAsync(browser);
        var today = (await browser.GetFromJsonAsync<WebToday>("/v1/web/today"))!.Date;
        var id = Guid.NewGuid();
        var plannedDate = today.AddDays(1);
        var capture = new WebCaptureRequest("  Mobile task  ", null, plannedDate, id);
        using var withoutToken = await browser.PostAsJsonAsync("/v1/web/tasks", capture);
        await Assert.That(withoutToken.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        using var added = await WebFlow.PostAsync(browser, session, "/v1/web/tasks", capture);
        await Assert.That(added.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var task = (await added.Content.ReadFromJsonAsync<WebTask>())!;
        await Assert.That(task.Id).IsEqualTo(id);
        await Assert.That(task.ListId).IsEqualTo(SharedSeedIds.InboxId);
        await Assert.That(task.Title).IsEqualTo("Mobile task");
        using var replay = await WebFlow.PostAsync(browser, session, "/v1/web/tasks", capture);
        await Assert.That(replay.StatusCode).IsEqualTo(HttpStatusCode.OK);

        var addPath = $"/v1/web/tasks/{id}/add-to-my-day";
        using var addedToDay = await WebFlow.PostAsync(browser, session, addPath);
        await Assert.That(addedToDay.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That((await addedToDay.Content.ReadFromJsonAsync<WebTask>())!.PlannedDate).IsEqualTo(plannedDate);
        using var addAgain = await WebFlow.PostAsync(browser, session, addPath);
        await Assert.That(addAgain.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var day = (await browser.GetFromJsonAsync<WebToday>("/v1/web/today"))!;
        await Assert.That(day.Tasks.Single().Id).IsEqualTo(id);
        using var complete = await WebFlow.PostAsync(browser, session, $"/v1/web/tasks/{id}/complete");
        await Assert.That(complete.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await world.SettleAsync();
        var completed = (await desktop.Tasks.GetAsync(id.ToString("D")))!;
        await Assert.That(completed.Status).IsEqualTo(TaskItemStatus.Done);
        await Assert.That(completed.CompletedAtUtc).IsNotNull();
        await Assert.That(completed.PlannedDate).IsEqualTo(plannedDate);
        var finished = (await browser.GetFromJsonAsync<WebToday>("/v1/web/today"))!;
        await Assert.That(finished.Tasks.Single().IsTerminal).IsTrue();
        var desktopDay = new MyDayCommands(desktop.Store, desktop.Clock);
        var daySummary = await desktopDay.OpenAsync(today);
        await Assert.That(daySummary.FinishedCount).IsEqualTo(1);

        using var reopen = await WebFlow.PostAsync(browser, session, $"/v1/web/tasks/{id}/reopen");
        await Assert.That(reopen.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await world.SettleAsync();
        var reopened = (await desktop.Tasks.GetAsync(id.ToString("D")))!;
        await Assert.That(reopened.Status).IsEqualTo(TaskItemStatus.NotStarted);
        await Assert.That(reopened.CompletedAtUtc).IsNull();

        using var removed = await WebFlow.PostAsync(browser, session, $"/v1/web/tasks/{id}/remove-from-my-day");
        await Assert.That(removed.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await world.SettleAsync();
        var empty = (await browser.GetFromJsonAsync<WebToday>("/v1/web/today"))!;
        await Assert.That(empty.Tasks.Count).IsEqualTo(0);
        await Assert.That((await desktopDay.OpenAsync(today)).OpenCount).IsEqualTo(0);

        using var restored = await WebFlow.PostAsync(browser, session, addPath);
        await Assert.That(restored.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await world.SettleAsync();
        await Assert.That((await desktopDay.OpenAsync(today)).OpenCount).IsEqualTo(1);
        await Assert.That(await desktop.CountAsync("SELECT COUNT(*) FROM DayPlanItems;")).IsEqualTo(1L);

        await desktopDay.RemoveAsync(new DayItemCommand(Guid.NewGuid().ToString("D"), today, id.ToString("D")));
        await world.SettleAsync();
        var afterDesktopRemoval = (await browser.GetFromJsonAsync<WebToday>("/v1/web/today"))!;
        await Assert.That(afterDesktopRemoval.Tasks.Count).IsEqualTo(0);

        await using var db = ServerDatabase.Open(world.Server.ConnectionString);
        var changes = await db.SyncChanges.AsNoTracking().Where(change => change.EntityKey == id.ToString("D")).OrderBy(change => change.Seq).ToListAsync();
        await Assert.That(changes.Count).IsEqualTo(3);
        await Assert.That(changes.All(change => change.OriginDevice == session.DeviceId)).IsTrue();
        await Assert.That(SyncJson.ReadGroups(changes[1].Groups).Keys.Single()).IsEqualTo("status");
        await Assert.That(SyncJson.ReadGroups(changes[2].Groups).Keys.Single()).IsEqualTo("status");
    }

    [Test]
    public async Task EditAndOrder_MobileChangesReachDesktop_AndCarryIsRepeatable()
    {
        await using var world = await SyncWorld.StartAsync(postgres);
        var desktop = await world.AddDeviceAsync();
        await desktop.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        var tasks = new List<string>();
        foreach (var title in new[] { "First", "Second", "Carry me", "Finished yesterday" })
            tasks.Add((await desktop.Tasks.CaptureAsync(new(Guid.NewGuid().ToString("D"), "", title, null))).Task.Id);

        await world.SettleAsync();
        using var browser = world.Server.NewBrowser();
        using var signedIn = await WebFlow.SignInAsync(world.Server, browser, SyncWorld.Email);
        var session = await WebFlow.SessionAsync(browser);
        var today = (await browser.GetFromJsonAsync<WebToday>("/v1/web/today"))!.Date;
        var yesterday = today.AddDays(-1);
        var desktopDay = new MyDayCommands(desktop.Store, desktop.Clock);
        foreach (var id in tasks.Take(2))
            await desktopDay.AddAsync(new(Guid.NewGuid().ToString("D"), today, id));
        foreach (var id in tasks.Skip(2))
            await desktopDay.AddAsync(new(Guid.NewGuid().ToString("D"), yesterday, id));

        var completed = (await desktop.Tasks.GetAsync(tasks[3]))!;
        await desktop.Tasks.SetStatusAsync(new(Guid.NewGuid().ToString("D"), completed.Id, completed.Version, TaskItemStatus.Done, null));
        var idToEdit = tasks[2];
        var deadline = today.AddDays(5);
        var scheduled = (await desktop.Tasks.GetAsync(idToEdit))!;
        var dueTime = new TimeOnly(15, 30);
        await desktop.Tasks.UpdateDetailsAsync(new(Guid.NewGuid().ToString("D"), idToEdit, scheduled.Version, scheduled.Title,
            scheduled.Notes, null, null, null, deadline.AddDays(-1), dueTime, "UTC", TaskPriority.Normal, null, CapacityCategory.Personal));
        await world.SettleAsync();

        var editPath = $"/v1/web/tasks/{idToEdit}/edit";
        var patch = new { title = "Updated on phone", notes = "Draft from phone", status = 1, planOffset = 1, setDueDate = true, dueDate = deadline };
        using var edited = await WebFlow.PostAsync(browser, session, editPath, patch);
        edited.EnsureSuccessStatusCode();
        using var retry = await WebFlow.PostAsync(browser, session, editPath, patch);
        retry.EnsureSuccessStatusCode();
        var carry = new WebCarryDayRequest(today, yesterday);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var carried = await WebFlow.PostAsync(browser, session, "/v1/web/today/carry", carry);
            await Assert.That(carried.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        }

        var move = new WebMoveDayTaskRequest(today, Guid.Parse(idToEdit), Guid.Parse(tasks[0]), Before: true);
        using var moved = await WebFlow.PostAsync(browser, session, "/v1/web/today/move", move);
        await Assert.That(moved.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await browser.GetFromJsonAsync<WebToday>("/v1/web/today"))!.Tasks[0].Id.ToString("D")).IsEqualTo(idToEdit);
        using var movedBack = await WebFlow.PostAsync(browser, session, "/v1/web/today/move",
            move with { RelativeTo = Guid.Parse(tasks[1]), Before = false });
        await Assert.That(movedBack.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await world.SettleAsync();

        var day = (await browser.GetFromJsonAsync<WebToday>("/v1/web/today"))!;
        await Assert.That(string.Join(",", day.Tasks.Select(task => task.Id.ToString("D")))).IsEqualTo(string.Join(",", tasks.Take(3)));
        var onDesktop = (await desktop.Tasks.GetAsync(idToEdit))!;
        await Assert.That(onDesktop.Title).IsEqualTo("Updated on phone");
        await Assert.That(onDesktop.Notes).IsEqualTo("Draft from phone");
        await Assert.That(onDesktop.Status).IsEqualTo(TaskItemStatus.InProgress);
        await Assert.That(onDesktop.PlannedDate).IsEqualTo(today.AddDays(1));
        await Assert.That(onDesktop.DueDate).IsEqualTo(deadline);
        await Assert.That(onDesktop.DueTime).IsEqualTo(dueTime);
        await Assert.That(onDesktop.DueZoneId).IsEqualTo("UTC");
        await Assert.That(await desktop.TextAsync($"SELECT CAST(Position AS TEXT) FROM DayPlanItems WHERE TaskId = '{idToEdit}' AND DayPlanId IN (SELECT Id FROM DayPlans WHERE LocalDate = '{today:yyyy-MM-dd}');"))
            .IsEqualTo("2048");

        using var cleared = await WebFlow.PostAsync(browser, session, editPath, new { setPlannedDate = true });
        cleared.EnsureSuccessStatusCode();
        var current = (await cleared.Content.ReadFromJsonAsync<WebTask>())!;
        await Assert.That(current.PlannedDate).IsNull();
        await Assert.That(current.DueDate).IsEqualTo(deadline);
        await Assert.That(current.DueTime).IsEqualTo(dueTime);
        await Assert.That(current.IsOnMyDay).IsTrue();
        await world.SettleAsync();
        await Assert.That((await desktop.Tasks.GetAsync(idToEdit))!.PlannedDate).IsNull();

        await desktop.Tasks.UpdateDetailsAsync(new(Guid.NewGuid().ToString("D"), idToEdit,
            (await desktop.Tasks.GetAsync(idToEdit))!.Version, "Edited on desktop",
            onDesktop.Notes, null, null, null, deadline, null, null, TaskPriority.Normal, null, CapacityCategory.Personal));
        await world.SettleAsync();
        await Assert.That((await browser.GetFromJsonAsync<WebTask>($"/v1/web/tasks/{idToEdit}"))!.Title).IsEqualTo("Edited on desktop");
    }

    [Test]
    public async Task Complete_ConcurrentDesktopEdit_PreservesTitleAndRecordsReplacedStatus()
    {
        await using var world = await SyncWorld.StartAsync(postgres);
        var desktop = await world.AddDeviceAsync(start: world.Server.Clock.GetUtcNow().AddMinutes(-5));
        var reader = await world.AddDeviceAsync();
        await desktop.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        var task = (await desktop.Tasks.CaptureAsync(new(Guid.NewGuid().ToString("D"), "", "Original", null))).Task;
        await world.SettleAsync();
        using var browser = world.Server.NewBrowser();
        using var signedIn = await WebFlow.SignInAsync(world.Server, browser, SyncWorld.Email);
        var session = await WebFlow.SessionAsync(browser);

        var edited = (await desktop.Tasks.SetStatusAsync(new(Guid.NewGuid().ToString("D"), task.Id, task.Version, TaskItemStatus.InProgress, null))).Task;
        await desktop.Tasks.UpdateDetailsAsync(new(Guid.NewGuid().ToString("D"), task.Id, edited.Version, "Desktop title",
            task.Notes, null, null, null, null, null, null, TaskPriority.Normal, null, CapacityCategory.Personal));
        using var completed = await WebFlow.PostAsync(browser, session, $"/v1/web/tasks/{task.Id}/complete");
        await Assert.That(completed.StatusCode).IsEqualTo(HttpStatusCode.OK);

        await world.SettleAsync();
        foreach (var device in new[] { desktop, reader })
        {
            var merged = (await device.Tasks.GetAsync(task.Id))!;
            await Assert.That(merged.Title).IsEqualTo("Desktop title");
            await Assert.That(merged.Status).IsEqualTo(TaskItemStatus.Done);
        }

        var history = await desktop.TextAsync($"""
            SELECT SnapshotBefore FROM TaskHistory WHERE TaskId = '{task.Id}' AND EventKind = 'sync.merged'
              AND json_extract(SnapshotBefore, '$.groups.status.Status') = 1
            """);
        await Assert.That(history).IsNotNull();
        using var before = JsonDocument.Parse(history!);
        await Assert.That(before.RootElement.GetProperty("device").GetString()).IsEqualTo(ServerChangeWriter.DeviceId.ToString("N"));
        await world.AssertConvergedAsync();
    }
}
