using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Realtime;
using Chaos.Cloudflare.Web;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

internal static class D1AgentConvert
{
    public static AgentRow ToAgent(AgentRowD1 row) => new()
    {
        Id = Guid.Parse(row.Id), OwnerAccountId = Guid.Parse(row.OwnerAccountId), Name = row.Name, CreatedAt = D1Convert.At(row.CreatedAt), PausedAt = D1Convert.At(row.PausedAt),
        RemovedAt = D1Convert.At(row.RemovedAt), ClientId = row.ClientId, RateWindowStart = D1Convert.At(row.RateWindowStart), AddsInWindow = (int)row.AddsInWindow, ClaimsInWindow = (int)row.ClaimsInWindow,
    };

    public static string Json(IEnumerable<Guid> ids) => JsonSerializer.Serialize(ids.Select(id => id.ToString("D")).ToArray(), WorkerJsonContext.Default.StringArray);

    public static string Json(IEnumerable<string> keys) => JsonSerializer.Serialize(keys.ToArray(), WorkerJsonContext.Default.StringArray);
}

/// <summary>
/// <see cref="IAgentStore"/> on D1, over the space unit of work: agents and members change in memory and commit in the unit's one guarded batch. The
/// ambient session is the unit itself, so a member removed by the space service and the agent's own rows go out together.
/// </summary>
internal sealed class D1AgentStore(D1SpaceUnit unit) : IAgentStore
{
    private const int Attempts = 8;

    public IAgentSession Ambient { get; } = new D1AgentUnit(unit);

    public async Task<T> RunAsync<T>(Func<IAgentSession, Task<T>> work, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            unit.Begin();
            try
            {
                return await work(Ambient);
            }
            catch (D1CommitConflictException) when (attempt < Attempts)
            {
                await Task.Yield();
            }
            catch (D1CommitConflictException)
            {
                throw new PushBusyException();
            }
        }
    }
}

/// <summary><see cref="IAgentSession"/> on D1, delegating what the space unit already tracks to it.</summary>
internal sealed class D1AgentUnit(D1SpaceUnit unit) : IAgentSession
{
    private CfD1Database Db => unit.Database;

