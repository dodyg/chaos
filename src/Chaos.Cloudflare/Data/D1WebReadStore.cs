using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

/// <summary><see cref="IWebReadStore"/> on D1: the group filters are in the generated queries of <c>WebReadQueries</c>.</summary>
internal class D1WebReadStore(CfD1Database db) : IWebReadStore
{
    public static SyncEntityRow ToRow(SyncEntityRowD1 row) => new()
    {
        AccountId = Guid.Parse(row.StreamId), Kind = row.Kind, EntityKey = row.EntityKey, Groups = row.Groups, LastSeq = row.LastSeq,
        MovedTo = row.MovedTo is null ? null : Guid.Parse(row.MovedTo), PurgedAt = D1Convert.At(row.PurgedAt), UpdatedAt = D1Convert.At(row.UpdatedAt),
    };

    protected static string Json(IEnumerable<Guid> ids) => JsonSerializer.Serialize(ids.Select(id => id.ToString("D")).ToArray(), WorkerJsonContext.Default.StringArray);

    protected static string Json(IEnumerable<string> values) => JsonSerializer.Serialize(values.ToArray(), WorkerJsonContext.Default.StringArray);

    protected static async Task<List<SyncEntityRow>> Many(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SyncEntityRowD1).Select(ToRow)];

    protected static async Task<SyncEntityRow?> One(CfD1PreparedStatement statement) => (await Many(statement)).FirstOrDefault();

    public async Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) =>
        (await FindLiveAccountAsync(accountId, ct))?.MembershipVersion;

    public async Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) =>
        (await D1Queries.MemberRolesOfAccountStatement(db, accountId).AllAsync()).DeserializeResults(D1JsonContext.Default.MemberRoleRow)
            .ToDictionary(row => Guid.Parse(row.SpaceId), row => (short)row.Role);

    public Task<Account?> FindLiveAccountAsync(Guid accountId, CancellationToken ct) => new D1AccountStore(db).FindLiveAsync(accountId, ct);

    public Task<List<SyncEntityRow>> EntitiesAsync(IReadOnlyCollection<Guid> streams, string kind, bool includeMoved, CancellationToken ct) =>
        Many(includeMoved ? D1Queries.WebEntitiesOfKindWithMovedStatement(db, Json(streams), kind) : D1Queries.WebEntitiesOfKindStatement(db, Json(streams), kind));

    public Task<List<SyncEntityRow>> EntitiesOfKindsAsync(IReadOnlyCollection<Guid> streams, IReadOnlyCollection<string> kinds, CancellationToken ct) =>
        Many(D1Queries.WebEntitiesOfKindsStatement(db, Json(streams), Json(kinds)));

    public Task<SyncEntityRow?> EntityAsync(IReadOnlyCollection<Guid> streams, string kind, string key, bool includeMoved, CancellationToken ct) =>
        One(includeMoved ? D1Queries.WebEntityByKeyWithMovedStatement(db, Json(streams), kind, key) : D1Queries.WebEntityByKeyStatement(db, Json(streams), kind, key));

    public Task<List<SyncEntityRow>> SearchAsync(IReadOnlyCollection<Guid> streams, string query, CancellationToken ct) =>
        Many(D1Queries.WebSearchStatement(db, Json(streams), query));

    public Task<List<SyncEntityRow>> TasksByKeysAsync(IReadOnlyCollection<Guid> streams, string[] keys, CancellationToken ct) =>
        Many(D1Queries.WebTasksByKeysStatement(db, Json(streams), Json(keys)));

    public Task<List<SyncEntityRow>> TasksInContainerAsync(IReadOnlyCollection<Guid> streams, string containerKey, CancellationToken ct) =>
        Many(D1Queries.WebTasksInContainerStatement(db, Json(streams), containerKey));

    public Task<List<SyncEntityRow>> TasksBetweenAsync(IReadOnlyCollection<Guid> streams, string first, string last, string[]? orKeys, CancellationToken ct) =>
        Many(orKeys is null ? D1Queries.WebTasksBetweenStatement(db, Json(streams), first, last) : D1Queries.WebTasksBetweenOrKeysStatement(db, Json(streams), first, last, Json(orKeys)));

    public Task<List<SyncEntityRow>> AssigneeRowsAsync(Guid spaceId, string[] taskKeys, CancellationToken ct) =>
        Many(D1Queries.WebAssigneeRowsStatement(db, spaceId, Json(taskKeys)));

    public async Task<List<SpaceMember>> MembersAsync(IReadOnlyCollection<Guid> spaceIds, CancellationToken ct) =>
        [.. (await D1Queries.MembersOfSpacesStatement(db, Json(spaceIds)).AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1).Select(ToMember)];

    internal static SpaceMember ToMember(SpaceMemberD1 row) => new()
    {
        SpaceId = Guid.Parse(row.SpaceId), MemberId = Guid.Parse(row.MemberId), MemberKind = (short)row.MemberKind,
        AccountId = row.AccountId is null ? null : Guid.Parse(row.AccountId), Role = (short)row.Role, DisplayName = row.DisplayName,
        JoinedAt = D1Convert.At(row.JoinedAt), InvitedByMemberId = row.InvitedByMemberId is null ? null : Guid.Parse(row.InvitedByMemberId),
        RemovedAt = D1Convert.At(row.RemovedAt), AllowedContainers = row.AllowedContainers, GitHubLogin = row.GitHubLogin,
    };

    public Task<List<SyncEntityRow>> DiaryRowsAsync(Guid stream, string taskKey, CancellationToken ct) => Many(D1Queries.WebDiaryRowsStatement(db, stream, taskKey));

    public Task<List<SyncEntityRow>> SubtaskRowsAsync(Guid stream, string taskKey, CancellationToken ct) => Many(D1Queries.WebSubtaskRowsStatement(db, stream, taskKey));

    public Task<List<SyncEntityRow>> DiaryBetweenAsync(Guid stream, string author, string from, string before, CancellationToken ct) =>
        Many(D1Queries.WebDiaryBetweenStatement(db, stream, author, from, before));

    public Task<List<SyncEntityRow>> OccurrencesInSeriesAsync(Guid stream, string seriesId, CancellationToken ct) => Many(D1Queries.WebOccurrencesInSeriesStatement(db, stream, seriesId));

    public Task<SyncEntityRow?> DayPlanAsync(Guid account, string profile, string day, CancellationToken ct) => One(D1Queries.WebDayPlanStatement(db, account, profile, day));

    public Task<List<SyncEntityRow>> DayPlanItemsAsync(Guid account, string planKey, CancellationToken ct) => Many(D1Queries.WebDayPlanItemsStatement(db, account, planKey));

    public Task<SyncEntityRow?> ConfirmedWeekAsync(Guid account, string profile, string earliest, string day, CancellationToken ct) =>
        One(D1Queries.WebConfirmedWeekStatement(db, account, profile, earliest, day));

    public Task<List<SyncEntityRow>> WeekAssignmentsAsync(Guid account, string weekKey, string? placementDay, CancellationToken ct) =>
        Many(placementDay is null ? D1Queries.WebWeekAssignmentsStatement(db, account, weekKey) : D1Queries.WebWeekAssignmentsOnDayStatement(db, account, weekKey, placementDay));

    public Task<List<SyncEntityRow>> DelegationRowsAsync(Guid stream, string taskKey, CancellationToken ct) => Many(D1Queries.WebDelegationRowsStatement(db, stream, taskKey));

    public Task<List<SyncEntityRow>> AttachmentsOwnedByAsync(Guid stream, string ownerKey, CancellationToken ct) => Many(D1Queries.WebAttachmentsOwnedByStatement(db, stream, ownerKey));
}
