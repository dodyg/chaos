using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

/// <summary>An in-memory <see cref="IWebReadStore"/>: the entity rows are a list, and queries filter it. Only what the tests reach is implemented.</summary>
internal sealed class FakeWebReadStore : IWebWriteStore
{
    private static readonly Guid Device = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public List<Account> Accounts { get; } = [];
    public List<SyncEntityRow> Rows { get; } = [];
    public List<SpaceMember> Members { get; } = [];

    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId && a.DeletedAt is null)?.MembershipVersion);

    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, short>>(Members
            .Where(m => m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null)
            .ToDictionary(m => m.SpaceId, m => m.Role));

    public Task<Account?> FindLiveAccountAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId && a.DeletedAt is null));

    /// <summary>Adds an entity row whose groups all carry one clock.</summary>
    public SyncEntityRow Add(Guid stream, string kind, string key, params (string Group, string Column, object? Value)[] values)
    {
        var hlc = Hlc.Create(1_000, 0, Device);
        var groups = values.GroupBy(v => v.Group).ToDictionary(g => g.Key,
            g => new SyncGroupState(hlc, new SyncGroupValues(g.ToDictionary(v => v.Column, v => v.Value))));
        var row = new SyncEntityRow { AccountId = stream, Kind = kind, EntityKey = key, Groups = SyncJson.WriteGroups(groups) };
        Rows.Add(row);
        return row;
    }

    private IEnumerable<SyncEntityRow> Live(IReadOnlyCollection<Guid> streams) =>
        Rows.Where(r => streams.Contains(r.AccountId) && r.PurgedAt is null);

    public Task<List<SyncEntityRow>> EntitiesAsync(IReadOnlyCollection<Guid> streams, string kind, bool includeMoved, CancellationToken ct) =>
        Task.FromResult(Live(streams).Where(r => r.Kind == kind && (includeMoved || r.MovedTo is null)).ToList());

    public Task<List<SyncEntityRow>> EntitiesOfKindsAsync(IReadOnlyCollection<Guid> streams, IReadOnlyCollection<string> kinds, CancellationToken ct) =>
        Task.FromResult(Live(streams).Where(r => kinds.Contains(r.Kind) && r.MovedTo is null).ToList());

    public Task<SyncEntityRow?> EntityAsync(IReadOnlyCollection<Guid> streams, string kind, string key, bool includeMoved, CancellationToken ct) =>
        Task.FromResult(Live(streams).Where(r => r.Kind == kind && r.EntityKey == key && (includeMoved || r.MovedTo is null))
            .OrderBy(r => r.AccountId).FirstOrDefault());

    public Task<List<SyncEntityRow>> TasksInContainerAsync(IReadOnlyCollection<Guid> streams, string containerKey, CancellationToken ct) =>
        Task.FromResult(Live(streams).Where(r => r.Kind == "task" && r.MovedTo is null && Text(r, "place", "ContainerId") == containerKey
            && Text(r, "deleted", "DeletedAtUtc") is null).ToList());

    public Task<List<SyncEntityRow>> DiaryBetweenAsync(Guid stream, string author, string from, string before, CancellationToken ct) =>
        Task.FromResult(Live([stream]).Where(r => r.Kind == "diary_entry" && r.MovedTo is null && Text(r, "create", "AuthorProfileId") == author
            && Text(r, "create", "EntryAtUtc") is { } at && string.CompareOrdinal(at, from) >= 0 && string.CompareOrdinal(at, before) < 0).ToList());

    public Task<List<SyncEntityRow>> AssigneeRowsAsync(Guid spaceId, string[] taskKeys, CancellationToken ct) =>
        Task.FromResult(Rows.Where(r => r.AccountId == spaceId && r.Kind == "assignee" && r.PurgedAt is null
            && taskKeys.Contains(r.EntityKey.Split('|')[0])).ToList());

    public Task<List<SpaceMember>> MembersAsync(IReadOnlyCollection<Guid> spaceIds, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => spaceIds.Contains(m.SpaceId)).ToList());

    public Task<List<SyncEntityRow>> SearchAsync(IReadOnlyCollection<Guid> streams, string query, CancellationToken ct) =>
        Task.FromResult(Live(streams).Where(r => r.Kind == "task" && r.MovedTo is null && Text(r, "deleted", "DeletedAtUtc") is null
            && (Text(r, "title", "Title") ?? "").Contains(query, StringComparison.OrdinalIgnoreCase)).ToList());

    public Task<List<SyncEntityRow>> TasksByKeysAsync(IReadOnlyCollection<Guid> streams, string[] keys, CancellationToken ct) =>
        Task.FromResult(Live(streams).Where(r => r.Kind == "task" && keys.Contains(r.EntityKey)).ToList());

    public Task<List<SyncEntityRow>> TasksBetweenAsync(IReadOnlyCollection<Guid> streams, string first, string last, string[]? orKeys, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<List<SyncEntityRow>> DiaryRowsAsync(Guid stream, string taskKey, CancellationToken ct) => Task.FromResult(new List<SyncEntityRow>());
    public Task<List<SyncEntityRow>> SubtaskRowsAsync(Guid stream, string taskKey, CancellationToken ct) => Task.FromResult(new List<SyncEntityRow>());
    public Task<List<SyncEntityRow>> OccurrencesInSeriesAsync(Guid stream, string seriesId, CancellationToken ct) => throw new NotSupportedException();
    public Task<SyncEntityRow?> DayPlanAsync(Guid account, string profile, string day, CancellationToken ct) => Task.FromResult<SyncEntityRow?>(null);
    public Task<List<SyncEntityRow>> DayPlanItemsAsync(Guid account, string planKey, CancellationToken ct) => Task.FromResult(new List<SyncEntityRow>());
    public Task<SyncEntityRow?> ConfirmedWeekAsync(Guid account, string profile, string earliest, string day, CancellationToken ct) => Task.FromResult<SyncEntityRow?>(null);
    public Task<List<SyncEntityRow>> WeekAssignmentsAsync(Guid account, string weekKey, string? placementDay, CancellationToken ct) => Task.FromResult(new List<SyncEntityRow>());
    public Task<List<SyncEntityRow>> DelegationRowsAsync(Guid stream, string taskKey, CancellationToken ct) => Task.FromResult(new List<SyncEntityRow>());
    public Task<List<SyncEntityRow>> AttachmentsOwnedByAsync(Guid stream, string ownerKey, CancellationToken ct) => Task.FromResult(new List<SyncEntityRow>());

    // ---- IWebWriteStore
    public HashSet<Guid> Logged { get; } = [];
    public bool DeviceLive { get; set; } = true;

    public Task<bool> LockWebDeviceAsync(Guid deviceId, Guid accountId, string platform, CancellationToken ct) => Task.FromResult(DeviceLive);

    public Task<List<SyncEntityRow>> EntityRowsAsync(IReadOnlyCollection<Guid> streams, string kind, string key, int limit, CancellationToken ct) =>
        Task.FromResult(Rows.Where(r => streams.Contains(r.AccountId) && r.Kind == kind && r.EntityKey == key).Take(limit).ToList());

    public Task<SyncEntityRow?> LiveEntityAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        Task.FromResult(Rows.FirstOrDefault(r => r.AccountId == stream && r.Kind == kind && r.EntityKey == key && r.PurgedAt is null && r.MovedTo is null));

    public Task<bool> ChangeLoggedAsync(IReadOnlyCollection<Guid> streams, Guid changeId, CancellationToken ct) => Task.FromResult(Logged.Contains(changeId));

    public Task<bool> EntityExistsAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        Task.FromResult(Rows.Any(r => r.AccountId == stream && r.Kind == kind && r.EntityKey == key));

    public Task<bool> PurgedDayRowExistsAsync(Guid account, string[] keys, CancellationToken ct) =>
        Task.FromResult(Rows.Any(r => r.AccountId == account && r.PurgedAt is not null && r.Kind is "day_plan" or "day_plan_item" && keys.Contains(r.EntityKey)));

    public Task<SpaceMember?> MemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Members.FirstOrDefault(m => m.SpaceId == spaceId && m.MemberId == memberId));

    public Task<List<Guid>> LiveEditorIdsAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.SpaceId == spaceId && m.RemovedAt is null && m.MemberKind == SpaceMember.PersonKind
            && m.Role is SpaceMember.OwnerRole or SpaceMember.EditorRole).Select(m => m.MemberId).ToList());

    public Task<List<SyncEntityRow>> PadRowsAsync(Guid account, CancellationToken ct) =>
        Task.FromResult(Rows.Where(r => r.AccountId == account && r.Kind == "pad").ToList());

    public Task<SyncEntityRow?> DailyPageAsync(Guid account, string spaceKey, string date, CancellationToken ct) =>
        Task.FromResult(Rows.FirstOrDefault(r => r.AccountId == account && r.Kind == "page" && r.PurgedAt is null && r.MovedTo is null
            && Text(r, "create", "SpaceId") == spaceKey && Text(r, "create", "DailyDate") == date));

    /// <summary>Applies an upsert the way the service would: merges its groups into the stored row and logs the change.</summary>
    public void Apply(Guid stream, SyncChange change)
    {
        var row = Rows.FirstOrDefault(r => r.AccountId == stream && r.Kind == change.Kind && r.EntityKey == change.EntityKey);
        var merge = Merge.Apply(row is null ? null : SyncJson.ReadGroups(row.Groups), change);
        if (row is null)
            Rows.Add(new SyncEntityRow { AccountId = stream, Kind = change.Kind, EntityKey = change.EntityKey, Groups = SyncJson.WriteGroups(merge.Merged) });
        else
            row.Groups = SyncJson.WriteGroups(merge.Merged);
        Logged.Add(Guid.Parse(change.ChangeId));
    }

    private static string? Text(SyncEntityRow row, string group, string column) =>
        SyncJson.ReadGroups(row.Groups).GetValueOrDefault(group)?.Values.Values.GetValueOrDefault(column) as string;
}