    private async Task<List<SpaceMember>> Members(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1).Select(D1WebReadStore.ToMember).Select(unit.AdoptMember)];

    private async Task<List<AgentRow>> Agents(CfD1PreparedStatement statement, bool track) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.AgentRowD1).Select(D1AgentConvert.ToAgent).Select(agent => track ? unit.AdoptAgent(agent) : agent)];

    private async Task<List<SyncEntityRow>> Rows(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SyncEntityRowD1).Select(D1WebReadStore.ToRow)];

    private static async Task<long> Count(CfD1PreparedStatement statement) =>
        (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.ValueRow) is { Count: > 0 } rows ? rows[0].Value : 0;

    private static async Task<List<Guid>> IdList(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];

    private static async Task<string?> Text(CfD1PreparedStatement statement) =>
        (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.TextRow) is { Count: > 0 } rows ? rows[0].Value : null;

    // ---- ISyncStreamStore
    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) => unit.FindEntityAsync(stream, kind, key, ct);
    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => unit.StreamAsync(id, ct);
    public void AddEntity(SyncEntityRow row) => unit.AddEntity(row);
    public void AddChange(SyncChangeRow row) => unit.AddChange(row);
    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) => unit.LiveRowsAsync(stream, kind, keySuffix, ct);
    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => unit.DeviceBelongsToAsync(deviceId, accountId, ct);
    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => unit.IsLiveEditorAsync(spaceId, memberId, ct);

    // ---- IMembershipStore
    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) => new D1WebReadStore(Db).MembershipVersionAsync(accountId, ct);
    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) => new D1WebReadStore(Db).MemberRolesAsync(accountId, ct);

    // ---- accounts and agents
    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => unit.LockAccountAsync(accountId, ct);

    public async Task<int> CountOwnedAgentsAsync(Guid accountId, CancellationToken ct) => (int)await Count(D1Queries.AgentCountOwnedStatement(Db, accountId));

    public void AddAgent(AgentRow agent) => unit.AddAgent(agent);

    public void AddAudit(AuditEvent audit) => unit.AddAudit(audit);

    public void AddMember(SpaceMember member) => unit.AddMember(member);

    public async Task<List<AgentRow>> OwnedAgentsAsync(Guid accountId, CancellationToken ct) => await Agents(D1Queries.AgentsOwnedStatement(Db, accountId), track: false);

    public async Task<List<AgentRow>> OwnedAgentsTrackedAsync(Guid accountId, CancellationToken ct) => await Agents(D1Queries.AgentsOwnedStatement(Db, accountId), track: true);

    public async Task<List<AgentRow>> AgentsOfAccountsAsync(Guid[] accounts, CancellationToken ct) => await Agents(D1Queries.AgentsOfAccountsStatement(Db, D1AgentConvert.Json(accounts)), track: false);

    public async Task<AgentRow?> FindLiveAgentAsync(Guid agentId, CancellationToken ct) => (await Agents(D1Queries.AgentLiveStatement(Db, agentId), track: true)).FirstOrDefault();

    public async Task<AgentRow?> FindAgentAsync(Guid agentId, CancellationToken ct) => (await Agents(D1Queries.FindAgentByIdStatement(Db, agentId), track: true)).FirstOrDefault();

    public async Task<AgentRow?> ReadAgentAsync(Guid agentId, CancellationToken ct) => (await Agents(D1Queries.FindAgentByIdStatement(Db, agentId), track: false)).FirstOrDefault();

    public async Task<AgentRow?> LockAgentAsync(Guid agentId, CancellationToken ct) => (await Agents(D1Queries.FindAgentByIdStatement(Db, agentId), track: true)).FirstOrDefault();

    public async Task<string?> AgentNameAsync(Guid agentId, CancellationToken ct) => await Text(D1Queries.AgentNameStatement(Db, agentId));

    // ---- memberships
    public async Task<List<SpaceMember>> LiveAgentMembershipsAsync(Guid[] agentIds, CancellationToken ct) => await Members(D1Queries.AgentLiveMembershipsStatement(Db, D1AgentConvert.Json(agentIds)));

    public async Task<List<SpaceMember>> AgentMemberRowsAsync(Guid spaceId, Guid[] agentIds, CancellationToken ct) => await Members(D1Queries.AgentMemberRowsStatement(Db, spaceId, D1AgentConvert.Json(agentIds)));

    public async Task<List<SpaceMember>> LiveAgentMembershipsTrackedAsync(Guid agentId, CancellationToken ct) => await Members(D1Queries.AgentLiveMembershipsOfStatement(Db, agentId));

    public async Task<List<Guid>> LiveAgentSpacesAsync(Guid agentId, CancellationToken ct) => await IdList(D1Queries.AgentLiveSpaceIdsStatement(Db, agentId));

    public async Task<List<Guid>> AgentSpacesEverAsync(Guid agentId, CancellationToken ct) => await IdList(D1Queries.AgentSpaceIdsEverStatement(Db, agentId));

    public async Task<bool> IsLiveSpaceAsync(Guid spaceId, CancellationToken ct) => await Count(D1Queries.AgentSpaceLiveStatement(Db, spaceId)) != 0;

    public async Task<bool> IsLiveStreamAsync(Guid streamId, CancellationToken ct) => await Count(D1Queries.AgentStreamLiveStatement(Db, streamId)) != 0;

    public async Task LockStreamAsync(Guid streamId, CancellationToken ct) => await unit.FindStreamAsync(streamId, ct);

    public async Task<SyncStream?> LockLiveStreamAsync(Guid streamId, CancellationToken ct) =>
        await unit.FindStreamAsync(streamId, ct) is { DeletedAt: null } stream ? stream : null;

    public Task LockMembersAsync(Guid spaceId, CancellationToken ct) => unit.LockMembersAsync(spaceId, ct);

    public async Task<SpaceMember?> FindLivePersonAsync(Guid accountId, Guid spaceId, CancellationToken ct) =>
        (await Members(D1Queries.AgentLivePersonStatement(Db, spaceId, accountId))).FirstOrDefault();

    public async Task<SpaceMember?> FindMemberRowAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        (await Members(D1Queries.AgentMemberRowStatement(Db, spaceId, memberId))).FirstOrDefault();

    public async Task<SpaceMember?> FindLiveMemberOfKindAsync(Guid spaceId, Guid memberId, short kind, CancellationToken ct) =>
        (await Members(D1Queries.AgentLiveMemberOfKindStatement(Db, spaceId, memberId, kind))).FirstOrDefault();

    public async Task<bool> IsLiveMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) => await Count(D1Queries.AgentIsLiveMemberStatement(Db, spaceId, memberId)) != 0;

    public async Task<int> CountLiveAgentMembersAsync(Guid spaceId, CancellationToken ct) => (int)await Count(D1Queries.AgentCountLiveMembersStatement(Db, spaceId));

    public async Task<List<(string DisplayName, Guid AccountId)>> SpacePeopleAsync(Guid spaceId, CancellationToken ct) =>
        [.. (await D1Queries.AgentSpacePeopleStatement(Db, spaceId).AllAsync()).DeserializeResults(D1JsonContext.Default.PersonNameRow).Select(row => (row.DisplayName, Guid.Parse(row.AccountId)))];

    public async Task<int> CountLiveContainersAsync(Guid spaceId, string[] keys, CancellationToken ct) =>
        (int)await Count(D1Queries.AgentCountLiveContainersStatement(Db, spaceId, D1AgentConvert.Json(keys)));

    public Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) => unit.SpaceGroupsAsync(spaceId, ct);

    // ---- tasks and claims
    public async Task<List<Guid>> TaskStreamsAsync(IReadOnlyList<Guid> candidates, string taskId, CancellationToken ct) =>
        candidates.Count == 0 ? [] : await IdList(D1Queries.AgentTaskStreamsStatement(Db, D1AgentConvert.Json(candidates), taskId));

    public async Task<bool> TaskInAnySpaceAsync(string taskId, CancellationToken ct) => await Count(D1Queries.AgentTaskInAnySpaceStatement(Db, taskId)) != 0;

    public async Task<List<string>> ClaimedTasksAsync(Guid streamId, string actor, CancellationToken ct) =>
        [.. (await D1Queries.AgentClaimedTasksStatement(Db, streamId, actor).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => row.Id)];

    public async Task<List<ExpiredClaim>> ClaimedTaskCandidatesAsync(CancellationToken ct) =>
        [.. (await D1Queries.AgentClaimCandidatesStatement(Db).AllAsync()).DeserializeResults(D1JsonContext.Default.ClaimCandidateRow).Select(row => new ExpiredClaim(Guid.Parse(row.StreamId), row.EntityKey, row.Until))];

    public async Task<bool> StateBasedOnAsync(Guid streamId, string stateKey, long status, CancellationToken ct) =>
        await Count(D1Queries.AgentStateBasedOnStatement(Db, streamId, stateKey, status.ToString(System.Globalization.CultureInfo.InvariantCulture))) != 0;

    public async Task<SyncEntityRow?> ActiveIssueLinkAsync(Guid streamId, string taskId, CancellationToken ct) =>
        (await Rows(D1Queries.AgentIssueLinkStatement(Db, streamId, taskId))).FirstOrDefault();

    public async Task<string?> MemberNameAsync(Guid streamId, Guid memberId, CancellationToken ct) => await Text(D1Queries.AgentMemberNameStatement(Db, streamId, memberId));

    public async Task<Guid> ProfileIdAsync(Guid accountId, CancellationToken ct) => (await IdList(D1Queries.AgentProfileIdStatement(Db, accountId))).First();

    public async Task<List<SyncChangeRow>> AgentChangesAsync(Guid spaceId, Guid agentId, DateTimeOffset since, CancellationToken ct) =>
        [.. (await D1Queries.AgentChangesStatement(Db, spaceId, agentId, D1Convert.Ms(since)).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncChangeRowD1).Select(D1SyncReadStore.ToChange)];

    public async Task<bool> ChangeBeforeExistsAsync(Guid spaceId, string kind, string key, long seq, CancellationToken ct) =>
        await Count(D1Queries.AgentChangeBeforeStatement(Db, spaceId, kind, key, seq)) != 0;

    public async Task<bool> ChangeAfterExistsAsync(Guid spaceId, string kind, string key, long seq, CancellationToken ct) =>
        await Count(D1Queries.AgentChangeAfterStatement(Db, spaceId, kind, key, seq)) != 0;

    public Task SaveAsync(CancellationToken ct) => unit.SaveAsync(ct);

    public Task CommitAsync(CancellationToken ct) => unit.CommitAsync(ct);
}

