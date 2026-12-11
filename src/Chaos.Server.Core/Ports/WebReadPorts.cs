using Chaos.Server.Data;

namespace Chaos.Server.Ports;

/// <summary>Account membership roles by space, for the in-process role cache.</summary>
public interface IMembershipStore
{
    /// <summary>The account's membership version, or null when there is no live account.</summary>
    Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct);

    /// <summary>The live spaces the account is a person-member of, with its role in each.</summary>
    Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct);
}

/// <summary>
/// The queries the mobile web read model makes over the synced entity rows. A stream is an account or a space stream;
/// purged rows are never returned. Task queries leave out the <c>notes</c> group.
/// </summary>
public interface IWebReadStore : IMembershipStore
{
    Task<Account?> FindLiveAccountAsync(Guid accountId, CancellationToken ct);

    Task<List<SyncEntityRow>> EntitiesAsync(IReadOnlyCollection<Guid> streams, string kind, bool includeMoved, CancellationToken ct);

    /// <summary>Rows of any of the kinds, not moved.</summary>
    Task<List<SyncEntityRow>> EntitiesOfKindsAsync(IReadOnlyCollection<Guid> streams, IReadOnlyCollection<string> kinds, CancellationToken ct);

    /// <summary>The row with the key (the lowest stream first when several streams hold it), or null.</summary>
    Task<SyncEntityRow?> EntityAsync(IReadOnlyCollection<Guid> streams, string kind, string key, bool includeMoved, CancellationToken ct);

    /// <summary>Undeleted tasks, pages and pads whose title, notes or text contain the query, case-insensitively.</summary>
    Task<List<SyncEntityRow>> SearchAsync(IReadOnlyCollection<Guid> streams, string query, CancellationToken ct);

    Task<List<SyncEntityRow>> TasksByKeysAsync(IReadOnlyCollection<Guid> streams, string[] keys, CancellationToken ct);

    /// <summary>Undeleted tasks placed in the container.</summary>
    Task<List<SyncEntityRow>> TasksInContainerAsync(IReadOnlyCollection<Guid> streams, string containerKey, CancellationToken ct);

    /// <summary>Tasks planned or due between the two <c>yyyy-MM-dd</c> dates, plus any of <paramref name="orKeys"/>.</summary>
    Task<List<SyncEntityRow>> TasksBetweenAsync(IReadOnlyCollection<Guid> streams, string first, string last, string[]? orKeys, CancellationToken ct);

    Task<List<SyncEntityRow>> AssigneeRowsAsync(Guid spaceId, string[] taskKeys, CancellationToken ct);

    Task<List<SpaceMember>> MembersAsync(IReadOnlyCollection<Guid> spaceIds, CancellationToken ct);

    Task<List<SyncEntityRow>> DiaryRowsAsync(Guid stream, string taskKey, CancellationToken ct);

    /// <summary>The task's subtask rows (deleted ones included; the caller skips them).</summary>
    Task<List<SyncEntityRow>> SubtaskRowsAsync(Guid stream, string taskKey, CancellationToken ct);

    /// <summary>
    /// Diary entries written by <paramref name="author"/> whose <c>EntryAtUtc</c> text sorts from <paramref name="from"/> up to (not including) <paramref name="before"/>.
    /// The bounds are <c>yyyy-MM-dd</c> dates, a day wider than the local day on each side; the caller keeps the entries that really fall inside it.
    /// </summary>
    Task<List<SyncEntityRow>> DiaryBetweenAsync(Guid stream, string author, string from, string before, CancellationToken ct);

    Task<List<SyncEntityRow>> OccurrencesInSeriesAsync(Guid stream, string seriesId, CancellationToken ct);

    Task<SyncEntityRow?> DayPlanAsync(Guid account, string profile, string day, CancellationToken ct);

    Task<List<SyncEntityRow>> DayPlanItemsAsync(Guid account, string planKey, CancellationToken ct);

    /// <summary>The latest confirmed week plan that starts between the two dates.</summary>
    Task<SyncEntityRow?> ConfirmedWeekAsync(Guid account, string profile, string earliest, string day, CancellationToken ct);

    /// <summary>The week's assignments; with <paramref name="placementDay"/>, only those placed on that day.</summary>
    Task<List<SyncEntityRow>> WeekAssignmentsAsync(Guid account, string weekKey, string? placementDay, CancellationToken ct);

    Task<List<SyncEntityRow>> DelegationRowsAsync(Guid stream, string taskKey, CancellationToken ct);

    Task<List<SyncEntityRow>> AttachmentsOwnedByAsync(Guid stream, string ownerKey, CancellationToken ct);
}
