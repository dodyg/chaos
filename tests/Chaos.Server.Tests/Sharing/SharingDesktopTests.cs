using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Chaos.Domain.Recurrence;
using Chaos.Server.Web;
using System.Text.Json;
using Chaos.Application.Abstractions;
using Chaos.Application.Attachments;
using Chaos.Application.Contracts;
using Chaos.Application.History;
using Chaos.Application.Containers;
using Chaos.Application.Planning;
using Chaos.Application.Pages;
using Chaos.Application.Queries;
using Chaos.Application.Spaces;
using Chaos.Application.Summaries;
using Chaos.Application.Tags;
using Chaos.Application.Views;
using Chaos.Application.Boards;
using Chaos.Domain.Reminders;
using Chaos.Domain.Summaries;
using Chaos.Domain.Tasks;
using Chaos.Application.Reminders;
using Chaos.Application.Tasks;
using Chaos.Infrastructure.Sync;
using Chaos.Infrastructure.Sqlite;
using Chaos.Infrastructure.Activity;
using Chaos.Infrastructure.Attachments;
using Chaos.Server.Data;
using Chaos.Server.Tests.Sync;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Tests.Sharing;

/// <summary>The seeded profile, Personal space and Inbox of one account; every later id is random.</summary>
internal sealed class AccountSeedIds(int account) : IIdGenerator
{
    private int _seeded;

    public Guid Profile => Seed(0);
    public Guid Space => Seed(1);
    public Guid Inbox => Seed(2);

    private Guid Seed(int index) => new(index, (short)account, 0, [0xA, 0xC, 0, 0, 0, 0, 0, (byte)account]);

    public Guid NewId() => _seeded < 3 ? Seed(_seeded++) : Guid.NewGuid();
}

/// <summary>One person with one or more desktops, and the space commands of each desktop.</summary>
internal sealed class SharingPerson
{
    public required string Email { get; init; }
    public required Guid AccountId { get; init; }
    public required Guid ProfileId { get; init; }
    public required List<SyncDevice> Devices { get; init; }
    public SyncDevice Desktop => Devices[0];

    public SpaceCommands Spaces(int device = 0) =>
        new(Devices[device].Store, Devices[device].Client, new SyncSpaceStreams(Devices[device].Store, Devices[device].Engine), Devices[device].Ids);
}

/// <summary>A hosted service on real PostgreSQL with several people, each on real desktops (PLAN3 Q4 step 6).</summary>
internal sealed class SharingWorld : IAsyncDisposable
{
    private readonly List<SyncDevice> _devices = [];
    private int _accounts;

    public required TestServer Server { get; init; }

    public static async Task<SharingWorld> StartAsync(PostgresServer postgres) => new() { Server = await TestServer.StartAsync(postgres) };

    public async Task<SharingPerson> AddPersonAsync(string email, string displayName, int devices = 1, SyncEngineOptions? options = null)
    {
        var account = ++_accounts;
        var list = new List<SyncDevice>();
        Guid profile = default;
        for (var index = 0; index < devices; index++)
        {
            var seeds = new AccountSeedIds(account);
            profile = seeds.Profile;
            var device = await SyncDevice.StartAsync(Server, email, new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero),
                options ?? new SyncEngineOptions { Jitter = () => 0 }, joined: true, seedIds: seeds);
            list.Add(device);
            _devices.Add(device);
            if (index == 0)
            {
                // The join flow binds the account's canonical ids on its first desktop; the tests do it directly.
                await using var db = ServerDatabase.Open(Server.ConnectionString);
                await db.Accounts.Where(a => a.PrimaryEmail == email).ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.ProfileId, seeds.Profile)
                    .SetProperty(a => a.PersonalSpaceId, seeds.Space)
                    .SetProperty(a => a.InboxId, seeds.Inbox)
                    .SetProperty(a => a.DisplayName, displayName));
            }
        }

        await using var read = ServerDatabase.Open(Server.ConnectionString);
        var id = await read.Accounts.Where(a => a.PrimaryEmail == email).Select(a => a.Id).SingleAsync();
        return new SharingPerson { Email = email, AccountId = id, ProfileId = profile, Devices = list };
    }

    /// <summary>Syncs every desktop in turn until a whole round pushes and pulls nothing.</summary>
    public async Task SettleAsync()
    {
        for (var round = 0; round < 10; round++)
        {
            var busy = false;
            foreach (var device in _devices)
            {
                var result = await device.SyncAsync();
                if (result.Problem is not null)
                {
                    throw new InvalidOperationException("A sync cycle failed: " + result.Problem);
                }

                busy |= result.Pushed > 0 || result.Pulled > 0 || result.SnapshotUsed;
            }

            if (!busy)
            {
                return;
            }
        }

        throw new InvalidOperationException("The desktops did not settle within ten rounds.");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var device in _devices)
        {
            await device.DisposeAsync();
        }

        await Server.DisposeAsync();
    }
}

/// <summary>
/// PLAN3 Q4 exit: two people share a space end to end through real desktops (real SQLite, real
/// <see cref="SyncEngine"/>, real <see cref="SpaceCommands"/>) against the in-process service on real PostgreSQL.
/// </summary>
[ClassDataSource<PostgresServer>(Shared = SharedType.PerTestSession)]
public sealed class SharingDesktopTests(PostgresServer postgres)
{
    private static string Op() => Guid.NewGuid().ToString();

