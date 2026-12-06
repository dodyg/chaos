using System.Globalization;
using System.Security.Claims;
using Chaos.Domain.Tasks;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Web;

internal sealed record WebCaptureRequest(string? Title, Guid? ListId, DateOnly? PlannedDate, Guid? RequestId);

internal sealed record WebEditTaskRequest(string? Title, string? Notes, int? Status, bool SetPlannedDate,
    DateOnly? PlannedDate, bool SetDueDate, DateOnly? DueDate, int? PlanOffset);

internal sealed record WebMoveDayTaskRequest(DateOnly Date, Guid TaskId, Guid RelativeTo, bool Before);
internal sealed record WebCarryDayRequest(DateOnly Date, DateOnly FromDate);

internal enum WebTaskAction
{
    Complete,
    Reopen,
    PlanToday,
    AddToMyDay,
    RemoveFromMyDay,
}

/// <summary>
/// The PWA's task writes. Each becomes ordinary sync changes, pushed through <see cref="SyncService"/> with protocol 2, so a
/// task in a shared space is routed to its space stream and checked against the member's role like any device's change
/// (PLAN3 8.4). My Day membership is a personal overlay in the account stream whatever the task's space.
/// </summary>
internal sealed partial class WebTaskWrites(ChaosDbContext db, WebReadModel read, SyncService sync, ServerChangeWriter changes, TimeProvider time, WebRecurrence recurrence)
{
    public Task<IResult> CaptureAsync(WebCaller caller, WebCaptureRequest request, CancellationToken ct)
    {
        var title = request.Title?.Trim();
        if (string.IsNullOrEmpty(title) || title.EnumerateRunes().Count() > 500 || request.RequestId == Guid.Empty)
        {
            return Task.FromResult(Results.Problem("Enter a task title of up to 500 characters.", statusCode: StatusCodes.Status400BadRequest));
        }

        var id = request.RequestId ?? Guid.NewGuid();
        // The task ID doubles as the browser's idempotency key for an add with a lost response.
        var changeId = NameBasedId.Create($"web-task:{id:D}").ToString("D");
        return PushAsync(caller, id, async (scope, token) =>
        {
            var key = id.ToString("D");
            var streams = scope.StreamIds;
            var existing = await db.SyncEntities.AsNoTracking()
                .Where(e => streams.Contains(e.AccountId) && e.Kind == "task" && e.EntityKey == key).Take(2).ToListAsync(token);
            if (existing.Count > 0)
            {
                var entity = existing.Count == 1 ? new WebEntity(existing[0]) : null;
                return entity is not null && existing[0].PurgedAt is null && !entity.IsDeleted && scope.IsReadable(existing[0].AccountId, entity)
                    && await db.SyncChanges.AnyAsync(row => streams.Contains(row.AccountId) && row.ChangeId == Guid.Parse(changeId), token)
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

    public Task<IResult> EditAsync(WebCaller caller, Guid id, WebEditTaskRequest request, CancellationToken ct)
    {
        var title = request.Title?.Trim();
        if (title is not null && (title.Length == 0 || title.EnumerateRunes().Count() > 500))
        {
            return Task.FromResult<IResult>(Results.Problem("Enter a task title of up to 500 characters.", statusCode: 400));
        }
        if (request.Status is < WebReadModel.NotStarted or > WebReadModel.Cancelled
            || request.PlanOffset is < 0 or > 1 || (request.SetPlannedDate && request.PlanOffset is not null))
        {
            return Task.FromResult<IResult>(Results.Problem("Choose a valid status and planned date.", statusCode: 400));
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

    public Task<IResult> ActAsync(WebCaller caller, Guid id, WebTaskAction action, CancellationToken ct)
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
            var clock = new HybridClock(ServerChangeWriter.DeviceId, time);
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

    public Task<IResult> MoveAsync(WebCaller caller, WebMoveDayTaskRequest request, CancellationToken ct) =>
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
            var clock = new HybridClock(ServerChangeWriter.DeviceId, time);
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

    public Task<IResult> CarryAsync(WebCaller caller, WebCarryDayRequest request, CancellationToken ct) =>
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

            var clock = new HybridClock(ServerChangeWriter.DeviceId, time);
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
        if (await db.SyncEntities.AnyAsync(row => row.AccountId == accountId && row.PurgedAt != null
            && (row.Kind == "day_plan" || row.Kind == "day_plan_item") && newKeys.Contains(row.EntityKey), ct))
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

    private async Task<IResult> PushAsync(WebCaller caller, Guid? taskId, Func<ReadScope, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct)
    {
        var result = await sync.PushPreparedAsync(caller.AccountId, caller.DeviceId, WebSession.ClientSchema, SyncProtocol.Version2, async (account, token) =>
        {
            // Like the account lock, hold the device row until the write commits so revocation and a
            // task write have a definite order even if they arrive at different server instances.
            var device = await db.Devices.FromSqlInterpolated($"""
                SELECT * FROM "Devices" WHERE "Id" = {caller.DeviceId} AND "AccountId" = {account.Id}
                  AND "Platform" = {WebSession.Platform} AND "RevokedAt" IS NULL FOR UPDATE
                """).AsNoTracking().FirstOrDefaultAsync(token);
            if (device is null)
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
                "account-unavailable" or "device-unavailable" => Results.Unauthorized(),
                "not-found" or SyncRejection.Purged or SyncRejection.NotMember => Results.NotFound(),
                "setup-required" => Conflict("Connect Chaos on your desktop and sync your Inbox before adding tasks here."),
                "recurring" => Conflict("Use the occurrence’s completion button or reopen it on desktop."),
                "recurrence-unavailable" => Conflict("Could not advance this recurrence. Sync the series from desktop and try again."),
                "not-assigned" => Results.Problem("Only an assignee can complete their part.", statusCode: StatusCodes.Status403Forbidden),
                "each" => Conflict("Use My part complete to record your completion."),
                "day-changed" => Conflict("My Day has changed. Refresh and try again."),
                "delegation-changed" => Conflict("This delegation has changed. Open the task again to see its current state."),
                "daily-page-full" => Conflict("This entry would exceed the daily page’s text limit."),
                "task-closed" => Conflict("Reopen this task before updating it."),
                "task-id-in-use" => Conflict("This task ID is already in use."),
                SyncRejection.Forbidden => Results.Problem(ViewerMessage, statusCode: StatusCodes.Status403Forbidden),
                SyncRejection.SchemaTooOld => Conflict("The server requires a newer task format."),
                _ => Conflict("The change could not be synced."),
            };
        }

        if (taskId is not { } id) return Results.NoContent();
        var current = await read.ScopeAsync(caller.AccountId, ct);
        return current is not null && await read.TaskDetailAsync(current, id, ct) is { } task
            ? Results.Ok(task)
            : Results.NotFound();
    }

    private const string ViewerMessage =
        "You are a viewer of this space, so you can read it but not change it. Ask an owner for editor access.";

    private static IResult Conflict(string detail) => Results.Problem(detail, statusCode: StatusCodes.Status409Conflict);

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

internal static class WebWriteEndpoints
{
    public static void MapWebWrites(this RouteGroupBuilder web)
    {
        web.MapPost("/tasks", (ClaimsPrincipal user, WebCaptureRequest request, WebTaskWrites writes, CancellationToken ct) =>
            writes.CaptureAsync(WebCaller.From(user), request, ct)).AddEndpointFilter<WebAntiforgery>();

        web.MapPost("/tasks/{id:guid}/edit", (Guid id, ClaimsPrincipal user, WebEditTaskRequest request, WebTaskWrites writes, CancellationToken ct) =>
            writes.EditAsync(WebCaller.From(user), id, request, ct)).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/today/move", (ClaimsPrincipal user, WebMoveDayTaskRequest request, WebTaskWrites writes, CancellationToken ct) =>
            writes.MoveAsync(WebCaller.From(user), request, ct)).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/today/carry", (ClaimsPrincipal user, WebCarryDayRequest request, WebTaskWrites writes, CancellationToken ct) =>
            writes.CarryAsync(WebCaller.From(user), request, ct)).AddEndpointFilter<WebAntiforgery>();

        web.MapPost("/tasks/{id:guid}/reply", (Guid id, ClaimsPrincipal user, WebTextCapture request, WebTaskWrites writes, CancellationToken ct) =>
            writes.ReplyAsync(WebCaller.From(user), id, request, ct)).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/tasks/{id:guid}/delegations/{delegation:guid}/respond", (Guid id, Guid delegation, ClaimsPrincipal user,
            WebDelegationResponse request, WebTaskWrites writes, CancellationToken ct) =>
            writes.RespondAsync(WebCaller.From(user), id, delegation, request, ct)).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pad", (ClaimsPrincipal user, WebTextCapture request, WebTaskWrites writes, CancellationToken ct) =>
            writes.CaptureTextAsync(WebCaller.From(user), request, daily: false, ct)).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pages/daily/append", (ClaimsPrincipal user, WebTextCapture request, WebTaskWrites writes, CancellationToken ct) =>
            writes.CaptureTextAsync(WebCaller.From(user), request, daily: true, ct)).AddEndpointFilter<WebAntiforgery>();

        MapAction(web, "complete", WebTaskAction.Complete);
        MapAction(web, "reopen", WebTaskAction.Reopen);
        MapAction(web, "plan-today", WebTaskAction.PlanToday);
        MapAction(web, "add-to-my-day", WebTaskAction.AddToMyDay);
        MapAction(web, "remove-from-my-day", WebTaskAction.RemoveFromMyDay);
    }

    private static void MapAction(RouteGroupBuilder web, string route, WebTaskAction action) =>
        web.MapPost($"/tasks/{{id:guid}}/{route}", (Guid id, ClaimsPrincipal user, WebTaskWrites writes, CancellationToken ct) =>
            writes.ActAsync(WebCaller.From(user), id, action, ct)).AddEndpointFilter<WebAntiforgery>();
}
