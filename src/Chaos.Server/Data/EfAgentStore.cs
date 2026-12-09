using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Chaos.Server.Data;

/// <summary>EF Core / PostgreSQL adapter for <see cref="IAgentStore"/>: one transaction per unit, or the caller's own through <see cref="Ambient"/>.</summary>
public sealed class EfAgentStore(ChaosDbContext db) : IAgentStore
{
    public IAgentSession Ambient { get; } = new EfAgentSession(db, null);

    public Task<T> RunAsync<T>(Func<IAgentSession, Task<T>> work, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            return await work(new EfAgentSession(db, transaction));
        });
    }
}

public sealed class EfAgentSession(ChaosDbContext db, IDbContextTransaction? transaction) : IAgentSession
{
    private readonly EfSyncStreamStore _streams = new(db);
    private readonly EfWebReadStore _read = new(db);

    // ---- ISyncStreamStore
    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) => _streams.FindEntityAsync(stream, kind, key, ct);
    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => _streams.StreamAsync(id, ct);
    public void AddEntity(SyncEntityRow row) => _streams.AddEntity(row);
    public void AddChange(SyncChangeRow row) => _streams.AddChange(row);
    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) => _streams.LiveRowsAsync(stream, kind, keySuffix, ct);
    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => _streams.DeviceBelongsToAsync(deviceId, accountId, ct);
    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => _streams.IsLiveEditorAsync(spaceId, memberId, ct);

    // ---- IMembershipStore
    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) => _read.MembershipVersionAsync(accountId, ct);
    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) => _read.MemberRolesAsync(accountId, ct);

    // ---- accounts, agents
    public async Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) =>
        await db.Accounts.FromSqlInterpolated($"""SELECT * FROM "Accounts" WHERE "Id" = {accountId} FOR UPDATE""").SingleOrDefaultAsync(ct);

    public Task<int> CountOwnedAgentsAsync(Guid accountId, CancellationToken ct) =>
        db.Agents.CountAsync(a => a.OwnerAccountId == accountId && a.RemovedAt == null, ct);

    public void AddAgent(AgentRow agent) => db.Agents.Add(agent);

    public void AddAudit(AuditEvent audit) => db.AuditEvents.Add(audit);

    public void AddMember(SpaceMember member) => db.SpaceMembers.Add(member);

    public Task<List<AgentRow>> OwnedAgentsAsync(Guid accountId, CancellationToken ct) =>
        db.Agents.AsNoTracking().Where(a => a.OwnerAccountId == accountId && a.RemovedAt == null)
            .OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);

    public Task<List<AgentRow>> OwnedAgentsTrackedAsync(Guid accountId, CancellationToken ct) =>
        db.Agents.Where(a => a.OwnerAccountId == accountId && a.RemovedAt == null).ToListAsync(ct);

    public Task<List<AgentRow>> AgentsOfAccountsAsync(Guid[] accounts, CancellationToken ct) =>
        db.Agents.AsNoTracking().Where(a => a.RemovedAt == null && accounts.Contains(a.OwnerAccountId))
            .OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);

    public Task<AgentRow?> FindLiveAgentAsync(Guid agentId, CancellationToken ct) =>
        db.Agents.SingleOrDefaultAsync(a => a.Id == agentId && a.RemovedAt == null, ct);

    public Task<AgentRow?> FindAgentAsync(Guid agentId, CancellationToken ct) => db.Agents.SingleOrDefaultAsync(a => a.Id == agentId, ct);

    public Task<AgentRow?> ReadAgentAsync(Guid agentId, CancellationToken ct) =>
        db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.Id == agentId, ct);

    public async Task<AgentRow?> LockAgentAsync(Guid agentId, CancellationToken ct) =>
        await db.Agents.FromSqlInterpolated($"""SELECT * FROM "Agents" WHERE "Id" = {agentId} FOR UPDATE""").SingleOrDefaultAsync(ct);

    public Task<string?> AgentNameAsync(Guid agentId, CancellationToken ct) =>
        db.Agents.AsNoTracking().Where(a => a.Id == agentId).Select(a => (string?)a.Name).FirstOrDefaultAsync(ct);

    // ---- memberships
    public Task<List<SpaceMember>> LiveAgentMembershipsAsync(Guid[] agentIds, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(m => m.MemberKind == SpaceMember.AgentKind && m.RemovedAt == null && agentIds.Contains(m.MemberId)).ToListAsync(ct);

    public Task<List<SpaceMember>> AgentMemberRowsAsync(Guid spaceId, Guid[] agentIds, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.AgentKind && agentIds.Contains(m.MemberId)).ToListAsync(ct);

    public Task<List<SpaceMember>> LiveAgentMembershipsTrackedAsync(Guid agentId, CancellationToken ct) =>
        db.SpaceMembers.Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt == null).ToListAsync(ct);

    public Task<List<Guid>> LiveAgentSpacesAsync(Guid agentId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt == null)
            .Select(m => m.SpaceId).ToListAsync(ct);

    public Task<List<Guid>> AgentSpacesEverAsync(Guid agentId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind)
            .Select(m => m.SpaceId).Distinct().ToListAsync(ct);

    public Task<bool> IsLiveSpaceAsync(Guid spaceId, CancellationToken ct) =>
        db.SyncStreams.AsNoTracking().AnyAsync(s => s.Id == spaceId && s.Kind == SyncStream.SpaceKind && s.DeletedAt == null, ct);

    public Task<bool> IsLiveStreamAsync(Guid streamId, CancellationToken ct) =>
        db.SyncStreams.AsNoTracking().AnyAsync(s => s.Id == streamId && s.DeletedAt == null, ct);

    public async Task LockStreamAsync(Guid streamId, CancellationToken ct) =>
        await db.SyncStreams.FromSqlInterpolated($"""SELECT * FROM "SyncStreams" WHERE "Id" = {streamId} FOR UPDATE""").ToListAsync(ct);

    public async Task<SyncStream?> LockLiveStreamAsync(Guid streamId, CancellationToken ct) =>
        await db.SyncStreams.FromSqlInterpolated($"""SELECT * FROM "SyncStreams" WHERE "Id" = {streamId} AND "DeletedAt" IS NULL FOR UPDATE""")
            .SingleOrDefaultAsync(ct);

    public async Task LockMembersAsync(Guid spaceId, CancellationToken ct) =>
        await db.SpaceMembers.FromSqlInterpolated($"""
            SELECT * FROM "SpaceMembers" WHERE "SpaceId" = {spaceId} ORDER BY "MemberId" FOR UPDATE
            """).ToListAsync(ct);

    public Task<SpaceMember?> FindLivePersonAsync(Guid accountId, Guid spaceId, CancellationToken ct) =>
        db.SpaceMembers.SingleOrDefaultAsync(m => m.SpaceId == spaceId && m.AccountId == accountId
            && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt == null, ct);

    public Task<SpaceMember?> FindMemberRowAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        db.SpaceMembers.SingleOrDefaultAsync(m => m.SpaceId == spaceId && m.MemberId == memberId, ct);

    public Task<SpaceMember?> FindLiveMemberOfKindAsync(Guid spaceId, Guid memberId, short kind, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().SingleOrDefaultAsync(m => m.SpaceId == spaceId && m.MemberId == memberId
            && m.MemberKind == kind && m.RemovedAt == null, ct);

    public Task<bool> IsLiveMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().AnyAsync(m => m.SpaceId == spaceId && m.MemberId == memberId && m.RemovedAt == null, ct);

    public Task<int> CountLiveAgentMembersAsync(Guid spaceId, CancellationToken ct) =>
        db.SpaceMembers.CountAsync(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt == null, ct);

    public async Task<List<(string DisplayName, Guid AccountId)>> SpacePeopleAsync(Guid spaceId, CancellationToken ct)
    {
        var rows = await db.SpaceMembers.AsNoTracking()
            .Where(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt == null && m.AccountId != null)
            .Select(m => new { m.DisplayName, AccountId = m.AccountId!.Value }).ToListAsync(ct);
        return rows.Select(r => (r.DisplayName, r.AccountId)).ToList();
    }

    public Task<int> CountLiveContainersAsync(Guid spaceId, string[] keys, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().CountAsync(e => e.AccountId == spaceId && e.Kind == "container"
            && e.PurgedAt == null && e.MovedTo == null && keys.Contains(e.EntityKey), ct);

    public Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().Where(e => e.AccountId == spaceId && e.Kind == "space" && e.PurgedAt == null)
            .Select(e => (string?)e.Groups).FirstOrDefaultAsync(ct);

    // ---- tasks and claims
    public async Task<List<Guid>> TaskStreamsAsync(IReadOnlyList<Guid> candidates, string taskId, CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        return await db.SyncEntities.AsNoTracking()
            .Where(e => candidates.Contains(e.AccountId) && e.Kind == "task" && e.EntityKey == taskId && e.PurgedAt == null && e.MovedTo == null)
            .Select(e => e.AccountId).Distinct().ToListAsync(ct);
    }

    public Task<bool> TaskInAnySpaceAsync(string taskId, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().AnyAsync(e => e.Kind == "task" && e.EntityKey == taskId
            && e.PurgedAt == null && e.MovedTo == null && db.SyncStreams.Any(s => s.Id == e.AccountId && s.Kind == SyncStream.SpaceKind), ct);

    public Task<List<string>> ClaimedTasksAsync(Guid streamId, string actor, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {streamId} AND "Kind" = 'task' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'claim' -> 'values' ->> 'ClaimedById' = {actor}
            """).AsNoTracking().Select(e => e.EntityKey).ToListAsync(ct);

    public Task<List<ExpiredClaim>> ClaimedTaskCandidatesAsync(CancellationToken ct) =>
        db.Database.SqlQuery<ExpiredClaim>($"""
            SELECT e."StreamId" AS "StreamId", e."EntityKey" AS "EntityKey", e."Groups" -> 'claim' -> 'values' ->> 'ClaimExpiresAtUtc' AS "Until"
            FROM "SyncEntities" e WHERE e."Kind" = 'task' AND e."PurgedAt" IS NULL AND e."MovedTo" IS NULL
              AND e."Groups" -> 'claim' -> 'values' ->> 'ClaimedById' IS NOT NULL
              AND EXISTS (SELECT 1 FROM "SyncStreams" s WHERE s."Id" = e."StreamId" AND s."Kind" = 2 AND s."DeletedAt" IS NULL)
            """).ToListAsync(ct);

    public Task<bool> StateBasedOnAsync(Guid streamId, string stateKey, long status, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {streamId} AND "Kind" = 'space_state' AND "EntityKey" = {stateKey} AND "PurgedAt" IS NULL
              AND "Groups" -> 'base' -> 'values' ->> 'BaseStatus' = {status.ToString()}
            """).AnyAsync(ct);

    public Task<SyncEntityRow?> ActiveIssueLinkAsync(Guid streamId, string taskId, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {streamId} AND "Kind" = 'github_issue_link' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'state' -> 'values' ->> 'TaskId' = {taskId} AND "Groups" -> 'state' -> 'values' ->> 'State' = '0'
            """).AsNoTracking().FirstOrDefaultAsync(ct);

    public Task<string?> MemberNameAsync(Guid streamId, Guid memberId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(m => m.SpaceId == streamId && m.MemberId == memberId)
            .Select(m => (string?)m.DisplayName).FirstOrDefaultAsync(ct);

    public Task<Guid> ProfileIdAsync(Guid accountId, CancellationToken ct) =>
        db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.ProfileId!.Value).FirstAsync(ct);

    public Task<List<SyncChangeRow>> AgentChangesAsync(Guid spaceId, Guid agentId, DateTimeOffset since, CancellationToken ct) =>
        db.SyncChanges.AsNoTracking()
            .Where(c => c.AccountId == spaceId && c.ActorId == agentId && c.CreatedAt >= since && c.Op == "upsert")
            .OrderBy(c => c.Seq).ToListAsync(ct);

    public Task<bool> ChangeBeforeExistsAsync(Guid spaceId, string kind, string key, long seq, CancellationToken ct) =>
        db.SyncChanges.AsNoTracking().AnyAsync(c => c.AccountId == spaceId && c.Kind == kind && c.EntityKey == key && c.Seq < seq, ct);

    public Task<bool> ChangeAfterExistsAsync(Guid spaceId, string kind, string key, long seq, CancellationToken ct) =>
        db.SyncChanges.AsNoTracking().AnyAsync(c => c.AccountId == spaceId && c.Kind == kind && c.EntityKey == key && c.Seq > seq, ct);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public Task CommitAsync(CancellationToken ct) => transaction is null ? Task.CompletedTask : transaction.CommitAsync(ct);
}
