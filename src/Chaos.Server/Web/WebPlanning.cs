using System.Globalization;
using Chaos.Server.Data;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;
using static Chaos.Server.Web.WebTaskWrites;

namespace Chaos.Server.Web;

internal sealed record WebWeekEntry(WebTask Task, DateOnly? PlannedDate, DateOnly? DueDate);
internal sealed record WebWeek(DateOnly? Start, IReadOnlyList<WebWeekEntry> Entries);
internal sealed record WebAssigned(IReadOnlyList<WebTask> Tasks);
internal sealed record WebDelegation(Guid Id, int State, string? Message, string? DoneDefinition, string? Response, bool CanRespond);

internal sealed partial class WebReadModel
{
    public async Task<WebWeek> WeekAsync(ReadScope scope, CancellationToken ct)
    {
        if (scope.Account.ProfileId is not { } profile) return new(null, []);
        var (today, _) = await LocalDayAsync(scope.Account, clock.GetUtcNow(), ct);
        if (await ConfirmedWeekAsync(scope.AccountId, profile.ToString("D"), today, DateText(today)!, ct) is not { } week)
            return new(null, []);
        var confirmed = new WebEntity(week);
        if (confirmed.Number("state", "ConfirmedRevision") is not > 0 || confirmed.Date("create", "WeekStartDate") is not { } start)
            return new(null, []);

        var assignments = await db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {scope.AccountId} AND "Kind" = 'week_assignment'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'WeekPlanId' = {week.EntityKey}
            """).AsNoTracking().ToListAsync(ct);
        var placed = assignments.Select(row => new WebEntity(row))
            .Where(row => row.Id("create", "TaskId") is not null && row.Date("placement", "LocalDate") is not null)
            .GroupBy(row => row.Id("create", "TaskId")!.Value)
            .ToDictionary(group => group.Key, group => group.Min(row => row.Date("placement", "LocalDate")));
        var keys = placed.Keys.Select(id => id.ToString("D")).ToArray();
        var end = start.AddDays(6);
        var streams = scope.StreamIds;
        var first = DateText(start);
        var last = DateText(end);
        var rows = await db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups" - 'notes' AS "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities" WHERE "StreamId" = ANY({streams}) AND "Kind" = 'task'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND
              ("EntityKey" = ANY({keys})
              OR "Groups" -> 'planned' -> 'values' ->> 'PlannedDate' BETWEEN {first} AND {last}
              OR "Groups" -> 'due' -> 'values' ->> 'DueDate' BETWEEN {first} AND {last})
            """).AsNoTracking().ToListAsync(ct);
        var lists = (await ListsAsync(scope, ct)).Spaces.SelectMany(space => space.Lists).Select(list => list.Id).ToHashSet();
        return new(start, [.. rows.Select(row => ReadTask(row.AccountId, row.EntityKey, new WebEntity(row), scope, includeNotes: false))
            .OfType<WebTask>().Where(task => lists.Contains(task.ListId))
            .Select(task => new WebWeekEntry(task, InWeek(task.PlannedDate ?? placed.GetValueOrDefault(task.Id)), InWeek(task.DueDate)))
            .Where(entry => entry.PlannedDate is not null || entry.DueDate is not null)
            .OrderBy(entry => entry.Task.Position).ThenBy(entry => entry.Task.Id)]);

        DateOnly? InWeek(DateOnly? date) => date >= start && date <= end ? date : null;
    }

    public async Task<WebAssigned> AssignedAsync(ReadScope scope, CancellationToken ct)
    {
        if (scope.Account.ProfileId is not { } profile) return new([]);
        var streams = scope.StreamIds;
        var member = profile.ToString("D");
        var rows = await db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = ANY({streams}) AND "Kind" = 'task_assignee'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND split_part("EntityKey", '|', 2) = {member}
              AND "Groups" -> 'deleted' -> 'values' ->> 'DeletedAtUtc' IS NULL
            """).AsNoTracking().ToListAsync(ct);
        var keys = rows.Select(row => row.EntityKey.Split('|')[0]).Distinct().ToArray();
        if (keys.Length == 0) return new([]);
        var assigned = rows.Select(row => (row.AccountId, row.EntityKey.Split('|')[0])).ToHashSet();
        var lists = (await ListsAsync(scope, ct)).Spaces.SelectMany(space => space.Lists).Select(list => list.Id).ToHashSet();
        var tasks = (await TasksByKeyAsync(scope, keys, ct)).Where(task => !task.IsTerminal && lists.Contains(task.ListId)
            && assigned.Contains((scope.StreamOf(task.SpaceId), task.Id.ToString("D"))))
            .OrderBy(task => task.DueDate ?? DateOnly.MaxValue).ThenBy(task => task.Title, StringComparer.OrdinalIgnoreCase).ThenBy(task => task.Id).ToArray();
        return new([.. TasksWithAssignees(scope, tasks, await AssigneesAsync(scope, tasks, ct))]);
    }

    private async Task<WebDelegation?> TaskDelegationAsync(ReadScope scope, Guid stream, Guid task, CancellationToken ct)
    {
        var rows = await DelegationRowsAsync(stream, task, ct);
        foreach (var row in rows.OrderByDescending(row => row.LastSeq))
        {
            var entity = new WebEntity(row);
            if (entity.IsDeleted || !Guid.TryParse(row.EntityKey, out var id)) continue;
            var state = (DelegationState)(entity.Number("state", "State") ?? 0);
            var mine = scope.Account.ProfileId is { } profile && entity.Id("create", "ToMemberId") == profile;
            if (!DelegationTransitions.IsActive(state) && !mine) continue;
            return new(id, (int)state, entity.Text("brief", "Message"), entity.Text("brief", "DoneDefinition"),
                entity.Text("state", "Response"), mine && DelegationTransitions.Actor(state, DelegationState.Declined) == DelegationParty.To);
        }
        return null;
    }

    internal async Task<List<SyncEntityRow>> DelegationRowsAsync(Guid stream, Guid task, CancellationToken ct)
    {
        var key = task.ToString("D");
        return await db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {stream} AND "Kind" = 'task_delegation'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND "Groups" -> 'create' -> 'values' ->> 'TaskId' = {key}
            """).AsNoTracking().ToListAsync(ct);
    }

    private async Task<SyncEntityRow?> ConfirmedWeekAsync(Guid accountId, string profile, DateOnly date, string day, CancellationToken ct)
    {
        var earliest = date.AddDays(-Math.Min(6, date.DayNumber)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return await db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities"
            WHERE "StreamId" = {accountId} AND "Kind" = 'week_plan' AND "PurgedAt" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'ProfileId' = {profile}
              AND "Groups" -> 'state' -> 'values' ->> 'State' = '1'
              AND "Groups" -> 'create' -> 'values' ->> 'WeekStartDate' BETWEEN {earliest} AND {day}
            ORDER BY "Groups" -> 'create' -> 'values' ->> 'WeekStartDate' DESC, "EntityKey" LIMIT 1
            """).AsNoTracking().FirstOrDefaultAsync(ct);
    }
}