    [Test]
    public async Task EachAssignment_ThreeMembersSeeTheirWorkAndOfflineCompletionsConverge()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("assignment-three-a@example.com", "Ada");
        var b = await world.AddPersonAsync("assignment-three-b@example.com", "Bo");
        var c = await world.AddPersonAsync("assignment-three-c@example.com", "Cy");
        var (space, _, taskId) = await ShareAsync(world, a, b);
        await c.Spaces().JoinWithLinkAsync(await InviteAsync(a, space));
        await world.SettleAsync();
        var current = (await a.Desktop.Tasks.GetAsync(taskId))!;
        foreach (var person in new[] { a, b, c })
            current = (await a.Desktop.Tasks.ChangeAssigneeAsync(new(Op(), taskId, current.Version, person.ProfileId.ToString("D"), true))).Task;
        current = (await a.Desktop.Tasks.SetAssignModeAsync(new(Op(), taskId, current.Version, TaskAssignMode.Each))).Task;
        await world.SettleAsync();
        foreach (var person in new[] { a, b, c })
        {
            var page = await new TaskQueries(person.Desktop.Store, person.Desktop.Clock).RunAsync(new TaskQuerySpec { View = TaskView.AssignedToMe });
            await Assert.That(page.Rows.Select(row => row.Task.Id)).Contains(taskId);
        }
        await a.Desktop.Tasks.SetStatusAsync(new(Op(), taskId, current.Version, TaskItemStatus.Done, null));
        await world.SettleAsync();
        b.Desktop.Clock.Now = b.Desktop.Clock.Now.AddMinutes(1);
        c.Desktop.Clock.Now = c.Desktop.Clock.Now.AddMinutes(2);
        var bTask = (await b.Desktop.Tasks.GetAsync(taskId))!;
        var cTask = (await c.Desktop.Tasks.GetAsync(taskId))!;
        await b.Desktop.Tasks.SetStatusAsync(new(Op(), taskId, bTask.Version, TaskItemStatus.Done, null));
        await c.Desktop.Tasks.SetStatusAsync(new(Op(), taskId, cTask.Version, TaskItemStatus.Done, null));
        await Assert.That((await b.Desktop.Tasks.GetAsync(taskId))!.Status).IsEqualTo(TaskItemStatus.NotStarted);
        await Assert.That((await c.Desktop.Tasks.GetAsync(taskId))!.Status).IsEqualTo(TaskItemStatus.NotStarted);
        await world.SettleAsync();
        foreach (var person in new[] { a, b, c })
        {
            var task = (await person.Desktop.Tasks.GetAsync(taskId))!;
            await Assert.That(task.Status).IsEqualTo(TaskItemStatus.Done);
            await Assert.That(task.CompletedAtUtc).IsEqualTo(c.Desktop.Clock.Now);
        }
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task PhoneOccurrenceCompletion_ConvergesWithDesktopAndKeepsRotation(bool race, bool timed)
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("repeat-owner@example.com", "Ada");
        var editor = await world.AddPersonAsync("repeat-editor@example.com", "Bo");
        var (_, listId, taskId) = await ShareAsync(world, owner, editor);
        var now = world.Server.Clock.GetUtcNow();
        var zoneId = timed ? "Africa/Cairo" : "UTC";
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.FindSystemTimeZoneById(zoneId)).DateTime);
        var rule = new RecurrenceRule(timed ? RecurrenceMode.AfterCompletion : RecurrenceMode.FixedSchedule,
            RecurrenceFrequency.Day, 1, day, timed ? new TimeOnly(9, 0) : null, zoneId, [], null, null, null, null,
            RecurrenceEndKind.Count, 2, null);
        owner.Desktop.Clock.Now = now;
        editor.Desktop.Clock.Now = now.AddMinutes(1);
        await new SubtaskCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock)
            .AddAsync(new(Op(), taskId, "Recurring checklist item", null));
        await owner.Desktop.Store.ExecuteAsync(async (data, ct) =>
        {
            await data.ReminderRules.AddAsync(new()
            {
                Id = Op(), TaskId = taskId, ProfileId = owner.ProfileId.ToString("D"), Anchor = ReminderAnchor.Planned,
                OffsetMinutes = -15, Enabled = true, Version = 1, CreatedAtUtc = now, UpdatedAtUtc = now,
            }, ct);
            return 0;
        });
        var original = (await owner.Desktop.Tasks.GetAsync(taskId))!;
        var recurring = new RecurrenceCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock);
        await recurring.StartAsync(new(Op(), taskId, original.Version, rule, new Rotation(
            [owner.ProfileId.ToString("D"), editor.ProfileId.ToString("D")], 0)));
        await world.SettleAsync();

        using var phone = world.Server.NewBrowser();
        // Complete from the other account to exercise the owner's private reminder restoration.
        using var signedIn = await WebFlow.SignInAsync(world.Server, phone, editor.Email);
        var session = await WebFlow.SessionAsync(phone);
        var complete = $"/v1/web/tasks/{taskId}/complete";
        if (race)
        {
            var offlineCopy = (await editor.Desktop.Tasks.GetAsync(taskId))!;
            await editor.Desktop.Tasks.SetStatusAsync(new(Op(), taskId, offlineCopy.Version, TaskItemStatus.Done, OpenSubtaskChoice.KeepOpen));
        }

        using var completed = await WebFlow.PostAsync(phone, session, complete);
        await Assert.That(completed.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var first = (await completed.Content.ReadFromJsonAsync<WebTask>())!;
        await Assert.That(first.IsTerminal).IsTrue();
        await Assert.That(first.NextOccurrence!.Date).IsEqualTo(day.AddDays(1));
        await Assert.That(first.NextOccurrence.Assignees.Single().MemberId).IsEqualTo(editor.ProfileId);

        using var retried = await WebFlow.PostAsync(phone, session, complete);
        await Assert.That((await retried.Content.ReadFromJsonAsync<WebTask>())!.NextOccurrence!.Id).IsEqualTo(first.NextOccurrence.Id);
        await world.SettleAsync();

        var web = (await phone.GetFromJsonAsync<WebTask>($"/v1/web/tasks/{taskId}"))!;
        var successor = web.NextOccurrence!;
        foreach (var device in new[] { owner.Desktop, editor.Desktop })
        {
            var detail = (await new RecurrenceCommands(device.Store, device.Ids, device.Clock).GetForTaskAsync(taskId))!;
            await Assert.That(detail.Occurrences.Count).IsEqualTo(2);
            await Assert.That(detail.Occurrences.Single(row => row.State == OccurrenceState.Active).TaskId).IsEqualTo(successor.Id.ToString("D"));
            await Assert.That((await device.Tasks.GetAsync(successor.Id.ToString("D")))!.PlannedDate).IsEqualTo(day.AddDays(1));
            await Assert.That((await device.Tasks.ListAssigneesAsync(successor.Id.ToString("D"))).Single().MemberId)
                .IsEqualTo(editor.ProfileId.ToString("D"));
        }
        var copied = await owner.Desktop.Store.QueryAsync(async (data, ct) =>
            (Children: await data.Subtasks.ListByTaskAsync(successor.Id.ToString("D"), ct),
             Reminders: await data.ReminderRules.ListByTaskAsync(successor.Id.ToString("D"), ct)));
        await Assert.That(copied.Children.Single().Title).IsEqualTo("Recurring checklist item");
        await Assert.That(copied.Children.Single().Status).IsEqualTo(TaskItemStatus.NotStarted);
        await Assert.That(copied.Reminders.Single().OffsetMinutes).IsEqualTo(-15);
        var list = await phone.GetFromJsonAsync<JsonElement>($"/v1/web/lists/{listId}/tasks");
        await Assert.That(list.GetProperty("tasks").EnumerateArray().Count(row => row.GetProperty("isRecurring").GetBoolean()
            && !row.GetProperty("isTerminal").GetBoolean())).IsEqualTo(1);

        using var last = await WebFlow.PostAsync(phone, session, $"/v1/web/tasks/{successor.Id}/complete");
        last.EnsureSuccessStatusCode();
        await Assert.That((await last.Content.ReadFromJsonAsync<WebTask>())!.NextOccurrence).IsNull();
    }

    [Test]
    public async Task PhoneParts_CloseOnlyAfterBothAssigneesAndRefuseViewer()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("parts-owner@example.com", "Ada");
        var editor = await world.AddPersonAsync("parts-editor@example.com", "Bo");
        var viewer = await world.AddPersonAsync("parts-viewer@example.com", "Cy");
        var (space, _, taskId) = await ShareAsync(world, owner, editor);
        await viewer.Spaces().JoinWithLinkAsync(await InviteAsync(owner, space, SpaceMember.ViewerRole));

        var current = (await owner.Desktop.Tasks.GetAsync(taskId))!;
        foreach (var person in new[] { owner, editor })
            current = (await owner.Desktop.Tasks.ChangeAssigneeAsync(new(Op(), taskId, current.Version, person.ProfileId.ToString("D"), true))).Task;
        await owner.Desktop.Tasks.SetAssignModeAsync(new(Op(), taskId, current.Version, TaskAssignMode.Each));
        await world.SettleAsync();

        using var ownerPhone = world.Server.NewBrowser();
        using var editorPhone = world.Server.NewBrowser();
        using var viewerPhone = world.Server.NewBrowser();
        using var ownerSignIn = await WebFlow.SignInAsync(world.Server, ownerPhone, owner.Email);
        using var editorSignIn = await WebFlow.SignInAsync(world.Server, editorPhone, editor.Email);
        using var viewerSignIn = await WebFlow.SignInAsync(world.Server, viewerPhone, viewer.Email);
        var ownerSession = await WebFlow.SessionAsync(ownerPhone);
        var editorSession = await WebFlow.SessionAsync(editorPhone);
        var viewerSession = await WebFlow.SessionAsync(viewerPhone);
        var path = $"/v1/web/tasks/{taskId}/complete";
        using var denied = await WebFlow.PostAsync(viewerPhone, viewerSession, path);
        await Assert.That(denied.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);

        using var first = await WebFlow.PostAsync(ownerPhone, ownerSession, path);
        first.EnsureSuccessStatusCode();
        var open = (await first.Content.ReadFromJsonAsync<WebTask>())!;
        await Assert.That(open.IsTerminal).IsFalse();
        await Assert.That(open.Assignees.Single(assignee => assignee.CompletedAt is null).MemberId).IsEqualTo(editor.ProfileId);
        using var retry = await WebFlow.PostAsync(ownerPhone, ownerSession, path);
        var retried = (await retry.Content.ReadFromJsonAsync<WebTask>())!;
        await Assert.That(retried.Assignees.Single(assignee => assignee.IsMe).CompletedAt)
            .IsEqualTo(open.Assignees.Single(assignee => assignee.IsMe).CompletedAt);
        await world.SettleAsync();
        await Assert.That((await editor.Desktop.Tasks.GetAsync(taskId))!.Status).IsEqualTo(TaskItemStatus.NotStarted);

        using var last = await WebFlow.PostAsync(editorPhone, editorSession, path);
        last.EnsureSuccessStatusCode();
        var done = (await last.Content.ReadFromJsonAsync<WebTask>())!;
        await Assert.That(done.IsTerminal).IsTrue();
        await Assert.That(done.Assignees.All(assignee => assignee.CompletedAt is not null)).IsTrue();
        await world.SettleAsync();
        foreach (var device in new[] { owner.Desktop, editor.Desktop })
            await Assert.That((await device.Tasks.GetAsync(taskId))!.Status).IsEqualTo(TaskItemStatus.Done);

        await using var db = ServerDatabase.Open(world.Server.ConnectionString);
        await Assert.That(await db.SyncChanges.CountAsync(row => row.AccountId == Guid.Parse(space) && row.Kind == "task_assignee"
            && row.EntityKey == taskId + "|" + owner.ProfileId.ToString("D") && row.OriginDevice == ownerSession.DeviceId)).IsEqualTo(1);
    }

    [Test]
    public async Task PhoneCalendar_RespectsSpaceAndMeetingPrivacy_AndReschedulesThroughSync()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var now = new DateTimeOffset(2026, 11, 23, 22, 30, 0, TimeSpan.Zero);
        world.Server.Clock.Advance(now - world.Server.Clock.GetUtcNow());
        var owner = await world.AddPersonAsync("agenda-owner@example.com", "Ada");
        var viewer = await world.AddPersonAsync("agenda-viewer@example.com", "Bo");
        foreach (var person in new[] { owner, viewer })
        {
            await person.Desktop.ExecuteAsync("UPDATE Profiles SET ZoneId = 'Africa/Cairo';");
            await person.Desktop.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        }
        var (space, _, taskId) = await ShareAsync(world, owner, viewer);
        await owner.Spaces().ChangeRoleAsync(space, viewer.ProfileId.ToString("D"), SpaceMember.ViewerRole);
        var start = new DateOnly(2026, 11, 24);
        var due = start.AddDays(13);
        var task = (await owner.Desktop.Tasks.GetAsync(taskId))!;
        await owner.Desktop.Tasks.UpdateDetailsAsync(new(Op(), taskId, task.Version, task.Title, task.Notes,
            start, new TimeOnly(9, 0), "Africa/Cairo", due, null, null, TaskPriority.Normal, 45, CapacityCategory.Personal));

        var personal = (await owner.Desktop.Tasks.CaptureAsync(new(Op(), "", "Private task", null))).Task;
        await owner.Desktop.Tasks.UpdateDetailsAsync(new(Op(), personal.Id, personal.Version, personal.Title, personal.Notes,
            start, null, null, null, null, null, TaskPriority.Normal, null, CapacityCategory.Personal));
        await AddCalendarAsync(owner, "Ada meeting", now.AddHours(-1), now.AddHours(1));
        await AddCalendarAsync(viewer, "Bo meeting", now.AddHours(2), now.AddHours(3));
        await world.SettleAsync();

        using var ownerPhone = world.Server.NewBrowser();
        using var viewerPhone = world.Server.NewBrowser();
        using var ownerSignIn = await WebFlow.SignInAsync(world.Server, ownerPhone, owner.Email);
        using var viewerSignIn = await WebFlow.SignInAsync(world.Server, viewerPhone, viewer.Email);
        var own = (await ownerPhone.GetFromJsonAsync<WebCalendar>("/v1/web/calendar"))!;
        await Assert.That(own.Start).IsEqualTo(start);
        await Assert.That(own.Days.Count).IsEqualTo(14);
        await Assert.That(own.Days[0].Entries.Select(entry => entry.TaskId)).Contains(Guid.Parse(personal.Id));
        await Assert.That(own.Days[0].Meetings.Single().Title).IsEqualTo("Ada meeting");
        await Assert.That(own.Days[0].Meetings.Single().Start).IsEqualTo("00:00");
        await Assert.That(own.Days[0].Meetings.Single().End).IsEqualTo("01:30");
        await Assert.That(own.MeetingsAsOf).IsEqualTo(now);
        var other = (await viewerPhone.GetFromJsonAsync<WebCalendar>("/v1/web/calendar"))!;
        await Assert.That(other.Days[0].Entries.Single().TaskId).IsEqualTo(Guid.Parse(taskId));
        await Assert.That(other.Days[0].Meetings.Single().Title).IsEqualTo("Bo meeting");

        var sharedPath = $"/v1/web/calendar?space={space}";
        var ownerShared = (await ownerPhone.GetFromJsonAsync<WebCalendar>(sharedPath))!;
        var viewerShared = (await viewerPhone.GetFromJsonAsync<WebCalendar>(sharedPath))!;
        await Assert.That(ownerShared.Days.SelectMany(day => day.Meetings).Count()).IsEqualTo(0);
        await Assert.That(viewerShared.Days.SelectMany(day => day.Meetings).Count()).IsEqualTo(0);
        var planned = ownerShared.Days[0].Entries.Single();
        await Assert.That(planned).IsEqualTo(new WebCalendarEntry(Guid.Parse(taskId), task.Title, Guid.Parse(space), "planned", new TimeOnly(9, 0), 45));
        await Assert.That(viewerShared.Days[0].Entries.Single()).IsEqualTo(planned);
        await Assert.That(viewerShared.Days[^1].Entries.Single().Kind).IsEqualTo("due");
        var personalPath = $"/v1/web/calendar?space={personal.SpaceId}";
        var personalOnly = (await ownerPhone.GetFromJsonAsync<WebCalendar>(personalPath))!;
        await Assert.That(personalOnly.Days[0].Entries.Single().TaskId).IsEqualTo(Guid.Parse(personal.Id));
        await Assert.That(personalOnly.Days[0].Meetings.Single().Title).IsEqualTo("Ada meeting");
        using var forbiddenSpace = await viewerPhone.GetAsync(personalPath);
        await Assert.That(forbiddenSpace.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        var next = (await ownerPhone.GetFromJsonAsync<WebCalendar>($"/v1/web/calendar?start={start.AddDays(14):yyyy-MM-dd}"))!;
        await Assert.That(next.Days.SelectMany(day => day.Entries).Count()).IsEqualTo(0);

        var edit = new { setPlannedDate = true, plannedDate = start.AddDays(1) };
        using var denied = await WebFlow.PostAsync(viewerPhone, await WebFlow.SessionAsync(viewerPhone), $"/v1/web/tasks/{taskId}/edit", edit);
        await Assert.That(denied.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        using var moved = await WebFlow.PostAsync(ownerPhone, await WebFlow.SessionAsync(ownerPhone), $"/v1/web/tasks/{taskId}/edit", edit);
        moved.EnsureSuccessStatusCode();
        await world.SettleAsync();
        var desktopTask = (await owner.Desktop.Tasks.GetAsync(taskId))!;
        await Assert.That(desktopTask.PlannedDate).IsEqualTo(edit.plannedDate);
        await Assert.That(desktopTask.PlannedTime).IsEqualTo(planned.Time);
        await Assert.That(desktopTask.DueDate).IsEqualTo(due);

        async Task AddCalendarAsync(SharingPerson person, string title, DateTimeOffset begin, DateTimeOffset end)
        {
            var sourceId = Guid.NewGuid().ToString("D");
            await person.Desktop.Store.ExecuteAsync(async (session, ct) =>
            {
                await session.Calendars.AddSourceAsync(new CalendarSourceRecord
                {
                    Id = sourceId, Version = 1, CreatedAtUtc = now, UpdatedAtUtc = now, Provider = CalendarProvider.Google,
                    ExternalId = "primary", Name = "Calendar", Color = "#123456", CountsAsBusy = true, Enabled = true, Position = 0,
                }, ct);
                await session.Calendars.ReplaceEventsAsync(sourceId,
                    [new CalendarEventRecord(sourceId, "meeting", begin, end, false, null, null,
                        title, null, "https://example.com/join", null, true, now)], ct);
                await session.Calendars.SaveStateAsync(new CalendarSourceState(sourceId, now, now, null, null, null), ct);
                return 0;
            }, CancellationToken.None);
        }
    }

    [Test]
    public async Task Phase3_PhoneAgendaAndCapture_SyncDatesAndDeduplicateRetriedText()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var target = new DateTimeOffset(2026, 11, 23, 21, 55, 0, TimeSpan.Zero);
        world.Server.Clock.Advance(target - world.Server.Clock.GetUtcNow());
        var person = await world.AddPersonAsync("mobile-planning@example.com", "Ada");
        var device = person.Desktop;
        device.Clock.Now = world.Server.Clock.GetUtcNow();
        await device.ExecuteAsync("UPDATE Profiles SET ZoneId = 'Africa/Cairo';");
        await device.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        var today = new DateOnly(2026, 11, 23);
        var draftTask = (await device.Tasks.CaptureAsync(new(Op(), "", "Agenda task", null))).Task;
        var week = new MyWeekCommands(device.Store, device.Ids, device.Clock);
        var start = (await week.OpenAsync(today)).WeekStart;
        var planned = today;
        var due = start.AddDays(4);
        await device.Tasks.UpdateDetailsAsync(new(Op(), draftTask.Id, draftTask.Version, draftTask.Title,
            "", planned, null, null, due, null, null, TaskPriority.Normal, null, CapacityCategory.Personal));
        var opened = (await week.StartDraftAsync(new(Op(), start))).Week;
        var draft = WeekDraft.Empty with { Assignments = [new(draftTask.Id, planned)], Step = 3 };
        var saved = (await week.SaveDraftAsync(new(Op(), start, opened.DraftRevision, draft))).Week;
        await week.ConfirmAsync(new(Op(), start, saved.DraftRevision));

        var pages = new PageCommands(device.Store, device.Ids, device.Clock);
        await pages.AppendToDailyAsync(new(Op(), today, "Earlier desktop text"));
        await world.SettleAsync();

        using var phone = world.Server.NewBrowser();
        using var signedIn = await WebFlow.SignInAsync(world.Server, phone, person.Email);
        var session = await WebFlow.SessionAsync(phone);
        var agenda = (await phone.GetFromJsonAsync<WebWeek>("/v1/web/week"))!;
        var entry = agenda.Entries.Single(item => item.Task.Id.ToString("D") == draftTask.Id);
        await Assert.That(agenda.Start).IsEqualTo(start);
        await Assert.That(entry.PlannedDate).IsEqualTo(planned);
        await Assert.That(entry.DueDate).IsEqualTo(due);

        var rescheduled = today.AddDays(1);
        using var edit = await WebFlow.PostAsync(phone, session, $"/v1/web/tasks/{draftTask.Id}/edit", new { setPlannedDate = true, plannedDate = rescheduled });
        edit.EnsureSuccessStatusCode();
        var next = (await phone.GetFromJsonAsync<WebWeek>("/v1/web/week"))!.Entries.Single(item => item.Task.Id.ToString("D") == draftTask.Id);
        await Assert.That(next.PlannedDate).IsEqualTo(rescheduled);
        await Assert.That(next.DueDate).IsEqualTo(due);

        var note = new WebTextCapture("Phone pad note", Guid.NewGuid());
        var append = new WebTextCapture("Phone daily entry", Guid.NewGuid());
        async Task SubmitText()
        {
            using var captured = await WebFlow.PostAsync(phone, session, "/v1/web/pad", note);
            using var appended = await WebFlow.PostAsync(phone, session, "/v1/web/pages/daily/append", append);
            await Assert.That(captured.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
            await Assert.That(appended.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        }

        await SubmitText();
        // UTC still has the same date, while the profile date has rolled over.
        world.Server.Clock.Advance(TimeSpan.FromMinutes(10));
        await SubmitText();
        await world.SettleAsync();

        var task = (await device.Tasks.GetAsync(draftTask.Id))!;
        await Assert.That(task.PlannedDate).IsEqualTo(rescheduled);
        await Assert.That(task.DueDate).IsEqualTo(due);
        var page = (await pages.GetDailyAsync(today))!.Page;
        await Assert.That(page.RawMarkdown).IsEqualTo("Earlier desktop text\n\nPhone daily entry\n");
        await Assert.That(await pages.GetDailyAsync(today.AddDays(1))).IsNull();
        var pad = await device.Store.QueryAsync((store, ct) => store.Pad.ListBySpaceAsync(draftTask.SpaceId, false, ct));
        await Assert.That(pad.Single().RawMarkdown).IsEqualTo("Phone pad note");
    }

    [Test]
    public async Task Phase3_PhoneCollaboration_PreservesAuthorAndDelegationOutcomes()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("mobile-work-owner@example.com", "Ada");
        var recipient = await world.AddPersonAsync("mobile-work-recipient@example.com", "Bo");
        var (space, list, firstId) = await ShareAsync(world, owner, recipient);
        var first = (await owner.Desktop.Tasks.GetAsync(firstId))!;
        var second = (await owner.Desktop.Tasks.CaptureAsync(new(Op(), list, "Second delegation", null))).Task;
        var commands = new DelegationCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock);
        async Task<DelegationMutationResult> Delegate(TaskRecord task) =>
            await commands.DelegateAsync(new(Op(), task.Id, task.Version, recipient.ProfileId.ToString("D"), "Please take this", null, null, false,
                new FollowUpSpec(FollowUpKind.Fixed, owner.Desktop.Clock.Now.AddHours(2), null, null)));

        var toAccept = await Delegate(first);
        var toDecline = await Delegate(second);
        await world.SettleAsync();

        using var phone = world.Server.NewBrowser();
        using var signedIn = await WebFlow.SignInAsync(world.Server, phone, recipient.Email);
        var session = await WebFlow.SessionAsync(phone);
        var assigned = (await phone.GetFromJsonAsync<WebAssigned>("/v1/web/assigned"))!;
        await Assert.That(assigned.Tasks.Select(task => task.Id.ToString("D"))).IsEquivalentTo([first.Id, second.Id]);
        var detail = (await phone.GetFromJsonAsync<WebTask>($"/v1/web/tasks/{first.Id}"))!;
        await Assert.That(detail.Delegation!.CanRespond).IsTrue();

        var reply = new WebTextCapture("I’ll start today.", Guid.NewGuid());
        var replyPath = $"/v1/web/tasks/{first.Id}/reply";
        using var posted = await WebFlow.PostAsync(phone, session, replyPath, reply);
        posted.EnsureSuccessStatusCode();
        using var retry = await WebFlow.PostAsync(phone, session, replyPath, reply);
        retry.EnsureSuccessStatusCode();

        using var accepted = await WebFlow.PostAsync(phone, session, $"/v1/web/tasks/{first.Id}/delegations/{toAccept.Delegation.Id}/respond",
            new WebDelegationResponse(true, null, Guid.NewGuid()));
        accepted.EnsureSuccessStatusCode();
        await owner.Spaces().ChangeRoleAsync(space, recipient.ProfileId.ToString("D"), SpaceMember.ViewerRole);
        using var forbiddenAccept = await WebFlow.PostAsync(phone, session, $"/v1/web/tasks/{second.Id}/delegations/{toDecline.Delegation.Id}/respond",
            new WebDelegationResponse(true, null, Guid.NewGuid()));
        await Assert.That(forbiddenAccept.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        using var declined = await WebFlow.PostAsync(phone, session, $"/v1/web/tasks/{second.Id}/delegations/{toDecline.Delegation.Id}/respond",
            new WebDelegationResponse(false, "I am unavailable.", Guid.NewGuid()));
        declined.EnsureSuccessStatusCode();
        await world.SettleAsync();

        await Assert.That((await commands.GetForTaskAsync(first.Id)).Live.Single().Delegation.State).IsEqualTo(DelegationState.Accepted);
        var returned = (await commands.GetForTaskAsync(second.Id)).History.Single().Delegation;
        await Assert.That(returned.State).IsEqualTo(DelegationState.Declined);
        await Assert.That(returned.Response).IsEqualTo("I am unavailable.");
        var followUp = await owner.Desktop.Store.QueryAsync((data, ct) => data.Waiting.FindActiveFollowUpAsync(second.Id, ct));
        await Assert.That(followUp).IsNull();
        var rows = await owner.Desktop.Tasks.ListAssigneesAsync(second.Id);
        await Assert.That(rows.Single(row => row.DeletedAtUtc is null).MemberId).IsEqualTo(owner.ProfileId.ToString("D"));
        var diary = await owner.Desktop.Store.QueryAsync((data, ct) => data.Diary.ListByTaskAsync(first.Id, false, ct));
        await Assert.That(diary.Single(entry => entry.RawMarkdown == reply.Markdown).AuthorProfileId).IsEqualTo(recipient.ProfileId.ToString("D"));

        await owner.Spaces().RemoveMemberAsync(space, recipient.ProfileId.ToString("D"));
        var removed = (await phone.GetFromJsonAsync<WebAssigned>("/v1/web/assigned"))!;
        await Assert.That(removed.Tasks).IsEmpty();
        using var refused = await WebFlow.PostAsync(phone, session, replyPath, new WebTextCapture("After removal", Guid.NewGuid()));
        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task StandardViews_MatchDesktopForDatesStatusesAndDelegation()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("standard-views-owner@example.com", "Ada");
        var recipient = await world.AddPersonAsync("standard-views-recipient@example.com", "Bo");
        var (_, list, sharedId) = await ShareAsync(world, owner, recipient);
        var desktop = owner.Desktop;
        desktop.Clock.Now = world.Server.Clock.GetUtcNow();
        await desktop.ExecuteAsync("UPDATE Profiles SET ZoneId = 'Africa/Cairo';");
        await desktop.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        var today = DateOnly.FromDateTime(desktop.Clock.Now.UtcDateTime.AddHours(2));

        async Task<TaskRecord> Dated(string title, DateOnly? planned, DateOnly? due, string container = "")
        {
            var task = (await desktop.Tasks.CaptureAsync(new(Op(), container, title, null))).Task;
            return (await desktop.Tasks.UpdateDetailsAsync(new(Op(), task.Id, task.Version, task.Title, null,
                planned, null, null, due, null, null, TaskPriority.Normal, null, CapacityCategory.Personal))).Task;
        }

        var dueToday = await Dated("Due today", null, today);
        var upcoming = await Dated("Earliest future date", today.AddDays(12), today.AddDays(2));
        await Dated("Planned tomorrow", today.AddDays(1), null);
        var overdue = await Dated("Past deadline", null, today.AddDays(-1));
        await Dated("Past plan only", today.AddDays(-1), null);
        var waiting = await Dated("Waiting", null, null);
        var done = await Dated("Completed", today, null);
        await desktop.Tasks.SetStatusAsync(new(Op(), waiting.Id, waiting.Version, TaskItemStatus.Waiting, null));
        await desktop.Tasks.SetStatusAsync(new(Op(), done.Id, done.Version, TaskItemStatus.Done, null));
        await Dated("Shared deadline", today, today.AddDays(-1), list);
        var shared = (await desktop.Tasks.GetAsync(sharedId))!;
        await new DelegationCommands(desktop.Store, desktop.Ids, desktop.Clock).DelegateAsync(
            new(Op(), shared.Id, shared.Version, recipient.ProfileId.ToString("D"), "Please take this", null, null, false,
                new FollowUpSpec(FollowUpKind.Fixed, desktop.Clock.Now.AddHours(2), null, null)));
        await world.SettleAsync();

        using var phone = world.Server.NewBrowser();
        using var login = await WebFlow.SignInAsync(world.Server, phone, owner.Email);
        var queries = new TaskQueries(desktop.Store, desktop.Clock);
        foreach (var (name, view, expected) in new[]
        {
            ("today", TaskView.Today, dueToday.Id), ("upcoming", TaskView.Upcoming, upcoming.Id),
            ("overdue", TaskView.Overdue, overdue.Id), ("waiting", TaskView.Waiting, waiting.Id),
            ("recently-completed", TaskView.RecentlyCompleted, done.Id), ("assigned", TaskView.AssignedToMe, dueToday.Id),
            ("delegated", TaskView.DelegatedByMe, sharedId),
        })
        {
            var result = (await phone.GetFromJsonAsync<WebStandardViewPage>($"/v1/web/standard-views/{name}"))!;
            var mobileIds = result.Tasks.Select(item => item.Id.ToString("D")).ToArray();
            var desktopRows = await queries.RunAsync(new() { View = view });
            await Assert.That(mobileIds).Contains(expected);
            await Assert.That(string.Join(',', mobileIds)).IsEqualTo(string.Join(',', desktopRows.Rows.Select(row => row.Task.Id)));
            await Assert.That(result.Total).IsEqualTo(mobileIds.Length);
        }

        var later = (await phone.GetFromJsonAsync<WebStandardViewPage>("/v1/web/standard-views/upcoming?offset=1"))!;
        await Assert.That(later.Tasks.Single().Id.ToString("D")).IsEqualTo(upcoming.Id);
        await Assert.That(later.Total).IsEqualTo(2);
        using var unknown = await phone.GetAsync("/v1/web/standard-views/unknown");
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Phase4_SavedViewMatchesDesktopOrderAndOwningSpace()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("saved-view-owner@example.com", "Ada");
        var editor = await world.AddPersonAsync("saved-view-editor@example.com", "Bo");
        var (space, list, firstId) = await ShareAsync(world, owner, editor);
        var tasks = owner.Desktop.Tasks;
        await owner.Desktop.ExecuteAsync("UPDATE SyncState SET BackfillPending = 1 WHERE Id = 1;");
        var first = (await tasks.GetAsync(firstId))!;
        var second = (await tasks.CaptureAsync(new(Op(), list, "Alpha match", null))).Task;
        var outside = (await tasks.CaptureAsync(new(Op(), "", "Zulu outside", null))).Task;
        var excluded = (await tasks.CaptureAsync(new(Op(), list, "Tango excluded", null))).Task;
        foreach (var task in new[] { first, second, outside })
            await tasks.UpdateDetailsAsync(new(Op(), task.Id, task.Version, task.Title, task.Notes, null, null, null, null, null, null,
                TaskPriority.High, null, CapacityCategory.Personal));

        const string filter = """{"v":1,"match":"all","items":[{"field":"priority","op":"atLeast","value":"High"},{"field":"status","op":"in","value":["NotStarted"]}]}""";
        const string layout = """{"v":1,"kind":"list","sort":{"field":"title","dir":"desc"}}""";
        var commands = new SavedViewCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock);
        var personal = (await commands.SaveAsync(new(Op(), null, 0, "Priority work", null, null, filter, layout, false, false))).View;
        var shared = (await commands.ShareAsync(Op(), personal.Id, space)).View;
        await world.SettleAsync();
        var desktop = await new SavedViewQueries(owner.Desktop.Store, new TaskQueries(owner.Desktop.Store, owner.Desktop.Clock), owner.Desktop.Clock)
            .RunAsync(shared.Id, null, 100, null);
        using var phone = world.Server.NewBrowser();
        using var login = await WebFlow.SignInAsync(world.Server, phone, owner.Email);
        var views = (await phone.GetFromJsonAsync<WebSavedView[]>("/v1/web/views"))!;
        await Assert.That(views.Single(item => item.Id.ToString("D") == shared.Id).SpaceId.ToString("D")).IsEqualTo(space);
        var acrossSpaces = (await phone.GetFromJsonAsync<WebSavedViewPage>($"/v1/web/views/{personal.Id}"))!;
        await Assert.That(acrossSpaces.Tasks.Select(task => task.Id.ToString("D"))).Contains(outside.Id);
        var result = (await phone.GetFromJsonAsync<WebSavedViewPage>($"/v1/web/views/{shared.Id}"))!;
        var ids = result.Tasks.Select(task => task.Id.ToString("D")).ToArray();
        await Assert.That(string.Join(",", ids)).IsEqualTo(string.Join(",", desktop.Page.Rows.Select(row => row.Task.Id)));
        await Assert.That(string.Join(",", ids)).IsEqualTo($"{first.Id},{second.Id}");
        await Assert.That(ids).DoesNotContain(outside.Id);
        await Assert.That(ids).DoesNotContain(excluded.Id);
        await Assert.That((await phone.GetFromJsonAsync<WebTask>($"/v1/web/tasks/{ids[0]}"))!.Title).IsEqualTo(first.Title);
    }

    [Test]
    public async Task Phase4_SharedReferencesAndFilesRevokeWithMembershipAndSignOut()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("shared-reference-owner@example.com", "Ada");
        var reader = await world.AddPersonAsync("shared-reference-reader@example.com", "Bo");
        var outsider = await world.AddPersonAsync("shared-reference-outsider@example.com", "Cy");
        var (space, _, _) = await ShareAsync(world, owner, reader);
        var padId = Op();
        var pageId = Op();
        var now = owner.Desktop.Clock.Now;
        await owner.Desktop.Store.ExecuteAsync(async (session, ct) =>
        {
            await session.Pad.AddAsync(new PadItemRecord { Id = padId, SpaceId = space, RawMarkdown = "blueprint pad",
                Position = 0, DraftVersion = 0, CreatedAtUtc = now, UpdatedAtUtc = now, Version = 1 }, ct);
            await session.Pages.AddAsync(new PageRecord { Id = pageId, SpaceId = space, Title = "blueprint page", RawMarkdown = "Shared reference",
                Position = 0, DraftVersion = 0, CreatedAtUtc = now, UpdatedAtUtc = now, Version = 1 }, ct);
            return 0;
        });

        var files = AttachmentFileStoreFactory.Create(owner.Desktop.Storage.Options);
        using var transfer = new AttachmentTransfer(owner.Desktop.Store, files, owner.Desktop.Client, owner.Desktop.Clock);
        var attachments = new AttachmentCommands(owner.Desktop.Store, files, owner.Desktop.Ids, owner.Desktop.Clock,
            new DirectoryUploadStaging(owner.Desktop.Storage.Options.UploadsDirectory), availability: transfer);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGPQCFigEbCAAUIBABzOBGFvelvCAAAAAElFTkSuQmCC");
        var text = "blueprint file"u8.ToArray();

        async Task<string> Attach(AttachmentOwnerKind kind, string id, string name, byte[] bytes)
        {
            var staged = await attachments.BeginAsync(new BeginAttachmentUploadCommand(kind, id, name, bytes.Length));
            await attachments.ChunkAsync(staged.UploadId, 0, bytes);
            return (await attachments.CommitAsync(new CommitAttachmentCommand(Op(), staged.UploadId))).Attachment.Id;
        }

        var imageId = await Attach(AttachmentOwnerKind.Pad, padId, "image.png", png);
        var fileId = await Attach(AttachmentOwnerKind.Page, pageId, "blueprint.txt", text);
        await world.SettleAsync();
        await Assert.That((await transfer.RunOnceAsync(CancellationToken.None)).Uploaded).IsEqualTo(2);
        await world.SettleAsync();

        using var phone = world.Server.NewBrowser();
        using var login = await WebFlow.SignInAsync(world.Server, phone, reader.Email);
        var session = await WebFlow.SessionAsync(phone);
        var paths = new[] { $"/v1/web/pad/{padId}", $"/v1/web/pages/{pageId}", $"/v1/web/attachments/{imageId}", $"/v1/web/attachments/{fileId}" };
        var found = (await phone.GetFromJsonAsync<WebSearchResult>("/v1/web/search?q=blueprint"))!;
        await Assert.That(found.Items.Select(item => item.Id.ToString("D"))).IsEquivalentTo([padId, pageId]);
        await Assert.That((await phone.GetFromJsonAsync<WebNote>(paths[0]))!.Attachments!.Single().Id.ToString("D")).IsEqualTo(imageId);
        await Assert.That((await phone.GetFromJsonAsync<WebPage>(paths[1]))!.Attachments!.Single().Id.ToString("D")).IsEqualTo(fileId);
        using var image = await phone.GetAsync(paths[2]);
        using var download = await phone.GetAsync(paths[3]);
        await Assert.That(image.Headers.CacheControl?.NoStore).IsTrue();
        await Assert.That(download.Headers.CacheControl?.NoStore).IsTrue();
        await Assert.That(image.Content.Headers.ContentDisposition!.DispositionType).IsEqualTo("inline");
        await Assert.That(download.Content.Headers.ContentDisposition!.DispositionType).IsEqualTo("attachment");
        await Assert.That((await image.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(png)).IsTrue();
        await Assert.That((await download.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(text)).IsTrue();

        await owner.Desktop.Store.ExecuteAsync(async (store, ct) =>
        {
            var page = (await store.Pages.GetAsync(pageId, ct))!;
            await store.Pages.UpdateAsync(page with { DeletedAtUtc = now, UpdatedAtUtc = now, Version = page.Version + 1 }, page.Version, ct);
            return 0;
        });
        await world.SettleAsync();
        using var deletedOwnerFile = await phone.GetAsync(paths[3]);
        await Assert.That(deletedOwnerFile.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var events = await phone.GetAsync($"/v1/web/events?device={session.DeviceId:D}", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var eventReader = new StreamReader(await events.Content.ReadAsStreamAsync(timeout.Token));
        await Assert.That(await eventReader.ReadLineAsync(timeout.Token)).IsEqualTo("data: 0");
        await eventReader.ReadLineAsync(timeout.Token);

        await owner.Spaces().RemoveMemberAsync(space, reader.ProfileId.ToString("D"));
        await Assert.That(await eventReader.ReadLineAsync(timeout.Token)).IsEqualTo("data: 1");
        await VerifyNoReference();
        using var signout = await WebFlow.PostAsync(phone, session, "/v1/web/signout");
        signout.EnsureSuccessStatusCode();
        using var otherLogin = await WebFlow.SignInAsync(world.Server, phone, outsider.Email);
        await VerifyNoReference();

        async Task VerifyNoReference()
        {
            await Assert.That((await phone.GetFromJsonAsync<WebSearchResult>("/v1/web/search?q=blueprint"))!.Items).IsEmpty();
            foreach (var path in paths)
            {
                using var denied = await phone.GetAsync(path);
                await Assert.That(denied.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
            }
            await Assert.That((await phone.GetFromJsonAsync<WebNote[]>("/v1/web/pad"))!.Any(note => note.Id.ToString("D") == padId)).IsFalse();
            await Assert.That((await phone.GetFromJsonAsync<WebPage[]>("/v1/web/pages"))!.Any(page => page.Id.ToString("D") == pageId)).IsFalse();
        }
    }

    [Test]
    public async Task Delegation_OfflineAcceptAndNudgeConverge_ThenReviewAndClose()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var sara = await world.AddPersonAsync("delegation-sara@example.com", "Sara");
        var omar = await world.AddPersonAsync("delegation-omar@example.com", "Omar");
        var (_, _, taskId) = await ShareAsync(world, sara, omar);
        var saraDelegations = new DelegationCommands(sara.Desktop.Store, sara.Desktop.Ids, sara.Desktop.Clock);
        var omarDelegations = new DelegationCommands(omar.Desktop.Store, omar.Desktop.Ids, omar.Desktop.Clock);
        var task = (await sara.Desktop.Tasks.GetAsync(taskId))!;
        var delegated = await saraDelegations.DelegateAsync(new(Op(), taskId, task.Version, omar.ProfileId.ToString("D"), "Please send the quote", "Quote attached", null, true,
            new FollowUpSpec(FollowUpKind.Fixed, sara.Desktop.Clock.Now.AddHours(2), null, null)));
        await world.SettleAsync();

        // Omar's device learns of the delegation and derives its notice; Sara's follow-up lands in her My Day.
        await new CollaborationNoticeDeriver(omar.Desktop.Store, omar.Desktop.Clock).DeriveAsync();
        var inbox = new CollaborationInbox(omar.Desktop.Store, omar.Desktop.Clock);
        await Assert.That((await inbox.ListAsync()).Select(notice => notice.Kind)).Contains("delegated");
        await Assert.That((await omarDelegations.ListAsync(DelegationSide.To)).Select(item => item.Delegation.Id)).Contains(delegated.Delegation.Id);
        await Assert.That((await omar.Desktop.Tasks.ListAssigneesAsync(taskId)).Select(row => row.MemberId)).Contains(omar.ProfileId.ToString("D"));
        var due = await new WaitingCommands(sara.Desktop.Store, sara.Desktop.Ids, sara.Desktop.Clock).DueAsync(null);
        var allFollowUps = await sara.Desktop.Store.QueryAsync((session, token) => session.Waiting.ListActiveFollowUpsAsync(sara.ProfileId.ToString("D"), token));
        await Assert.That(string.Join(";", allFollowUps.Select(rule => $"{rule.Kind}:{rule.DueAtUtc:o}:{rule.DelegationId}"))).IsEqualTo($"Fixed:{sara.Desktop.Clock.Now.AddHours(2):o}:{delegated.Delegation.Id}");
        await Assert.That(due.Single().Delegation!.Id).IsEqualTo(delegated.Delegation.Id);
        await Assert.That(due.Single().DelegatedTo).IsEqualTo("Omar");

        // Offline: Omar accepts while Sara, not yet knowing, nudges him. Both moves converge; each diary keeps both.
        var omarView = (await omarDelegations.GetForTaskAsync(taskId)).Live.Single().Delegation;
        await omarDelegations.RespondAsync(new(Op(), omarView.Id, omarView.Version, DelegationResponse.Accept, null));
        var saraView = (await saraDelegations.GetForTaskAsync(taskId)).Live.Single().Delegation;
        await saraDelegations.NudgeAsync(new(Op(), saraView.Id, saraView.Version, null));
        await world.SettleAsync();
        foreach (var device in new[] { sara.Desktop, omar.Desktop })
        {
            var view = await new DelegationCommands(device.Store, device.Ids, device.Clock).GetForTaskAsync(taskId);
            await Assert.That(view.Live.Single().Delegation.State).IsEqualTo(DelegationState.Accepted);
            await Assert.That(view.Live.Single().Nudges.Single().Text).IsEqualTo("Hi Omar, any news on \"Write the plan\"?");
            var diary = await device.Store.QueryAsync((session, token) => session.Diary.ListByTaskAsync(taskId, false, token));
            await Assert.That(diary.Select(entry => entry.RawMarkdown)).Contains(entry => entry.StartsWith("Accepted the delegation"));
            await Assert.That(diary.Select(entry => entry.RawMarkdown)).Contains(entry => entry.StartsWith("Nudged Omar"));
        }
        await new CollaborationNoticeDeriver(omar.Desktop.Store, omar.Desktop.Clock).DeriveAsync();
        await new CollaborationNoticeDeriver(sara.Desktop.Store, sara.Desktop.Clock).DeriveAsync();
        await Assert.That((await inbox.ListAsync()).Select(notice => notice.Kind)).Contains("nudge");
        await Assert.That((await new CollaborationInbox(sara.Desktop.Store, sara.Desktop.Clock).ListAsync()).Select(notice => notice.Kind)).Contains("delegation-response");

        // Review: Omar reports done, Sara is asked to review, and closing completes the task everywhere.
        omarView = (await omarDelegations.GetForTaskAsync(taskId)).Live.Single().Delegation;
        await omarDelegations.DoneAsync(new(Op(), omarView.Id, omarView.Version, "Quote sent", null));
        await world.SettleAsync();
        await new CollaborationNoticeDeriver(sara.Desktop.Store, sara.Desktop.Clock).DeriveAsync();
        var saraInbox = new CollaborationInbox(sara.Desktop.Store, sara.Desktop.Clock);
        await Assert.That((await saraInbox.ListAsync()).Select(notice => notice.Kind)).Contains("review-requested");
        saraView = (await saraDelegations.GetForTaskAsync(taskId)).Live.Single().Delegation;
        var closed = await saraDelegations.CloseAsync(new(Op(), saraView.Id, saraView.Version));
        await Assert.That(closed.Task.Status).IsEqualTo(TaskItemStatus.Done);
        await world.SettleAsync();
        await Assert.That((await omar.Desktop.Tasks.GetAsync(taskId))!.Status).IsEqualTo(TaskItemStatus.Done);
        await Assert.That((await omarDelegations.GetForTaskAsync(taskId)).Live).IsEmpty();
        await Assert.That((await new WaitingCommands(sara.Desktop.Store, sara.Desktop.Ids, sara.Desktop.Clock).DueAsync(null)).Select(item => item.Delegation?.Id)).DoesNotContain(delegated.Delegation.Id);
    }

    [Test]
    public async Task Delegation_OfflineAcceptAndWithdraw_ConvergeWithBothMovesInHistory()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var sara = await world.AddPersonAsync("conflict-sara@example.com", "Sara");
        var omar = await world.AddPersonAsync("conflict-omar@example.com", "Omar");
        var (_, _, taskId) = await ShareAsync(world, sara, omar);
        var from = new DelegationCommands(sara.Desktop.Store, sara.Desktop.Ids, sara.Desktop.Clock);
        var to = new DelegationCommands(omar.Desktop.Store, omar.Desktop.Ids, omar.Desktop.Clock);
        var task = (await sara.Desktop.Tasks.GetAsync(taskId))!;
        var delegation = (await from.DelegateAsync(new(Op(), taskId, task.Version, omar.ProfileId.ToString("D"), null, null, null, false, null))).Delegation;
        await world.SettleAsync();

        var recipient = (await to.GetForTaskAsync(taskId)).Live.Single().Delegation;
        await to.RespondAsync(new(Op(), recipient.Id, recipient.Version, DelegationResponse.Accept, null));
        await from.WithdrawAsync(new(Op(), delegation.Id, delegation.Version));
        await world.SettleAsync();

        foreach (var device in new[] { sara.Desktop, omar.Desktop })
        {
            var view = await new DelegationCommands(device.Store, device.Ids, device.Clock).GetForTaskAsync(taskId);
            await Assert.That(view.History.Single().Delegation.State).IsEqualTo(DelegationState.Withdrawn);
            var diary = await device.Store.QueryAsync((session, token) => session.Diary.ListByTaskAsync(taskId, false, token));
            await Assert.That(diary.Select(entry => entry.RawMarkdown)).Contains(entry => entry.StartsWith("Accepted the delegation"));
            await Assert.That(diary.Select(entry => entry.RawMarkdown)).Contains(entry => entry.StartsWith("Took the task back"));
        }
    }

    [Test]
    public async Task Standup_TeamsCompletionReachesTheEveningSummary_AndAViewersStandupReachesEveryOverview()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var sara = await world.AddPersonAsync("standup-sara@example.com", "Sara");
        var omar = await world.AddPersonAsync("standup-omar@example.com", "Omar");
        var lina = await world.AddPersonAsync("standup-lina@example.com", "Lina");
        var (space, _, taskId) = await ShareAsync(world, sara, omar);
        var joined = await lina.Spaces().JoinWithLinkAsync(await InviteAsync(sara, space, SpaceMember.ViewerRole));
        await Assert.That(joined.Role).IsEqualTo(SpaceMember.ViewerRole);
        await world.SettleAsync();

        // Omar finishes the task; Lina's evening summary names it as team news, by him, under the space.
        omar.Desktop.Clock.Now = omar.Desktop.Clock.Now.AddMinutes(1);
        await omar.Desktop.Tasks.SetStatusAsync(new(Op(), taskId, (await omar.Desktop.Tasks.GetAsync(taskId))!.Version, TaskItemStatus.Done, null));
        await world.SettleAsync();
        lina.Desktop.Clock.Now = lina.Desktop.Clock.Now.AddMinutes(5);
        var linaZone = TimeZoneInfo.FindSystemTimeZoneById((await lina.Desktop.TextAsync("SELECT ZoneId FROM Profiles WHERE DeletedAtUtc IS NULL LIMIT 1;"))!);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(lina.Desktop.Clock.Now, linaZone).DateTime);
        var linaSummaries = new SummaryCommands(lina.Desktop.Store, lina.Desktop.Ids, lina.Desktop.Clock);
        var summary = await linaSummaries.GenerateAsync(new(Op(), SummaryKind.Daily, today));
        var team = summary.Facts.Spaces.Single();
        await Assert.That(team.Name).IsEqualTo("Team");
        await Assert.That((team.CompletedByOthers.Single().Task.Title, team.CompletedByOthers.Single().Actor)).IsEqualTo(("Write the plan", "Omar"));
        await Assert.That(summary.Facts.Spaces.SelectMany(item => item.CompletedByOthers).Any(item => item.Task.TaskId != taskId)).IsFalse();
        await Assert.That(await lina.Desktop.CountAsync("SELECT count(*) FROM SpaceUpdates;")).IsEqualTo(0L);

        // Lina reviews the suggested text, changes it and posts it as a viewer; nothing left her device before that.
        var draft = await linaSummaries.StandupDraftAsync(summary.Summary.Id, space);
        await Assert.That(draft.ForDate).IsEqualTo(today);
        await Assert.That(draft.Markdown).Contains("## Done").And.Contains("## Planned").And.Contains("## Blocked");
        var linaUpdates = new SpaceUpdateCommands(lina.Desktop.Store, lina.Desktop.Ids, lina.Desktop.Clock);
        var posted = await linaUpdates.PostAsync(new(Op(), space, draft.ForDate, draft.Markdown + "\n## Notes\n- Venue quotes are in."));
        await Assert.That(posted.Item.AuthorName).IsEqualTo("Lina");
        await world.SettleAsync();
        foreach (var member in new[] { sara, omar, lina })
        {
            var items = await new SpaceUpdateCommands(member.Desktop.Store, member.Desktop.Ids, member.Desktop.Clock).ListAsync(space);
            await Assert.That(items.Select(item => (item.AuthorName, item.Update.RawMarkdown, item.IsMine))).IsEquivalentTo(new[] { ("Lina", posted.Item.Update.RawMarkdown, member == lina) });
        }

        // Omar, an editor, cannot change Lina's standup; Sara, the owner, removes it for everyone.
        var omarView = (await new SpaceUpdateCommands(omar.Desktop.Store, omar.Desktop.Ids, omar.Desktop.Clock).ListAsync(space)).Single();
        await Assert.That(async () => await new SpaceUpdateCommands(omar.Desktop.Store, omar.Desktop.Ids, omar.Desktop.Clock)
            .EditAsync(new(Op(), omarView.Update.Id, omarView.Update.Version, "forged"))).Throws<AppException>();
        var saraView = (await new SpaceUpdateCommands(sara.Desktop.Store, sara.Desktop.Ids, sara.Desktop.Clock).ListAsync(space)).Single();
        await new SpaceUpdateCommands(sara.Desktop.Store, sara.Desktop.Ids, sara.Desktop.Clock).DeleteAsync(new(Op(), saraView.Update.Id, saraView.Update.Version));
        await world.SettleAsync();
        await Assert.That(await new SpaceUpdateCommands(lina.Desktop.Store, lina.Desktop.Ids, lina.Desktop.Clock).ListAsync(space)).IsEmpty();
        await Assert.That(await new SpaceUpdateCommands(omar.Desktop.Store, omar.Desktop.Ids, omar.Desktop.Clock).ListAsync(space)).IsEmpty();
    }

    private static async Task<string> CreateListAsync(SyncDevice device, string spaceId, string name) =>
        (await new ContainerCommands(device.Store, device.Ids, device.Clock).CreateAsync(new(Op(), name, ContainerKind.List, spaceId))).Container.Id;

    private static async Task<string> CaptureAsync(SyncDevice device, string containerId, string title) =>
        (await device.Tasks.CaptureAsync(new(Op(), containerId, title, null))).Task.Id;

    private static async Task EditAsync(SyncDevice device, string taskId, string? title = null, string? notes = null)
    {
        var current = (await device.Tasks.GetAsync(taskId))!;
        await device.Tasks.UpdateDetailsAsync(new(Op(), taskId, current.Version, title ?? current.Title, notes ?? current.Notes,
            null, null, null, null, null, null, TaskPriority.Normal, null, CapacityCategory.Personal));
    }

    private static async Task<string> InviteAsync(SharingPerson owner, string spaceId, short role = 2)
    {
        var response = await owner.Desktop.Client.CallAsync(HttpMethod.Post, $"v2/spaces/{spaceId}/invites",
            JsonSerializer.Serialize(new { role, maxUses = 10 }), CancellationToken.None);
        if (!response.Ok)
        {
            throw new InvalidOperationException($"Invite failed {response.Status}: {response.Body}");
        }

        using var json = JsonDocument.Parse(response.Body);
        return json.RootElement.GetProperty("link").GetString()!;
    }

    /// <summary>A creates "Team", adds a list with a task, invites B, and B joins with the pasted link.</summary>
    private static async Task<(string Space, string List, string Task)> ShareAsync(SharingWorld world, SharingPerson a, SharingPerson b)
    {
        var space = await a.Spaces().CreateAsync("Team");
        var list = await CreateListAsync(a.Desktop, space.SpaceId, "Launch");
        var task = await CaptureAsync(a.Desktop, list, "Write the plan");
        await world.SettleAsync();
        var joined = await b.Spaces().JoinWithLinkAsync(await InviteAsync(a, space.SpaceId));
        await Assert.That(joined.SpaceId).IsEqualTo(space.SpaceId);
        await Assert.That(joined.Role).IsEqualTo(2);
        await world.SettleAsync();
        return (space.SpaceId, list, task);
    }

    [Test]
    public async Task SharedView_AlertsStayPersonalAndFollowTheMembersOtherDevice()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("q10-view-owner@example.com", "Ada");
        var editor = await world.AddPersonAsync("q10-view-editor@example.com", "Bo", devices: 2);
        var (space, list, taskId) = await ShareAsync(world, owner, editor);
        editor.Devices[1].Engine.RequestDiscovery();
        await world.SettleAsync();
        var ownerViews = new SavedViewCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock);
        const string definition = "{\"v\":1,\"match\":\"all\",\"items\":[]}";
        var source = (await ownerViews.SaveAsync(new(Op(), null, 0, "Team work", "list", null, definition, null, true, false))).View;
        var shared = (await ownerViews.ShareAsync(Op(), source.Id, space)).View;
        await world.SettleAsync();
        var editorViews = new SavedViewCommands(editor.Desktop.Store, editor.Desktop.Ids, editor.Desktop.Clock);
        var received = await editorViews.GetAsync(shared.Id);
        await Assert.That(received.AlertsEnabled).IsFalse();
        var run = await new SavedViewQueries(editor.Desktop.Store, new TaskQueries(editor.Desktop.Store, editor.Desktop.Clock), editor.Desktop.Clock)
            .RunAsync(shared.Id, null, 100, null);
        await Assert.That(run.Page.Rows.Select(row => row.Task.Id)).Contains(taskId);
        await editorViews.SaveAsync(new(Op(), received.Id, received.Version, received.Name, received.Icon, received.Color,
            received.DefinitionJson, received.LayoutJson, received.Pinned, true));
        await world.SettleAsync();
        var otherViews = new SavedViewCommands(editor.Devices[1].Store, editor.Devices[1].Ids, editor.Devices[1].Clock);
        await Assert.That((await otherViews.GetAsync(shared.Id)).AlertsEnabled).IsTrue();
        await Assert.That((await ownerViews.GetAsync(shared.Id)).AlertsEnabled).IsFalse();
        var secondAlerts = new ViewAlertService(editor.Devices[1].Store, editor.Devices[1].Ids, editor.Devices[1].Clock);
        await Assert.That(await secondAlerts.EvaluateAsync()).IsEqualTo(0);
        await CaptureAsync(owner.Desktop, list, "New shared task");
        await world.SettleAsync();
        await Assert.That(await secondAlerts.EvaluateAsync()).IsEqualTo(1);
        await Assert.That(await new ViewAlertService(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock).EvaluateAsync()).IsEqualTo(0);
        await using var db = ServerDatabase.Open(world.Server.ConnectionString);
        await Assert.That(await db.SyncEntities.CountAsync(row => row.AccountId == Guid.Parse(space) && row.Kind == "view_alert_setting")).IsEqualTo(0);
        await Assert.That(await db.SyncEntities.CountAsync(row => row.AccountId == editor.AccountId && row.Kind == "view_alert_setting")).IsEqualTo(1);
        await editor.Spaces().LeaveAsync(space);
        editor.Devices[1].Engine.RequestDiscovery();
        await world.SettleAsync();
        foreach (var device in editor.Devices)
            await Assert.That(await device.CountAsync($"SELECT count(*) FROM ViewAlertSettings WHERE ViewId='{shared.Id}';")).IsEqualTo(0L);
    }

    [Test]
    public async Task MoveList_ClearsPersonalStateButKeepsItsBaseStatus()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("state-move-owner@example.com", "Ada");
        var editor = await world.AddPersonAsync("state-move-editor@example.com", "Bo");
        var personal = await owner.Desktop.Store.QueryAsync(async (session, token) =>
        {
            var profile = (await session.Profiles.GetPrimaryAsync(token))!;
            return (await session.Spaces.GetPersonalByOwnerAsync(profile.Id, token))!;
        });
        var list = await CreateListAsync(owner.Desktop, personal.Id, "Move me");
        var id = await CaptureAsync(owner.Desktop, list, "Review");
        var state = (await new SpaceStateCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock)
            .CreateAsync(new(Op(), personal.Id, "Personal review", TaskItemStatus.NeedsReview))).State;
        var task = (await owner.Desktop.Tasks.GetAsync(id))!;
        await owner.Desktop.Tasks.SetCustomStateAsync(new(Op(), id, task.Version, state.Id));
        var shared = await owner.Spaces().CreateAsync("Team");
        await editor.Spaces().JoinWithLinkAsync(await InviteAsync(owner, shared.SpaceId));
        await world.SettleAsync();
        await owner.Spaces().MoveAsync(list, shared.SpaceId);
        await world.SettleAsync();
        foreach (var person in new[] { owner, editor })
        {
            var moved = (await person.Desktop.Tasks.GetAsync(id))!;
            await Assert.That(moved.CustomStateId).IsNull();
            await Assert.That(moved.Status).IsEqualTo(TaskItemStatus.NeedsReview);
        }
    }

    [Test]
    public async Task SharedStatesAndTags_ReachAnotherMemberWhilePersonalTagsStayPrivate()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("q9-owner@example.com", "Ada");
        var editor = await world.AddPersonAsync("q9-editor@example.com", "Bo");
        var (space, list, taskId) = await ShareAsync(world, owner, editor);
        var state = (await new SpaceStateCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock)
            .CreateAsync(new(Op(), space, "In review", TaskItemStatus.NeedsReview))).State;
        var task = (await owner.Desktop.Tasks.GetAsync(taskId))!;
        await owner.Desktop.Tasks.SetCustomStateAsync(new(Op(), taskId, task.Version, state.Id));
        await world.SettleAsync();
        var board = await new BoardQueries(editor.Desktop.Store).GetAsync(list);
        await Assert.That(board.Columns.Select(column => column.Title)).Contains("In review");
        await Assert.That(board.Cards.Single(card => card.Task.Id == taskId).ColumnKey).IsEqualTo("state:" + state.Id);

        var editorTags = new TagCommands(editor.Desktop.Store, editor.Desktop.Ids, editor.Desktop.Clock);
        var shared = (await editorTags.CreateAsync(new(Op(), "team", null, null, space))).Tag;
        var personal = (await editorTags.CreateAsync(new(Op(), "private", null, null))).Tag;
        await editorTags.LinkAsync(new(Op(), TagTargetKind.Task, taskId, shared.Id, null));
        await editorTags.LinkAsync(new(Op(), TagTargetKind.Task, taskId, personal.Id, null));
        await world.SettleAsync();
        var ownerTags = new TagCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock);
        var links = await ownerTags.ListTargetTagsAsync(TagTargetKind.Task, taskId);
        await Assert.That(links).Contains(shared.Id);
        await Assert.That(links.Contains(personal.Id)).IsFalse();
        await new TagCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock).CreateAsync(new(Op(), "duplicate", null, null, space));
        await editorTags.CreateAsync(new(Op(), "duplicate", null, null, space));
        await world.SettleAsync();
        foreach (var person in new[] { owner, editor })
        {
            var tags = await new TagCommands(person.Desktop.Store, person.Desktop.Ids, person.Desktop.Clock).ListSpaceAsync(space);
            await Assert.That(tags.Count(row => row.Tag.NormalizedName == "duplicate")).IsEqualTo(1);
        }
        await using var db = ServerDatabase.Open(world.Server.ConnectionString);
        await Assert.That(db.SyncEntities.Any(row => row.AccountId == Guid.Parse(space) && row.Kind == "task_tag" && row.EntityKey == taskId + "|" + personal.Id)).IsFalse();
    }

    [Test]
    public async Task SharedPull_ReportsTheAuthenticatedChangeActor()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("actor-owner@example.com", "Ada");
        var b = await world.AddPersonAsync("actor-editor@example.com", "Bo");
        var (space, _, task) = await ShareAsync(world, a, b);
        await EditAsync(b.Desktop, task, notes: "A note by Bo");
        await world.SettleAsync();
        var response = await a.Desktop.Client.CallAsync(HttpMethod.Get, $"v2/sync/pull?stream={space}&after=0&limit=1000", null, CancellationToken.None);
        await Assert.That(response.Ok).IsTrue();
        using var page = JsonDocument.Parse(response.Body);
        var changes = page.RootElement.GetProperty("changes").EnumerateArray()
            .Where(row => row.GetProperty("op").GetString() == "upsert")
            .Select(Chaos.Sync.SyncJson.ParseChange).ToList();
        var edit = changes.Single(change => change.Kind == "task" && change.EntityKey == task
            && change.Groups.TryGetValue("notes", out var group) && Equals(group.Values.Values["Notes"], "A note by Bo"));
        await Assert.That(edit.ActorId).IsEqualTo(b.ProfileId.ToString("D"));
    }

    [Test]
    public async Task SharedComment_MentionsOnlyTheNamedMemberOnce()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("mention-a@example.com", "Ada");
        var b = await world.AddPersonAsync("mention-b@example.com", "Bo");
        var c = await world.AddPersonAsync("mention-c@example.com", "Cy");
        var (space, _, task) = await ShareAsync(world, a, b);
        await c.Spaces().JoinWithLinkAsync(await InviteAsync(a, space));
        await world.SettleAsync();
        var diary = new DiaryCommands(a.Desktop.Store, a.Desktop.Ids, a.Desktop.Clock);
        var mention = $"[@Bo](chaos:member/{b.ProfileId:D})";
        var entry = (await diary.AddAsync(new(Op(), task, $"Please review {mention}", null))).Entry;
        await world.SettleAsync();
        var bDeriver = new CollaborationNoticeDeriver(b.Desktop.Store, b.Desktop.Clock);
        await Assert.That(await bDeriver.DeriveAsync()).IsEqualTo(1);
        await Assert.That(await new CollaborationNoticeDeriver(a.Desktop.Store, a.Desktop.Clock).DeriveAsync()).IsEqualTo(0);
        await Assert.That(await new CollaborationNoticeDeriver(c.Desktop.Store, c.Desktop.Clock).DeriveAsync()).IsEqualTo(0);
        var due = await new CollaborationInbox(b.Desktop.Store, b.Desktop.Clock).DueAsync();
        await Assert.That(due.Count).IsEqualTo(1);
        await Assert.That(due[0].TaskId).IsEqualTo(task);
        await diary.EditAsync(new(Op(), entry.Id, entry.Version, $"Please review {mention} tomorrow"));
        await world.SettleAsync();
        await Assert.That(await bDeriver.DeriveAsync()).IsEqualTo(0);
        await Assert.That((await new CollaborationInbox(b.Desktop.Store, b.Desktop.Clock).ListAsync()).Count).IsEqualTo(1);
        var current = (await a.Desktop.Tasks.GetAsync(task))!;
        await a.Desktop.Tasks.ChangeAssigneeAsync(new(Op(), task, current.Version, b.ProfileId.ToString("D"), true));
        await world.SettleAsync();
        await Assert.That(await bDeriver.DeriveAsync()).IsEqualTo(1);
        await Assert.That((await new CollaborationInbox(b.Desktop.Store, b.Desktop.Clock).ListAsync()).Any(n => n.Kind == "assigned" && n.TaskId == task)).IsTrue();
    }

    [Test]
    public async Task OwnerDeletesAnotherMembersComment_LeavesPlaceholderOnBothDevices()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var owner = await world.AddPersonAsync("remove-owner@example.com", "Ada");
        var author = await world.AddPersonAsync("remove-author@example.com", "Bo");
        var (_, _, task) = await ShareAsync(world, owner, author);
        var authorDiary = new DiaryCommands(author.Desktop.Store, author.Desktop.Ids, author.Desktop.Clock);
        var entry = (await authorDiary.AddAsync(new(Op(), task, "Original comment", null))).Entry;
        await world.SettleAsync();
        var ownerDiary = new DiaryCommands(owner.Desktop.Store, owner.Desktop.Ids, owner.Desktop.Clock);
        var ownerEntry = (await ownerDiary.ListAsync(task, false)).Single(e => e.Id == entry.Id);
        await ownerDiary.DeleteAsync(new(Op(), entry.Id, ownerEntry.Version));
        await world.SettleAsync();
        foreach (var diary in new[] { ownerDiary, authorDiary })
        {
            var placeholder = (await diary.TimelineAsync(task)).Single(item => item.Diary?.Id == entry.Id).Diary!;
            await Assert.That(placeholder.DeletedAtUtc).IsNotNull();
            await Assert.That(placeholder.RemovedByOwner).IsTrue();
        }
    }

    [Test]
    public async Task ViewerDiaryAttachment_UploadsFromDesktopAndReachesOwner()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("diary-file-owner@example.com", "Ada");
        var b = await world.AddPersonAsync("diary-file-viewer@example.com", "Bo");
        var (space, _, task) = await ShareAsync(world, a, b);
        var role = await a.Desktop.Client.CallAsync(HttpMethod.Patch, $"v2/spaces/{space}/members/{b.ProfileId:D}",
            JsonSerializer.Serialize(new { role = 3 }), CancellationToken.None);
        await Assert.That(role.Ok).IsTrue();
        b.Desktop.Engine.RequestDiscovery();
        await world.SettleAsync();
        var diary = (await new DiaryCommands(b.Desktop.Store, b.Desktop.Ids, b.Desktop.Clock).AddAsync(new(Op(), task, "An update", null))).Entry;
        var aFiles = AttachmentFileStoreFactory.Create(a.Desktop.Storage.Options);
        var bFiles = AttachmentFileStoreFactory.Create(b.Desktop.Storage.Options);
        using var aTransfer = new AttachmentTransfer(a.Desktop.Store, aFiles, a.Desktop.Client, a.Desktop.Clock);
        using var bTransfer = new AttachmentTransfer(b.Desktop.Store, bFiles, b.Desktop.Client, b.Desktop.Clock);
        var commands = new AttachmentCommands(b.Desktop.Store, bFiles, b.Desktop.Ids, b.Desktop.Clock,
            new DirectoryUploadStaging(b.Desktop.Storage.Options.UploadsDirectory), availability: bTransfer);
        var bytes = System.Text.Encoding.UTF8.GetBytes("Viewer's attached note");
        var upload = await commands.BeginAsync(new BeginAttachmentUploadCommand(AttachmentOwnerKind.Diary, diary.Id, "note.txt", bytes.Length));
        await commands.ChunkAsync(upload.UploadId, 0, bytes);
        var attachment = (await commands.CommitAsync(new CommitAttachmentCommand(Op(), upload.UploadId))).Attachment;

        await world.SettleAsync();
        await Assert.That((await bTransfer.RunOnceAsync(CancellationToken.None)).Uploaded).IsEqualTo(1);
        await world.SettleAsync();
        await Assert.That((await aTransfer.RunOnceAsync(CancellationToken.None)).Downloaded).IsEqualTo(1);
        await using var body = await aFiles.OpenReadAsync(attachment.Sha256, 0, CancellationToken.None);
        using var copy = new MemoryStream();
        await body!.CopyToAsync(copy);
        await Assert.That(copy.ToArray().AsSpan().SequenceEqual(bytes)).IsTrue();
    }

    [Test]
    public async Task SharedAttachment_UploadedByOneDesktop_DownloadsOnAnotherAccount()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("attachment-a@example.com", "Ada");
        var b = await world.AddPersonAsync("attachment-b@example.com", "Bo");
        var (_, _, task) = await ShareAsync(world, a, b);
        var aFiles = AttachmentFileStoreFactory.Create(a.Desktop.Storage.Options);
        var bFiles = AttachmentFileStoreFactory.Create(b.Desktop.Storage.Options);
        using var aTransfer = new AttachmentTransfer(a.Desktop.Store, aFiles, a.Desktop.Client, a.Desktop.Clock);
        using var bTransfer = new AttachmentTransfer(b.Desktop.Store, bFiles, b.Desktop.Client, b.Desktop.Clock);
        var commands = new AttachmentCommands(a.Desktop.Store, aFiles, a.Desktop.Ids, a.Desktop.Clock,
            new DirectoryUploadStaging(a.Desktop.Storage.Options.UploadsDirectory), availability: aTransfer);
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAEklEQVR4nGPQCFigEbCAAUIBABzOBGFvelvCAAAAAElFTkSuQmCC");
        var upload = await commands.BeginAsync(new BeginAttachmentUploadCommand(AttachmentOwnerKind.Task, task, "image.png", bytes.Length));
        await commands.ChunkAsync(upload.UploadId, 0, bytes);
        var attachment = (await commands.CommitAsync(new CommitAttachmentCommand(Op(), upload.UploadId))).Attachment;
        await Assert.That(attachment.MediaType).IsEqualTo("image/png");

        await world.SettleAsync();
        var sent = await aTransfer.RunOnceAsync(CancellationToken.None);
        await Assert.That(sent.Uploaded).IsEqualTo(1);
        await world.SettleAsync();
        var received = await bTransfer.RunOnceAsync(CancellationToken.None);
        await Assert.That(received.Downloaded).IsEqualTo(1);
        await using var body = await bFiles.OpenReadAsync(attachment.Sha256, 0, CancellationToken.None);
        using var copy = new MemoryStream();
        await body!.CopyToAsync(copy);
        await Assert.That(copy.ToArray().AsSpan().SequenceEqual(bytes)).IsTrue();
    }

    [Test]
    public async Task A_creates_a_space_invites_B_and_B_gets_the_space_and_its_lists()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("a@example.com", "Ada");
        var b = await world.AddPersonAsync("b@example.com", "Bo");
        var (space, list, task) = await ShareAsync(world, a, b);

        await Assert.That(await b.Desktop.TextAsync($"SELECT Name FROM Spaces WHERE Id = '{space}' AND Kind = 2;")).IsEqualTo("Team");
        await Assert.That(await b.Desktop.TextAsync($"SELECT Name FROM Containers WHERE Id = '{list}' AND SpaceId = '{space}';")).IsEqualTo("Launch");
        await Assert.That(await b.Desktop.TextAsync($"SELECT Title FROM Tasks WHERE Id = '{task}';")).IsEqualTo("Write the plan");
        await Assert.That(await b.Desktop.CountAsync($"SELECT count(*) FROM SyncStreams WHERE StreamId = '{space}' AND State = 'active';")).IsEqualTo(1L);

        // The sidebar and the people directory see both members, with names, on both desktops.
        var bSpaces = await new SpaceQueries(b.Desktop.Store).ListAsync();
        var shared = bSpaces.Single(s => s.SpaceId == space);
        await Assert.That(shared.Role).IsEqualTo(2);
        await Assert.That(shared.MemberCount).IsEqualTo(2);
        var aMembers = await new SpaceQueries(a.Desktop.Store).MembersAsync(space);
        await Assert.That(aMembers.Select(m => m.DisplayName).Order().ToArray()).IsEquivalentTo(new[] { "Ada", "Bo" });
        await Assert.That(aMembers.Single(m => m.IsMe).DisplayName).IsEqualTo("Ada");
        // B's Personal data never reached A.
        await Assert.That(await a.Desktop.CountAsync($"SELECT count(*) FROM Containers WHERE SpaceId <> '{space}' AND SpaceId <> (SELECT Id FROM Spaces WHERE Kind = 1 AND OwnerProfileId = '{a.ProfileId}');")).IsEqualTo(0L);
    }

    [Test]
    public async Task An_edit_by_B_appears_on_A_within_three_seconds()
    {
        var realtime = new SyncEngineOptions { Jitter = () => 0, PollInterval = TimeSpan.FromHours(1), Debounce = TimeSpan.FromMilliseconds(100) };
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("a@example.com", "Ada", options: realtime);
        var b = await world.AddPersonAsync("b@example.com", "Bo", options: realtime);
        var (_, _, task) = await ShareAsync(world, a, b);
        a.Desktop.Engine.Start();
        b.Desktop.Engine.Start();
        var engines = new[] { a.Desktop.Engine, b.Desktop.Engine };
        await Assert.That(await SyncRealtimeTests.WaitForRuntimeAsync(engines,
            () => a.Desktop.Engine.Runtime.Streaming && b.Desktop.Engine.Runtime.Streaming, TimeSpan.FromSeconds(10))).IsTrue();
        await Assert.That(await SyncRealtimeTests.WaitForRuntimeAsync(engines,
            () => a.Desktop.Engine.Runtime.LastSuccessAt is not null && b.Desktop.Engine.Runtime.LastSuccessAt is not null, TimeSpan.FromSeconds(10))).IsTrue();
        var watch = Stopwatch.StartNew();
        await EditAsync(b.Desktop, task, title: "Plan written by Bo");
        var arrived = await SyncRealtimeTests.WaitForCycleAsync(a.Desktop.Engine,
            async () => await a.Desktop.TextAsync($"SELECT Title FROM Tasks WHERE Id = '{task}';") == "Plan written by Bo", TimeSpan.FromSeconds(3));

        await Assert.That(arrived).IsTrue();
        await Assert.That(watch.Elapsed < TimeSpan.FromSeconds(3)).IsTrue();
    }

    [Test]
    public async Task SharedCalendar_ShowsSharedDatesWithoutOtherMembersPersonalPlans()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("q10-calendar-a@example.com", "Ada");
        var b = await world.AddPersonAsync("q10-calendar-b@example.com", "Bo");
        var (space, _, taskId) = await ShareAsync(world, a, b);
        var date = new DateOnly(2026, 11, 20);
        var task = (await b.Desktop.Tasks.GetAsync(taskId))!;
        await b.Desktop.Tasks.UpdateDetailsAsync(new(Op(), task.Id, task.Version, task.Title, task.Notes,
            date, null, null, date, null, null, TaskPriority.Normal, null, CapacityCategory.Personal));
        var privateTask = (await b.Desktop.Tasks.CaptureAsync(new(Op(), string.Empty, "Bo private", null))).Task;
        await b.Desktop.Tasks.UpdateDetailsAsync(new(Op(), privateTask.Id, privateTask.Version, privateTask.Title, null,
            date, null, null, null, null, null, TaskPriority.Normal, null, CapacityCategory.Personal));
        await b.Desktop.Store.ExecuteAsync(async (session, token) =>
        {
            using var command = session.Connection().CreateCommand();
            command.CommandText = """
                INSERT INTO CalendarSources (Id,Provider,ExternalId,Name,Color,CreatedAtUtc,UpdatedAtUtc)
                    VALUES ('private-calendar',1,'private','Bo calendar','#000000','2026-11-20T09:00:00Z','2026-11-20T09:00:00Z');
                INSERT INTO CalendarEvents (SourceId,ExternalId,StartUtc,EndUtc,AllDay,Title,Busy,FetchedUtc)
                    VALUES ('private-calendar','meeting','2026-11-20T12:00:00Z','2026-11-20T13:00:00Z',0,'Bo private meeting',1,'2026-11-20T09:00:00Z');
                """;
            await command.ExecuteNonQueryAsync(token);
            return true;
        });
        var day = new MyDayCommands(b.Desktop.Store, b.Desktop.Clock);
        await day.OpenAsync(date);
        await day.AddAsync(new DayItemCommand(Op(), date, taskId));
        await world.SettleAsync();
        var filters = new CalendarFilters { SpaceId = space };
        var aCalendar = await new CalendarQueries(a.Desktop.Store, new TaskQueries(a.Desktop.Store, a.Desktop.Clock), a.Desktop.Clock)
            .RangeAsync(date, date, filters);
        var bCalendar = await new CalendarQueries(b.Desktop.Store, new TaskQueries(b.Desktop.Store, b.Desktop.Clock), b.Desktop.Clock)
            .RangeAsync(date, date, filters);
        await Assert.That(aCalendar.Entries.Select(entry => entry.TaskId)).IsEquivalentTo([taskId, taskId]);
        await Assert.That(bCalendar.Entries.Select(entry => entry.TaskId)).IsEquivalentTo([taskId, taskId]);
        await Assert.That(bCalendar.Meetings.Select(meeting => meeting.Title)).Contains("Bo private meeting");
        await Assert.That(aCalendar.Meetings.Any(meeting => meeting.Title == "Bo private meeting")).IsFalse();
        await Assert.That(await a.Desktop.CountAsync($"SELECT count(*) FROM DayPlanItems WHERE TaskId='{taskId}';")).IsEqualTo(0L);
        await Assert.That(await a.Desktop.Tasks.GetAsync(privateTask.Id)).IsNull();
    }

    [Test]
    public async Task BoardMove_ReachesOtherDeviceAndPublishesActivityWithoutFocus()
    {
        var realtime = new SyncEngineOptions { Jitter = () => 0, PollInterval = TimeSpan.FromHours(1), Debounce = TimeSpan.FromMilliseconds(100) };
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("q10-board-a@example.com", "Ada", options: realtime);
        var b = await world.AddPersonAsync("q10-board-b@example.com", "Bo", options: realtime);
        var (_, list, taskId) = await ShareAsync(world, a, b);
        var board = new BoardQueries(a.Desktop.Store);
        await Assert.That((await board.GetAsync(list)).Cards.Single(card => card.Task.Id == taskId).ColumnKey).IsEqualTo("NotStarted");
        a.Desktop.Engine.Start();
        b.Desktop.Engine.Start();
        var engines = new[] { a.Desktop.Engine, b.Desktop.Engine };
        await Assert.That(await SyncRealtimeTests.WaitForRuntimeAsync(engines,
            () => a.Desktop.Engine.Runtime.Streaming && b.Desktop.Engine.Runtime.Streaming, TimeSpan.FromSeconds(10))).IsTrue();
        var previous = await a.Desktop.CountAsync($"SELECT COUNT(*) FROM ActivityLogEntities WHERE Kind='task' AND EntityKey='{taskId}';");
        var task = (await b.Desktop.Tasks.GetAsync(taskId))!;
        await new BoardCommands(b.Desktop.Store, b.Desktop.Ids, b.Desktop.Clock)
            .MoveAsync(new(Op(), taskId, task.Version, BoardGrouping.Status, "NotStarted", "InProgress", null, null));
        var arrived = await SyncRealtimeTests.WaitForCycleAsync(a.Desktop.Engine,
            async () => await a.Desktop.CountAsync($"SELECT COUNT(*) FROM ActivityLogEntities WHERE Kind='task' AND EntityKey='{taskId}';") > previous,
            TimeSpan.FromSeconds(5));
        await Assert.That(arrived).IsTrue();
        await Assert.That((await board.GetAsync(list)).Cards.Single(card => card.Task.Id == taskId).ColumnKey).IsEqualTo("InProgress");
    }

    [Test]
    public async Task Offline_edits_on_both_sides_merge_by_field_group_with_history()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("a@example.com", "Ada");
        var b = await world.AddPersonAsync("b@example.com", "Bo");
        var (_, _, task) = await ShareAsync(world, a, b);
        a.Desktop.Network.Offline = true;
        b.Desktop.Network.Offline = true;
        await EditAsync(a.Desktop, task, title: "Title from Ada");
        b.Desktop.Clock.Now = b.Desktop.Clock.Now.AddMinutes(1);
        await EditAsync(b.Desktop, task, notes: "Notes from Bo");
        a.Desktop.Network.Offline = false;
        b.Desktop.Network.Offline = false;
        await world.SettleAsync();

        foreach (var device in new[] { a.Desktop, b.Desktop })
        {
            await Assert.That(await device.TextAsync($"SELECT Title FROM Tasks WHERE Id = '{task}';")).IsEqualTo("Title from Ada");
            await Assert.That(await device.TextAsync($"SELECT Notes FROM Tasks WHERE Id = '{task}';")).IsEqualTo("Notes from Bo");
        }

        // Each person's change is in the shared history under their own name.
        var actors = await a.Desktop.RowsAsync($"SELECT DISTINCT Actor FROM TaskHistory WHERE TaskId = '{task}' AND EventKind <> 'sync.merged' ORDER BY Actor;");
        await Assert.That(actors).Contains($"person:{a.ProfileId}");
        await Assert.That(actors).Contains($"person:{b.ProfileId}");
        await Assert.That((await b.Desktop.RowsAsync($"SELECT Id FROM TaskHistory WHERE TaskId = '{task}' AND EventKind <> 'sync.merged' ORDER BY Id;")))
            .IsEquivalentTo(await a.Desktop.RowsAsync($"SELECT Id FROM TaskHistory WHERE TaskId = '{task}' AND EventKind <> 'sync.merged' ORDER BY Id;"));
    }

    [Test]
    public async Task B_is_removed_and_evicts_counting_unsent_changes_and_B_My_Day_items_are_tombstoned_on_all_of_B_devices()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("a@example.com", "Ada");
        var b = await world.AddPersonAsync("b@example.com", "Bo", devices: 2);
        var (space, list, task) = await ShareAsync(world, a, b);
        // B's other desktop learns of the join from the service's membership event; these desktops are driven by hand,
        // without their event streams, so the test delivers it.
        b.Devices[1].Engine.RequestDiscovery();
        await world.SettleAsync();
        await Assert.That(await b.Devices[1].CountAsync($"SELECT count(*) FROM Tasks WHERE Id = '{task}';")).IsEqualTo(1L);

        // B puts the shared task in My Day; it syncs to B's other desktop and never to A.
        var myDay = new MyDayCommands(b.Desktop.Store, b.Desktop.Clock);
        var today = (await myDay.ClockAsync()).Today;
        await myDay.AddAsync(new DayItemCommand(Op(), today, task));
        await world.SettleAsync();
        var dayItem = $"SELECT count(*) FROM DayPlanItems WHERE TaskId = '{task}' AND RemovedAtUtc IS NULL;";
        await Assert.That(await b.Devices[1].CountAsync(dayItem)).IsEqualTo(1L);
        await Assert.That(await a.Desktop.CountAsync(dayItem)).IsEqualTo(0L);

        // B edits while offline, then A removes B.
        b.Desktop.Network.Offline = true;
        await EditAsync(b.Desktop, task, title: "Never uploaded");
        var removed = await a.Desktop.Client.CallAsync(HttpMethod.Delete, $"v2/spaces/{space}/members/{b.ProfileId:D}", null, CancellationToken.None);
        await Assert.That(removed.Ok).IsTrue();
        b.Desktop.Network.Offline = false;
        b.Devices[1].Engine.RequestDiscovery(); // the membership event, as above
        await world.SettleAsync();

        foreach (var device in b.Devices)
        {
            await Assert.That(await device.CountAsync($"SELECT count(*) FROM Spaces WHERE Id = '{space}';")).IsEqualTo(0L);
            await Assert.That(await device.CountAsync($"SELECT count(*) FROM Containers WHERE Id = '{list}';")).IsEqualTo(0L);
            await Assert.That(await device.CountAsync($"SELECT count(*) FROM Tasks WHERE Id = '{task}';")).IsEqualTo(0L);
            await Assert.That(await device.CountAsync($"SELECT count(*) FROM SyncStreams WHERE StreamId = '{space}';")).IsEqualTo(0L);
            // The server tombstoned the overlay in B's account stream, so every desktop of B converges.
            await Assert.That(await device.CountAsync(dayItem)).IsEqualTo(0L);
        }

        var attention = await b.Desktop.TextAsync("SELECT Message FROM SyncAttention WHERE Category = 'sync.evicted';");
        await Assert.That(attention).StartsWith("You no longer have access to Team.");
        await Assert.That(attention).Contains("discarded");
        await Assert.That(await b.Devices[1].CountAsync("SELECT count(*) FROM SyncAttention WHERE Category = 'sync.evicted';")).IsEqualTo(0L);

        // A is unaffected and still sees B's departure under B's name.
        await Assert.That(await a.Desktop.TextAsync($"SELECT Title FROM Tasks WHERE Id = '{task}';")).IsEqualTo("Write the plan");
        var people = await new Chaos.Application.People.PeopleQueries(a.Desktop.Store).ListAsync(space);
        var bo = people.Single(p => p.ActorId == $"person:{b.ProfileId:D}");
        await Assert.That(bo.DisplayName).IsEqualTo("Bo");
        await Assert.That(bo.Former).IsTrue();
    }

    [Test]
    public async Task A_moves_a_Personal_list_in_and_B_sees_it_while_A_My_Day_stays()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("a@example.com", "Ada");
        var b = await world.AddPersonAsync("b@example.com", "Bo");
        var (space, _, _) = await ShareAsync(world, a, b);
        var personalSpace = await a.Desktop.TextAsync("SELECT Id FROM Spaces WHERE Kind = 1;");
        var list = await CreateListAsync(a.Desktop, personalSpace!, "Garden");
        var task = await CaptureAsync(a.Desktop, list, "Plant bulbs");
        var myDay = new MyDayCommands(a.Desktop.Store, a.Desktop.Clock);
        await myDay.AddAsync(new DayItemCommand(Op(), (await myDay.ClockAsync()).Today, task));
        await world.SettleAsync();
        await Assert.That(await b.Desktop.CountAsync($"SELECT count(*) FROM Tasks WHERE Id = '{task}';")).IsEqualTo(0L);

        var moved = await a.Spaces().MoveAsync(list, space);
        await Assert.That(moved.EntityCount).IsGreaterThan(1);
        await world.SettleAsync();

        foreach (var device in new[] { a.Desktop, b.Desktop })
        {
            await Assert.That(await device.TextAsync($"SELECT SpaceId FROM Containers WHERE Id = '{list}';")).IsEqualTo(space);
            await Assert.That(await device.TextAsync($"SELECT SpaceId FROM Tasks WHERE Id = '{task}';")).IsEqualTo(space);
        }

        // A's My Day item is a personal overlay: it stays in A's account stream and still names the moved task.
        await Assert.That(await a.Desktop.CountAsync($"SELECT count(*) FROM DayPlanItems WHERE TaskId = '{task}' AND RemovedAtUtc IS NULL;")).IsEqualTo(1L);
        await Assert.That(await b.Desktop.CountAsync($"SELECT count(*) FROM DayPlanItems WHERE TaskId = '{task}';")).IsEqualTo(0L);

        // An edit by B on the moved task reaches A.
        await EditAsync(b.Desktop, task, title: "Plant tulip bulbs");
        await world.SettleAsync();
        await Assert.That(await a.Desktop.TextAsync($"SELECT Title FROM Tasks WHERE Id = '{task}';")).IsEqualTo("Plant tulip bulbs");
    }

    [Test]
    public async Task Leaving_a_space_evicts_it_from_the_leaver_only()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("a@example.com", "Ada");
        var b = await world.AddPersonAsync("b@example.com", "Bo");
        var (space, _, task) = await ShareAsync(world, a, b);

        await b.Spaces().LeaveAsync(space);
        await world.SettleAsync();

        await Assert.That(await b.Desktop.CountAsync($"SELECT count(*) FROM Tasks WHERE Id = '{task}';")).IsEqualTo(0L);
        await Assert.That(await b.Desktop.CountAsync($"SELECT count(*) FROM Spaces WHERE Id = '{space}';")).IsEqualTo(0L);
        await Assert.That(await a.Desktop.CountAsync($"SELECT count(*) FROM Tasks WHERE Id = '{task}';")).IsEqualTo(1L);
        // No unsent changes, so no attention item.
        await Assert.That(await b.Desktop.CountAsync("SELECT count(*) FROM SyncAttention WHERE Category = 'sync.evicted';")).IsEqualTo(0L);
    }

    [Test]
    public async Task Creating_a_space_offline_says_to_connect_and_changes_nothing()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("a@example.com", "Ada");
        a.Desktop.Network.Offline = true;
        var error = await Assert.That(async () => await a.Spaces().CreateAsync("Team")).Throws<AppException>();
        await Assert.That(error!.Message).IsEqualTo("Connect to create a shared space.");
        await Assert.That(await a.Desktop.CountAsync("SELECT count(*) FROM Spaces WHERE Kind = 2;")).IsEqualTo(0L);
        await Assert.That(await a.Desktop.CountAsync("SELECT count(*) FROM SyncStreams WHERE Kind = 'space';")).IsEqualTo(0L);
    }

    [Test]
    public async Task A_protocol_1_desktop_on_the_same_account_stays_personal_only_and_is_told_to_update()
    {
        await using var world = await SharingWorld.StartAsync(postgres);
        var a = await world.AddPersonAsync("a@example.com", "Ada", devices: 2);
        var b = await world.AddPersonAsync("b@example.com", "Bo");
        var (space, _, _) = await ShareAsync(world, a, b);
        var personalSpace = await a.Desktop.TextAsync("SELECT Id FROM Spaces WHERE Kind = 1;");
        var list = await CreateListAsync(a.Desktop, personalSpace!, "Garden");
        var task = await CaptureAsync(a.Desktop, list, "Plant bulbs");
        await world.SettleAsync();
        var old = a.Devices[1];
        await Assert.That(await old.CountAsync($"SELECT count(*) FROM Tasks WHERE Id = '{task}';")).IsEqualTo(1L);
        var cursor = await old.CountAsync("SELECT Cursor FROM SyncStreams WHERE Kind = 'account';");

        // From here A's second desktop behaves like the released build: protocol 1, account stream only.
        await a.Spaces().MoveAsync(list, space);
        var pulled = await old.Client.CallAsync(HttpMethod.Get, $"v1/sync/pull?after={cursor}&limit=1000", null, CancellationToken.None);
        await Assert.That(pulled.Ok).IsTrue();
        using var page = JsonDocument.Parse(pulled.Body);
        var changes = page.RootElement.GetProperty("changes").EnumerateArray().Select(c => c.GetRawText()).ToList();
        await Assert.That(changes.Count).IsGreaterThan(0);
        // Every change parses with the released build's parser: moved work arrives as purges, never as "moved".
        var parsed = changes.Select(Chaos.Sync.SyncJson.ParseChange).ToList();
        await Assert.That(parsed.Any(c => c.Kind == "task" && c.EntityKey == task && c.Op == Chaos.Sync.SyncOp.Purge)).IsTrue();
        await Assert.That(parsed.Any(c => c.Kind == "container" && c.EntityKey == list && c.Op == Chaos.Sync.SyncOp.Purge)).IsTrue();

        // A child purge after its parent's purge finds nothing left and is skipped; nothing is unreadable.
        await new SyncApplier(old.Store, old.Clock, old.Ids).ApplyAsync(changes);
        await Assert.That(await old.CountAsync($"SELECT count(*) FROM Tasks WHERE Id = '{task}';")).IsEqualTo(0L);
        await Assert.That(await old.CountAsync($"SELECT count(*) FROM Containers WHERE Id = '{list}';")).IsEqualTo(0L);
        await Assert.That(await old.CountAsync("SELECT count(*) FROM SyncAttention WHERE Category = 'sync.unexpected';")).IsEqualTo(0L);

        // An edit to the moved work, made before that pull landed, is refused as too old: the released build shows "Update Chaos".
        var hlc = Chaos.Sync.Hlc.Create(old.Clock.Now.AddMinutes(5).ToUnixTimeMilliseconds(), 0, Guid.NewGuid()).Encode();
        var edit = JsonSerializer.Serialize(new
        {
            changes = new[]
            {
                new { changeId = Guid.NewGuid().ToString("D"), kind = "task", key = task, op = "upsert",
                    groups = new Dictionary<string, object> { ["title"] = new { hlc, values = new { Title = "Old desktop edit" } } } },
            },
        });
        var pushed = await old.Client.CallAsync(HttpMethod.Post, "v1/sync/push", edit, CancellationToken.None);
        await Assert.That(pushed.Ok).IsTrue();
        using var answer = JsonDocument.Parse(pushed.Body);
        await Assert.That(answer.RootElement.GetProperty("rejected")[0].GetProperty("reason").GetString()).IsEqualTo(Chaos.Sync.SyncRejection.SchemaTooOld);

        // The shared copy is untouched, and B still sees it.
        await world.SettleAsync();
        await Assert.That(await b.Desktop.TextAsync($"SELECT Title FROM Tasks WHERE Id = '{task}';")).IsEqualTo("Plant bulbs");
    }
}
