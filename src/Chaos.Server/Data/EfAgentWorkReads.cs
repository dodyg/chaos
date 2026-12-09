using Chaos.Server.Ports;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Data;

/// <summary>EF Core / PostgreSQL adapter for <see cref="IAgentWorkReads"/>: the jsonb queries of the agent work tools, unchanged.</summary>
public sealed class EfAgentWorkReads(ChaosDbContext db) : IAgentWorkReads
{
    public Task<AgentRow?> ReadAgentAsync(Guid agentId, CancellationToken ct) =>
        db.Agents.AsNoTracking().SingleOrDefaultAsync(a => a.Id == agentId, ct);

    public Task<List<SpaceMember>> LiveAgentMembersAsync(Guid agentId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking()
            .Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt == null).ToListAsync(ct);

    public async Task<SyncEntityRow?> LiveSpaceAsync(Guid spaceId, CancellationToken ct)
    {
        var space = await db.SyncEntities.AsNoTracking().FirstOrDefaultAsync(e => e.AccountId == spaceId && e.Kind == "space" && e.PurgedAt == null, ct);
        return space is null || !await db.SyncStreams.AsNoTracking().AnyAsync(s => s.Id == spaceId && s.DeletedAt == null, ct) ? null : space;
    }

    public Task<List<SyncEntityRow>> ContainersAsync(Guid spaceId, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking()
            .Where(e => e.AccountId == spaceId && e.Kind == "container" && e.PurgedAt == null && e.MovedTo == null).ToListAsync(ct);

    public Task<List<SyncEntityRow>> TasksByKeyAsync(Guid[] streams, string taskKey, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking()
            .Where(e => streams.Contains(e.AccountId) && e.Kind == "task" && e.EntityKey == taskKey && e.PurgedAt == null && e.MovedTo == null)
            .Take(2).ToListAsync(ct);

    public async Task<bool> TaskCreatedByAsync(Guid streamId, string taskKey, Guid agentId, CancellationToken ct) =>
        await db.SyncChanges.FromSqlInterpolated($"""
            SELECT * FROM "SyncChanges" WHERE "StreamId" = {streamId} AND "Kind" = 'task' AND "EntityKey" = {taskKey}
              AND "ActorId" = {agentId} AND "Groups" -> 'create' IS NOT NULL
            """).AsNoTracking().AnyAsync(ct);

    public Task<List<SyncEntityRow>> TasksInListsAsync(Guid streamId, string[] lists, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {streamId} AND "Kind" = 'task' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'place' -> 'values' ->> 'ContainerId' = ANY({lists})
            """).AsNoTracking().ToListAsync(ct);

    public Task<List<SyncEntityRow>> ChildrenOfTaskAsync(Guid streamId, string kind, string taskKey, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {streamId} AND "Kind" = {kind} AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'TaskId' = {taskKey}
            """).AsNoTracking().ToListAsync(ct);

    public Task<List<SyncEntityRow>> EntitiesOfKindAsync(Guid streamId, string kind, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking()
            .Where(e => e.AccountId == streamId && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null).ToListAsync(ct);
}