/// <summary><see cref="IAgentWorkReads"/> on D1: plain reads of the work tools.</summary>
internal sealed class D1AgentWorkReads(CfD1Database db) : IAgentWorkReads
{
    private static async Task<List<SyncEntityRow>> Rows(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SyncEntityRowD1).Select(D1WebReadStore.ToRow)];

    public async Task<AgentRow?> ReadAgentAsync(Guid agentId, CancellationToken ct) =>
        (await D1Queries.FindAgentByIdStatement(db, agentId).AllAsync()).DeserializeResults(D1JsonContext.Default.AgentRowD1) is { Count: > 0 } rows ? D1AgentConvert.ToAgent(rows[0]) : null;

    public async Task<List<SpaceMember>> LiveAgentMembersAsync(Guid agentId, CancellationToken ct) =>
        [.. (await D1Queries.WorkLiveAgentMembersStatement(db, agentId).AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1).Select(D1WebReadStore.ToMember)];

    public async Task<SyncEntityRow?> LiveSpaceAsync(Guid spaceId, CancellationToken ct) => (await Rows(D1Queries.WorkLiveSpaceStatement(db, spaceId))).FirstOrDefault();

    public async Task<List<SyncEntityRow>> ContainersAsync(Guid spaceId, CancellationToken ct) => await Rows(D1Queries.WorkContainersStatement(db, spaceId));

    public async Task<List<SyncEntityRow>> TasksByKeyAsync(Guid[] streams, string taskKey, CancellationToken ct) =>
        await Rows(D1Queries.WorkTasksByKeyStatement(db, D1AgentConvert.Json(streams), taskKey));

    public async Task<bool> TaskCreatedByAsync(Guid streamId, string taskKey, Guid agentId, CancellationToken ct) =>
        (await D1Queries.WorkTaskCreatedByStatement(db, streamId, taskKey, agentId).AllAsync()).DeserializeResults(D1JsonContext.Default.ValueRow) is { Count: > 0 } rows && rows[0].Value != 0;

    public async Task<List<SyncEntityRow>> TasksInListsAsync(Guid streamId, string[] lists, CancellationToken ct) =>
        await Rows(D1Queries.WorkTasksInListsStatement(db, streamId, D1AgentConvert.Json(lists)));

    public async Task<List<SyncEntityRow>> ChildrenOfTaskAsync(Guid streamId, string kind, string taskKey, CancellationToken ct) =>
        await Rows(D1Queries.WorkChildrenOfTaskStatement(db, streamId, kind, taskKey));

    public async Task<List<SyncEntityRow>> EntitiesOfKindAsync(Guid streamId, string kind, CancellationToken ct) => await Rows(D1Queries.WorkEntitiesOfKindStatement(db, streamId, kind));
}

/// <summary>An agent's writes: the merge path of a push under the agent's identity (PLAN3 12.3), with the hubs told after the commit.</summary>
internal sealed class D1AgentPush(CfEnv env, CfD1Database db) : IAgentPush
{
    private const int LatestClientSchema = 99;

    public Task<(PushOutcome? Outcome, string? Refusal)> PushAsAgentAsync(Guid agentId, IReadOnlyList<IncomingChange> incoming, CancellationToken ct) =>
        new SyncPushEngine(new D1SyncPushStore(db), new HubNotifier(env, db), TimeProvider.System, Sync.SyncPushEndpoints.Options, Sync.SyncPushEndpoints.Kinds, WebReadEndpoints.Memberships)
            .PushCoreAsync(Guid.Empty, Guid.Empty, LatestClientSchema, SyncProtocol.Version2, agentId, (_, _) => Task.FromResult(new PreparedPush(incoming)), ct);
}
