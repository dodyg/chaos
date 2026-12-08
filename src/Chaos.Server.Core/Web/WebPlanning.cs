using System.Globalization;
using Chaos.Server.Data;
using Chaos.Sync;

namespace Chaos.Server.Web;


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

        var assignments = await store.WeekAssignmentsAsync(scope.AccountId, week.EntityKey, null, ct);
        var placed = assignments.Select(row => new WebEntity(row))
            .Where(row => row.Id("create", "TaskId") is not null && row.Date("placement", "LocalDate") is not null)
            .GroupBy(row => row.Id("create", "TaskId")!.Value)
            .ToDictionary(group => group.Key, group => group.Min(row => row.Date("placement", "LocalDate")));
        var keys = placed.Keys.Select(id => id.ToString("D")).ToArray();
        var end = start.AddDays(6);
        var streams = scope.StreamIds;
        var first = DateText(start);
        var last = DateText(end);
        var rows = await store.TasksBetweenAsync(streams, first!, last!, keys, ct);
        var lists = (await ListsAsync(scope, ct)).Spaces.SelectMany(space => space.Lists).Select(list => list.Id).ToHashSet();
        return new(start, [.. rows.Select(row => ReadTask(row.AccountId, row.EntityKey, new WebEntity(row), scope, includeNotes: false))
            .OfType<WebTask>().Where(task => lists.Contains(task.ListId))
            .Select(task => new WebWeekEntry(task, InWeek(task.PlannedDate ?? placed.GetValueOrDefault(task.Id)), InWeek(task.DueDate)))
            .Where(entry => entry.PlannedDate is not null || entry.DueDate is not null)
            .OrderBy(entry => entry.Task.Position).ThenBy(entry => entry.Task.Id)]);

        DateOnly? InWeek(DateOnly? date) => date >= start && date <= end ? date : null;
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
        return await store.DelegationRowsAsync(stream, key, ct);
    }

    private async Task<SyncEntityRow?> ConfirmedWeekAsync(Guid accountId, string profile, DateOnly date, string day, CancellationToken ct)
    {
        var earliest = date.AddDays(-Math.Min(6, date.DayNumber)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return await store.ConfirmedWeekAsync(accountId, profile, earliest, day, ct);
    }
}
