using System.Globalization;
using Chaos.Domain.Tasks;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Web;





/// <summary>
/// The PWA's task writes. Each becomes ordinary sync changes, pushed through <see cref="SyncService"/> with protocol 2, so a
/// task in a shared space is routed to its space stream and checked against the member's role like any device's change
/// (PLAN3 8.4). My Day membership is a personal overlay in the account stream whatever the task's space.
/// </summary>
internal sealed partial class WebTaskWrites(IWebWriteStore db, WebReadModel read, ISyncPush sync, IHlcSource changes, TimeProvider time, WebRecurrence recurrence)
{
    public Task<WriteOutcome> CaptureAsync(WebCaller caller, WebCaptureRequest request, CancellationToken ct)
    {
        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.EnumerateRunes().Count() > 500 || request.RequestId == Guid.Empty)
        {
            return Task.FromResult(WriteOutcome.Problem("Enter a task title of up to 500 characters.", 400));
        }

        var id = request.RequestId ?? Guid.NewGuid();
        // The task ID doubles as the browser's idempotency key for an add with a lost response.
        var changeId = NameBasedId.Create($"web-task:{id:D}").ToString("D");
        return PushAsync(caller, id, async (scope, token) =>
        {
            var key = id.ToString("D");
            var streams = scope.StreamIds;
            var existing = await db.EntityRowsAsync(streams, "task", key, 2, token);
            if (existing.Count > 0)
            {
                var entity = existing.Count == 1 ? new WebEntity(existing[0]) : null;
                return entity is not null && existing[0].PurgedAt is null && !entity.IsDeleted && scope.IsReadable(existing[0].AccountId, entity)
                    && await db.ChangeLoggedAsync(streams, Guid.Parse(changeId), token)
                    ? new PreparedPush([])
                    : Refuse("task-id-in-use");
            }

            if ((request.ListId ?? scope.Account.InboxId) is not { } listId)
            {
                return Refuse("setup-required");
            }

            if (await read.ListAsync(scope, listId, token) is not { IsArchived: false } list)
            {
                return Refuse(request.ListId is null ? "setup-required" : "not-found");
            }

            if (!scope.CanChange(list.SpaceId))
            {
                return Refuse(SyncRejection.Forbidden);
            }

            var tasks = await read.TasksInListAsync(scope, listId, token);
            var lastPosition = tasks.Select(task => task.Position).DefaultIfEmpty(-1024).Max();
            var position = lastPosition <= long.MaxValue - 1024 ? Math.Max(0, lastPosition + 1024) : lastPosition;
            var now = time.GetUtcNow();
            var hlc = await changes.NextHlcAsync(scope.StreamOf(list.SpaceId), "task", key, token);
            return Change(changeId, id, new Dictionary<string, SyncGroupState>
            {
                ["create"] = Group(hlc, ("SpaceId", list.SpaceId.ToString("D")), ("CreatedAtUtc", Instant(now)), ("RecurrenceOccurrenceKey", null)),
                ["title"] = Group(hlc, ("Title", title)),
                ["notes"] = Group(hlc, ("Notes", string.Empty)),
                ["place"] = Group(hlc, ("ContainerId", listId.ToString("D")), ("SectionId", null)),
                ["status"] = Status(hlc, WebReadModel.NotStarted, now),
                ["position"] = Group(hlc, ("Position", position)),
                ["priority"] = Group(hlc, ("Priority", 2L)),
                ["estimate"] = Group(hlc, ("EstimateMinutes", null)),
                ["category"] = Group(hlc, ("CapacityCategory", 0L)),
                ["planned"] = Planned(hlc, request.PlannedDate),
                ["due"] = Group(hlc, ("DueDate", null), ("DueTime", null), ("DueZoneId", null)),
                ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
            });
        }, ct);
    }

    public Task<WriteOutcome> EditAsync(WebCaller caller, Guid id, WebEditTaskRequest request, CancellationToken ct)
    {
        var title = request.Title?.Trim();
        if (title is not null && (title.Length == 0 || title.EnumerateRunes().Count() > 500))
        {
            return Task.FromResult(WriteOutcome.Problem("Enter a task title of up to 500 characters.", 400));
        }
        if (request.Status is < WebReadModel.NotStarted or > WebReadModel.Cancelled
            || request.PlanOffset is < 0 or > 1 || (request.SetPlannedDate && request.PlanOffset is not null))
        {
            return Task.FromResult(WriteOutcome.Problem("Choose a valid status and planned date.", 400));
        }

        return PushAsync(caller, id, async (scope, token) =>
        {
            if (await read.TaskStateAsync(scope, id, token) is not { } state) return Refuse("not-found");
            var (task, entity, streamId) = state;
            if (!task.CanChange) return Refuse(SyncRejection.Forbidden);

            var now = time.GetUtcNow();
            var hlc = await changes.NextHlcAsync(streamId, "task", id.ToString("D"), token);
            if (hlc.WallMillis > Hlc.MaxWallMillis) return Refuse("clock-limit");

            var planned = request.PlannedDate;
            if (request.PlanOffset is { } offset)
            {
                var (today, _) = await read.LocalDayAsync(scope.Account, now, token);
                planned = today.AddDays(offset);
            }

            var groups = new Dictionary<string, SyncGroupState>();
            if (title is not null && title != task.Title) groups["title"] = Group(hlc, ("Title", title));
            if (request.Notes is { } notes && notes != (task.Notes ?? "")) groups["notes"] = Group(hlc, ("Notes", notes));
            if ((request.SetPlannedDate || request.PlanOffset is not null) && planned != task.PlannedDate)
                groups["planned"] = EditDate(hlc, entity, "planned", "Planned", planned);
            if (request.SetDueDate && request.DueDate != task.DueDate)
                groups["due"] = EditDate(hlc, entity, "due", "Due", request.DueDate);

            if (request.Status is { } status && status != task.Status)
            {
                var terminal = status is WebReadModel.Done or WebReadModel.Cancelled;
                if (task.IsRecurring && (task.IsTerminal || terminal)) return Refuse("recurring");
                if (task.EachMustComplete && status == WebReadModel.Done) return Refuse("each");
                groups["status"] = Status(hlc, status, now);
            }

            return await PrepareTaskChangeAsync(scope, id, Guid.NewGuid().ToString("D"), groups, hlc, now, token);
        }, ct);
    }

    /// <summary>
    /// Pins a task to the top of its list's page, or unpins it. A list holds at most <see cref="TaskPins.MaxPerList"/> pinned tasks;
    /// pinning one more answers 409. Pinning an already pinned task, or unpinning one that is not, changes nothing.
    /// </summary>
    public Task<WriteOutcome> SetPinnedAsync(WebCaller caller, Guid id, WebPinRequest request, CancellationToken ct) =>
        PushAsync(caller, id, async (scope, token) =>
        {
            if (await read.TaskStateAsync(scope, id, token) is not { } state) return Refuse("not-found");
            var (task, _, streamId) = state;
            if (!task.CanChange) return Refuse(SyncRejection.Forbidden);
            if ((task.PinnedAt is not null) == request.Enabled) return new PreparedPush([]);
            if (request.Enabled)
            {
                var pinned = (await read.TasksInListAsync(scope, task.ListId, token)).Count(row => row.PinnedAt is not null);
                if (pinned >= TaskPins.MaxPerList) return Refuse("pin-limit");
            }

            var hlc = await changes.NextHlcAsync(streamId, "task", id.ToString("D"), token);
            if (hlc.WallMillis > Hlc.MaxWallMillis) return Refuse("clock-limit");
            return Change(Guid.NewGuid().ToString("D"), id,
                new() { ["pin"] = Group(hlc, ("PinnedAtUtc", request.Enabled ? Instant(time.GetUtcNow()) : null)) });
        }, ct);

    public Task<WriteOutcome> ActAsync(WebCaller caller, Guid id, WebTaskAction action, CancellationToken ct)
    {
        var changeId = Guid.NewGuid().ToString("D");
        return PushAsync(caller, id, async (scope, token) =>
        {
            if (await read.TaskStateAsync(scope, id, token) is not { } state)
            {
                return Refuse("not-found");
            }

            var (task, entity, streamId) = state;
            if (action is not (WebTaskAction.AddToMyDay or WebTaskAction.RemoveFromMyDay) && !task.CanChange)
                return Refuse(SyncRejection.Forbidden);
            if (task.IsRecurring && action == WebTaskAction.Reopen)
                return Refuse("recurring");

            if ((action is WebTaskAction.Complete && task.Status == WebReadModel.Done) ||
                (action is WebTaskAction.Reopen && !task.IsTerminal))
            {
                return new PreparedPush([]);
            }

            if (action is not WebTaskAction.Reopen && task.IsTerminal)
            {
                return Refuse("task-closed");
            }

            var now = time.GetUtcNow();
            var clock = new HybridClock(ServerDevice.Id, time);
            if (action is WebTaskAction.AddToMyDay or WebTaskAction.RemoveFromMyDay)
            {
                return await ChangeMyDayAsync(scope, id, action == WebTaskAction.AddToMyDay, clock, now, token);
            }

            var hlc = await changes.NextHlcAsync(streamId, "task", id.ToString("D"), token);
            if (hlc.WallMillis > Hlc.MaxWallMillis)
            {
                return Refuse("clock-limit");
            }

            if (action is WebTaskAction.PlanToday)
            {
                var (today, _) = await read.LocalDayAsync(scope.Account, now, token);
                if (task.PlannedDate == today && entity.Text("planned", "PlannedTime") is null)
                {
                    return new PreparedPush([]);
                }

                return Change(changeId, id, new Dictionary<string, SyncGroupState> { ["planned"] = Planned(hlc, today) });
            }

            if (action == WebTaskAction.Complete)
                return await CompleteAsync(scope, task, entity, streamId, changeId, hlc, now, token);

            return await PrepareTaskChangeAsync(scope, id, changeId,
                new() { ["status"] = Status(hlc, WebReadModel.NotStarted, now) }, hlc, now, token);
        }, ct);
    }

    private async Task<PreparedPush> CompleteAsync(ReadScope scope, WebTask task, WebEntity entity, Guid streamId,
        string changeId, Hlc hlc, DateTimeOffset now, CancellationToken ct)
    {
        var batch = new List<IncomingChange>();
        var completedAt = now;
        if (task.EachMustComplete)
        {
            var rows = await read.TaskAssigneeRowsAsync(streamId, [task.Id], ct);
            var mineKey = $"{task.Id:D}|{scope.Account.ProfileId:D}";
            var mine = rows.FirstOrDefault(row => row.EntityKey == mineKey);
            if (mine is null || new WebEntity(mine).IsDeleted) return Refuse("not-assigned");
            if (new WebEntity(mine).Instant("done", "CompletedAtUtc") is not null) return new([]);
            var doneClock = await changes.NextHlcAsync(streamId, "task_assignee", mineKey, ct);
            batch.Add(Upsert("task_assignee", mineKey, new() { ["done"] = Group(doneClock, ("CompletedAtUtc", Instant(now))) }));
            var latest = TaskAssignment.EachCompletion(rows.Select(row =>
            {
                var assigned = new WebEntity(row);
                return new AssignmentCompletion(row.EntityKey == mineKey ? now : assigned.Instant("done", "CompletedAtUtc"),
                    assigned.Instant("deleted", "DeletedAtUtc"));
            }));
            if (latest is null) return new(batch, Atomic: true);
            completedAt = latest.Value;
        }

        if (task.IsRecurring)
        {
            var advanced = await recurrence.AdvanceAsync(scope, streamId, task, entity, now, ct);
            if (advanced.Refusal is not null) return advanced;
            batch.AddRange(advanced.Changes);
        }

        var status = await PrepareTaskChangeAsync(scope, task.Id, changeId,
            new() { ["status"] = Status(hlc, WebReadModel.Done, completedAt) }, hlc, now, ct);
        return status.Refusal is not null ? status : new([.. status.Changes, .. batch], Atomic: true);
    }

    private async Task<PreparedPush> PrepareTaskChangeAsync(ReadScope scope, Guid id, string changeId,
        Dictionary<string, SyncGroupState> groups, Hlc hlc, DateTimeOffset now, CancellationToken ct)
    {
        if (groups.Count == 0) return new PreparedPush([]);
        var taskChange = Change(changeId, id, groups);
        if (groups.TryGetValue("status", out var status)
            && status.Values.Values["Status"] is long newStatus && newStatus is WebReadModel.Done or WebReadModel.Cancelled
            && scope.Account.ProfileId is { } profile)
        {
            var (today, _) = await read.LocalDayAsync(scope.Account, now, ct);
            if (await read.DayPlanAsync(scope, today, ct) is { Exists: false } plan
                && plan.Members.Any(item => item.TaskKey == id.ToString("D")))
            {
                // Preserve the membership of a task finished or cancelled from a confirmed week's initial day.
                var batch = InitializeMyDay(plan, profile, today, hlc, now);
                batch.AddRange(plan.Members.Select(item => MyDayItem(plan, item, 1, removed: false, hlc, now)));
                return await PrepareMyDayChangesAsync(scope, [.. batch, .. taskChange.Changes], ct);
            }
        }
        return taskChange;
    }

    public Task<WriteOutcome> MoveAsync(WebCaller caller, WebMoveDayTaskRequest request, CancellationToken ct) =>
        PushAsync(caller, null, async (scope, token) =>
        {
            var now = time.GetUtcNow();
            var (today, _) = await read.LocalDayAsync(scope.Account, now, token);
            if (request.Date != today) return Refuse("day-changed");
            if (scope.Account.ProfileId is not { } profile || await read.DayPlanAsync(scope, today, token) is not { } plan)
                return Refuse("setup-required");

            var order = WebReadModel.OrderedDayMembers(plan).Select(item => item.TaskKey).Distinct().ToList();
            var key = request.TaskId.ToString("D");
            var relativeTo = request.RelativeTo.ToString("D");
            var open = await read.OpenDayTaskKeysAsync(scope, [key, relativeTo], token);
            if (key == relativeTo || !order.Contains(key) || !order.Contains(relativeTo) || open.Count != 2)
                return Refuse("day-changed");

            order.Remove(key);
            order.Insert(order.IndexOf(relativeTo) + (request.Before ? 0 : 1), key);
            var positions = order.Select((taskKey, index) => (taskKey, position: index * 1024L))
                .ToDictionary(item => item.taskKey, item => item.position);
            var clock = new HybridClock(ServerDevice.Id, time);
            List<IncomingChange> batch = plan.Exists ? [] : InitializeMyDay(plan, profile, today, clock.TickLocal(), now);
            foreach (var item in plan.Members.Where(item => item.IsActive))
            {
                var position = positions[item.TaskKey];
                if (plan.Exists && item.Position == position) continue;
                var hlc = MyDayClock(clock, item);
                if (hlc.WallMillis > Hlc.MaxWallMillis) return Refuse("clock-limit");
                batch.Add(plan.Exists
                    ? Upsert("day_plan_item", item.Key, new() { ["position"] = Group(hlc, ("Position", position)) })
                    : MyDayItem(plan, item with { Position = position }, 1, removed: false, hlc, now));
            }
            return await PrepareMyDayChangesAsync(scope, batch, token);
        }, ct);

    public Task<WriteOutcome> CarryAsync(WebCaller caller, WebCarryDayRequest request, CancellationToken ct) =>
        PushAsync(caller, null, async (scope, token) =>
        {
            var now = time.GetUtcNow();
            var (today, _) = await read.LocalDayAsync(scope.Account, now, token);
            if (request.Date != today || request.FromDate >= today) return Refuse("day-changed");
            if (scope.Account.ProfileId is not { } profile || await read.DayPlanAsync(scope, today, token) is not { } plan)
                return Refuse("setup-required");
            if (await read.DayPlanAsync(scope, request.FromDate, token) is not { } source) return new PreparedPush([]);

            var active = plan.Members.Where(item => item.IsActive).Select(item => item.TaskKey).ToHashSet();
            var candidates = WebReadModel.OrderedDayMembers(source).Select(item => item.TaskKey).Distinct()
                .Where(key => !active.Contains(key)).ToArray();
            var open = await read.OpenDayTaskKeysAsync(scope, candidates, token);
            if (open.Count == 0) return new PreparedPush([]);

            var clock = new HybridClock(ServerDevice.Id, time);
            var initialHlc = clock.TickLocal();
            List<IncomingChange> batch = plan.Exists ? [] : InitializeMyDay(plan, profile, today, initialHlc, now);
            if (!plan.Exists) batch.AddRange(plan.Members.Select(item => MyDayItem(plan, item, 1, removed: false, initialHlc, now)));

            var lastPosition = plan.Members.Where(item => item.IsActive).Select(item => item.Position).DefaultIfEmpty(-1024).Max();
            foreach (var key in candidates.Where(open.Contains))
            {
                var existing = plan.Members.FirstOrDefault(item => item.TaskKey == key);
                var hlc = MyDayClock(clock, existing);
                if (hlc.WallMillis > Hlc.MaxWallMillis) return Refuse("clock-limit");
                lastPosition = NextPosition(lastPosition);
                var itemKey = existing?.Key ?? NameBasedId.Create(NameBasedId.Names.DayPlanItem(plan.Key, key)).ToString("D");
                batch.Add(MyDayItem(plan, new WebDayMember(itemKey, key, lastPosition, existing?.Entity), 2, removed: false, hlc, now));
            }
            return await PrepareMyDayChangesAsync(scope, batch, token);
        }, ct);

    internal static long NextPosition(long last) => last <= long.MaxValue - 1024 ? last + 1024 : last;

    private static Hlc MyDayClock(HybridClock clock, WebDayMember? member) =>
        member?.Entity?.Groups.Values.MaxBy(group => group.Hlc) is { } previous
            ? clock.Receive(previous.Hlc).Clock : clock.TickLocal();

    private async Task<PreparedPush> ChangeMyDayAsync(ReadScope scope, Guid id, bool add, HybridClock clock, DateTimeOffset now, CancellationToken ct)
    {
        var (today, _) = await read.LocalDayAsync(scope.Account, now, ct);
        if (scope.Account.ProfileId is not { } profile || await read.DayPlanAsync(scope, today, ct) is not { } plan)
        {
            return Refuse("setup-required");
        }

        var key = id.ToString("D");
        var member = plan.Members.FirstOrDefault(item => item.TaskKey == key && item.IsActive)
            ?? plan.Members.FirstOrDefault(item => item.TaskKey == key);
        if (add == (member?.IsActive == true))
        {
            return new PreparedPush([]);
        }

        var hlc = MyDayClock(clock, member);
        if (hlc.WallMillis > Hlc.MaxWallMillis)
        {
            return Refuse("clock-limit");
        }

        List<IncomingChange> changes = plan.Exists ? [] : InitializeMyDay(plan, profile, today, hlc, now);
        if (!plan.Exists)
        {
            foreach (var seeded in plan.Members.Where(item => item.TaskKey != key))
            {
                changes.Add(MyDayItem(plan, seeded, 1, removed: false, hlc, now));
            }
        }

        if (add)
        {
            var lastPosition = plan.Members.Where(item => item.IsActive).Select(item => item.Position).DefaultIfEmpty(-1024).Max();
            var position = NextPosition(lastPosition);
            var itemKey = member?.Key ?? NameBasedId.Create(NameBasedId.Names.DayPlanItem(plan.Key, key)).ToString("D");
            changes.Add(MyDayItem(plan, new WebDayMember(itemKey, key, position, member?.Entity), 0, removed: false, hlc, now));
        }
        else
        {
            foreach (var item in plan.Members.Where(item => item.TaskKey == key && item.IsActive))
            {
                var itemHlc = item.Entity?.Groups.Values.MaxBy(group => group.Hlc) is { } previous
                    ? clock.Receive(previous.Hlc).Clock : hlc;
                if (itemHlc.WallMillis > Hlc.MaxWallMillis)
                {
                    return Refuse("clock-limit");
                }
                changes.Add(MyDayItem(plan, item, 1, removed: true, itemHlc, now));
            }
        }

        return await PrepareMyDayChangesAsync(scope, changes, ct);
    }

    private static List<IncomingChange> InitializeMyDay(WebDayPlan plan, Guid profile, DateOnly today, Hlc hlc, DateTimeOffset now) =>
    [
        Upsert("day_plan", plan.Key, new()
        {
            ["create"] = Group(hlc, ("ProfileId", profile.ToString("D")),
                ("LocalDate", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("CreatedAtUtc", Instant(now))),
            ["seed"] = Group(hlc, ("SeededWeekPlanId", plan.WeekKey), ("SeededWeekRevision", plan.WeekRevision)),
            ["initialized"] = Group(hlc, ("InitializedAtUtc", Instant(now))),
        }),
    ];

    private async Task<PreparedPush> PrepareMyDayChangesAsync(ReadScope scope, IReadOnlyList<IncomingChange> changes, CancellationToken ct)
    {
        var newKeys = changes.Select(change => change.Change!.EntityKey).ToArray();
        var accountId = scope.AccountId;
        if (await db.PurgedDayRowExistsAsync(accountId, newKeys, ct))
        {
            return Refuse(SyncRejection.Purged);
        }

        return new PreparedPush(changes);
    }

    private static IncomingChange MyDayItem(WebDayPlan plan, WebDayMember member, long origin, bool removed, Hlc hlc, DateTimeOffset now)
    {
        var groups = new Dictionary<string, SyncGroupState>
        {
            ["removed"] = Group(hlc, ("RemovedAtUtc", removed ? Instant(now) : null)),
        };
        if (!removed || member.Entity is null)
        {
            groups["create"] = Group(hlc, ("DayPlanId", plan.Key), ("TaskId", member.TaskKey), ("Kind", 0L),
                ("Origin", origin), ("AddedAtUtc", Instant(now)),
                ("CreatedAtUtc", member.Entity?.Text("create", "CreatedAtUtc") ?? Instant(now)));
            groups["position"] = Group(hlc, ("Position", member.Position));
        }

        return Upsert("day_plan_item", member.Key, groups);
    }

    internal static IncomingChange Upsert(string kind, string key, Dictionary<string, SyncGroupState> groups)
    {
        var id = Guid.NewGuid().ToString("D");
        return new IncomingChange(id, SyncChange.Upsert(id, kind, key, groups), null);
    }

    private async Task<WriteOutcome> PushAsync(WebCaller caller, Guid? taskId, Func<ReadScope, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct)
    {
        var result = await sync.PushPreparedAsync(caller.AccountId, caller.DeviceId, WebClient.ClientSchema, SyncProtocol.Version2, async (account, token) =>
        {
            // Like the account lock, hold the device row until the write commits so revocation and a
            // task write have a definite order even if they arrive at different server instances.
            var device = await db.LockWebDeviceAsync(caller.DeviceId, account.Id, WebClient.Platform, token);
            if (!device)
            {
                return Refuse("device-unavailable");
            }

            // The scope is read under the account lock the push holds, so a removal that committed before this write is
            // already reflected, and one that comes after waits for it.
            var scope = await read.ScopeAsync(account.Id, token);
            return scope is null ? Refuse("account-unavailable") : await prepare(scope, token);
        }, ct);
        var refusal = result.Refusal ?? result.Outcome?.Rejected.FirstOrDefault()?.Reason;
        if (refusal is not null)
        {
            return refusal switch
            {
                "account-unavailable" or "device-unavailable" => WriteOutcome.Unauthorized,
                "not-found" or SyncRejection.Purged or SyncRejection.NotMember => WriteOutcome.NotFound,
                "setup-required" => Conflict("Connect Chaos on your desktop and sync your Inbox before adding tasks here."),
                "recurring" => Conflict("Use the occurrence’s completion button or reopen it on desktop."),
                "recurrence-unavailable" => Conflict("Could not advance this recurrence. Sync the series from desktop and try again."),
                "not-assigned" => WriteOutcome.Problem("Only an assignee can complete their part.", 403),
                "each" => Conflict("Use My part complete to record your completion."),
                "day-changed" => Conflict("My Day has changed. Refresh and try again."),
                "delegation-changed" => Conflict("This delegation has changed. Open the task again to see its current state."),
                "parent-invalid" => Conflict("Choose a page of the same space that still exists, and not the page itself or one under it."),
                "daily-page" => Conflict("Daily pages are listed by date and cannot be moved."),
                "daily-page-full" => Conflict("This entry would exceed the daily page’s text limit."),
                "page-locked" => Conflict("That page is locked. Unlock it on the page first."),
                "task-closed" => Conflict("Reopen this task before updating it."),
                "pin-limit" => Conflict(TaskPins.LimitMessage),
                "task-id-in-use" => Conflict("This task ID is already in use."),
                SyncRejection.Forbidden => WriteOutcome.Problem(ViewerMessage, 403),
                SyncRejection.SchemaTooOld => Conflict("The server requires a newer task format."),
                _ => Conflict("The change could not be synced."),
            };
        }

        if (taskId is not { } id) return WriteOutcome.NoContent;
        var current = await read.ScopeAsync(caller.AccountId, ct);
        return current is not null && await read.TaskDetailAsync(current, id, ct) is { } task
            ? WriteOutcome.Ok(task)
            : WriteOutcome.NotFound;
    }

    private const string ViewerMessage =
        "You are a viewer of this space, so you can read it but not change it. Ask an owner for editor access.";

    private static WriteOutcome Conflict(string detail) => WriteOutcome.Problem(detail, 409);

    private static PreparedPush Refuse(string reason) => new([], reason);

    private static PreparedPush Change(string changeId, Guid taskId, Dictionary<string, SyncGroupState> groups) =>
        new([new IncomingChange(changeId, SyncChange.Upsert(changeId, "task", taskId.ToString("D"), groups), null)]);

    internal static string Instant(DateTimeOffset instant) => instant.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);

    internal static SyncGroupState Status(Hlc hlc, int status, DateTimeOffset now) =>
        Group(hlc, ("Status", (long)status), ("CustomStateId", null), ("CompletedAtUtc", status == WebReadModel.Done ? Instant(now) : null), ("CancelledAtUtc", status == WebReadModel.Cancelled ? Instant(now) : null));

    internal static string? DateText(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static SyncGroupState EditDate(Hlc hlc, WebEntity entity, string group, string prefix, DateOnly? date) =>
        Group(hlc, (prefix + "Date", DateText(date)), (prefix + "Time", date is null ? null : entity.Text(group, prefix + "Time")),
            (prefix + "ZoneId", date is null ? null : entity.Text(group, prefix + "ZoneId")));

    private static SyncGroupState Planned(Hlc hlc, DateOnly? date) =>
        Group(hlc, ("PlannedDate", DateText(date)), ("PlannedTime", null), ("PlannedZoneId", null));

    internal static SyncGroupState Group(Hlc hlc, params (string Column, object? Value)[] fields) =>
        new(hlc, new SyncGroupValues(fields.ToDictionary(field => field.Column, field => field.Value)));
}
