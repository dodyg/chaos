using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Chaos.Server.Data;

/// <summary>EF Core / PostgreSQL adapter for <see cref="IAttachmentStore"/>.</summary>
public sealed class EfAttachmentStore(ChaosDbContext db) : IAttachmentStore
{
    public async Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) =>
        await db.AttachmentBlobBindings.FindAsync([stream, attachmentId], ct);

    public void RemoveBinding(AttachmentBlobBinding binding) => db.AttachmentBlobBindings.Remove(binding);

    public void AddBinding(AttachmentBlobBinding binding) => db.AttachmentBlobBindings.Add(binding);

    public async Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) => await db.Blobs.FindAsync([stream, sha256], ct);

    public void AddBlob(BlobRow blob) => db.Blobs.Add(blob);
}

/// <summary>Publishes a stream's head to this instance's devices and to other instances through LISTEN/NOTIFY.</summary>
public sealed class EfStreamNotifier(ChaosDbContext db, SyncBroadcaster broadcaster) : IStreamNotifier
{
    public Task NotifyAsync(Guid streamId, CancellationToken ct) => StreamNotifications.NotifyAsync(db, broadcaster, streamId, ct);
}

/// <summary>One transaction per push, with the context's retry strategy; <see cref="EfSyncPushSession"/> is the unit of work.</summary>
public sealed class EfSyncPushStore(ChaosDbContext db) : ISyncPushStore
{
    public Task<T> RunAsync<T>(Func<ISyncPushSession, Task<T>> work, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            return await work(new EfSyncPushSession(db, transaction));
        });
    }
}

public sealed class EfSyncPushSession(ChaosDbContext db, IDbContextTransaction transaction) : ISyncPushSession
{
    private readonly EfSyncStreamStore _streams = new(db);
    private readonly EfAttachmentStore _attachments = new(db);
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

    // ---- IAttachmentStore
    public Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) => _attachments.FindBindingAsync(stream, attachmentId, ct);
    public void RemoveBinding(AttachmentBlobBinding binding) => _attachments.RemoveBinding(binding);
    public void AddBinding(AttachmentBlobBinding binding) => _attachments.AddBinding(binding);
    public Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) => _attachments.FindBlobAsync(stream, sha256, ct);
    public void AddBlob(BlobRow blob) => _attachments.AddBlob(blob);

    // ---- ISyncPushSession
    public Task<AgentRow?> LockAgentAsync(Guid agentId, CancellationToken ct) =>
        db.Agents.FromSqlInterpolated($"""SELECT * FROM "Agents" WHERE "Id" = {agentId} FOR UPDATE""").SingleOrDefaultAsync(ct);

    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) =>
        db.Accounts.FromSqlInterpolated($"""SELECT * FROM "Accounts" WHERE "Id" = {accountId} FOR UPDATE""").FirstOrDefaultAsync(ct);

    public async Task<Guid[]> AgentSpacesAsync(Guid agentId, CancellationToken ct) =>
        [.. await db.SpaceMembers.AsNoTracking().Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt == null)
            .Select(m => m.SpaceId).Distinct().ToListAsync(ct)];

    public Task<Dictionary<Guid, SyncStream>> LockStreamsAsync(Guid[] ids, CancellationToken ct) =>
        db.SyncStreams.FromSqlInterpolated($"""SELECT * FROM "SyncStreams" WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR UPDATE""")
            .ToDictionaryAsync(s => s.Id, ct);

    public Task<Guid?> LoggedStreamAsync(Guid[] streams, Guid changeId, CancellationToken ct) =>
        db.SyncChanges.AsNoTracking().Where(row => streams.Contains(row.AccountId) && row.ChangeId == changeId)
            .Select(row => (Guid?)row.AccountId).FirstOrDefaultAsync(ct);

    public Task<bool> ChangeLoggedAsync(Guid stream, Guid changeId, CancellationToken ct) =>
        db.SyncChanges.AsNoTracking().AnyAsync(c => c.AccountId == stream && c.ChangeId == changeId, ct);

    public async Task<List<Guid>> EntityStreamsAsync(Guid[] readable, string kind, string key, CancellationToken ct)
    {
        var found = await db.SyncEntities.AsNoTracking()
            .Where(e => readable.Contains(e.AccountId) && e.Kind == kind && e.EntityKey == key && e.PurgedAt == null && e.MovedTo == null)
            .Select(e => e.AccountId).Distinct().ToListAsync(ct);
        found.AddRange(db.SyncEntities.Local
            .Where(e => readable.Contains(e.AccountId) && e.Kind == kind && e.EntityKey == key && e.PurgedAt == null && e.MovedTo == null)
            .Select(e => e.AccountId));
        return found.Distinct().ToList();
    }

    public Task<List<Guid>> SpaceStreamsHoldingAsync(string kind, string key, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking()
            .Where(e => e.Kind == kind && e.EntityKey == key && e.PurgedAt == null && e.MovedTo == null
                && db.SyncStreams.Any(s => s.Id == e.AccountId && s.Kind == SyncStream.SpaceKind))
            .Select(e => e.AccountId).Distinct().ToListAsync(ct);

    public Task<bool> SpaceStreamLiveAsync(Guid spaceId, CancellationToken ct) =>
        db.SyncStreams.AsNoTracking().AnyAsync(s => s.Id == spaceId && s.Kind == SyncStream.SpaceKind && s.DeletedAt == null, ct);

    public Task<bool> IsLiveRecipientAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        db.SpaceMembers.AnyAsync(m => m.SpaceId == spaceId && m.MemberId == memberId && m.RemovedAt == null
            && ((m.MemberKind == SpaceMember.PersonKind && (m.Role == SpaceMember.OwnerRole || m.Role == SpaceMember.EditorRole))
                || (m.MemberKind == SpaceMember.AgentKind && m.Role == SpaceMember.AgentRole)), ct);

    public Task<bool> IsLiveAgentAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        db.SpaceMembers.AnyAsync(m => m.SpaceId == spaceId && m.MemberId == memberId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt == null, ct);

    public Task<string?> AllowedContainersAsync(Guid spaceId, Guid agentId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(m => m.SpaceId == spaceId && m.MemberId == agentId && m.RemovedAt == null)
            .Select(m => m.AllowedContainers).FirstOrDefaultAsync(ct);

    public Task<string?> StoredGroupsAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking()
            .Where(e => e.AccountId == stream && e.Kind == kind && e.EntityKey == key && e.PurgedAt == null && e.MovedTo == null)
            .Select(e => (string?)e.Groups).FirstOrDefaultAsync(ct);

    public Task<List<string>> LiveGroupsAsync(Guid stream, string kind, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null)
            .Select(e => e.Groups).ToListAsync(ct);

    public Task<List<SyncEntityRow>> OccurrenceRowsAsync(Guid stream, string seriesId, CancellationToken ct) =>
        _read.OccurrencesInSeriesAsync(stream, seriesId, ct);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task CleanCalendarCacheAsync(Guid accountId, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "SyncEntities" cache
            WHERE cache."StreamId" = {accountId} AND cache."Kind" = 'calendar_cache'
              AND NOT EXISTS (SELECT 1 FROM "SyncEntities" source
                WHERE source."StreamId" = cache."StreamId" AND source."Kind" = 'calendar_source'
                  AND source."EntityKey" = cache."EntityKey" AND source."PurgedAt" IS NULL
                  AND source."Groups" -> 'deleted' -> 'values' ->> 'DeletedAtUtc' IS NULL
                  AND source."Groups" -> 'enabled' -> 'values' ->> 'Enabled' = '1')
            """, ct);

    public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
}

/// <summary>EF Core / PostgreSQL adapter for <see cref="ISyncReadStore"/>.</summary>
public sealed class EfSyncReadStore(ChaosDbContext db) : ISyncReadStore
{
    private readonly EfWebReadStore _membership = new(db);

    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) => _membership.MembershipVersionAsync(accountId, ct);

    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) => _membership.MemberRolesAsync(accountId, ct);

    public Task<long> PrunedThroughAsync(Guid stream, CancellationToken ct) =>
        db.SyncStreams.AsNoTracking().Where(s => s.Id == stream).Select(s => s.ChangesPrunedThroughSeq).FirstAsync(ct);

    public Task<List<SyncChangeRow>> ChangesAfterAsync(Guid stream, long after, int take, CancellationToken ct) =>
        db.SyncChanges.AsNoTracking().Where(c => c.AccountId == stream && c.Seq > after).OrderBy(c => c.Seq).Take(take).ToListAsync(ct);

    public Task<long> NextSeqAsync(Guid stream, CancellationToken ct) =>
        db.SyncStreams.AsNoTracking().Where(s => s.Id == stream).Select(s => s.NextSeq).FirstAsync(ct);

    public Task<List<SyncEntityRow>> SnapshotRowsAsync(Guid stream, string kind, string? afterKey, int take, CancellationToken ct)
    {
        var query = db.SyncEntities.AsNoTracking().Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null);
        if (!string.IsNullOrEmpty(afterKey))
        {
            query = query.Where(e => e.EntityKey.CompareTo(afterKey) > 0);
        }

        return query.OrderBy(e => e.EntityKey).Take(take).ToListAsync(ct);
    }

    public Task<List<SyncStream>> LiveStreamsAsync(Guid[] ids, CancellationToken ct) =>
        db.SyncStreams.AsNoTracking().Where(s => ids.Contains(s.Id) && s.DeletedAt == null).ToListAsync(ct);

    public async Task<long> PruneChangesAsync(DateTimeOffset cutoff, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH gone AS (
                DELETE FROM "SyncChanges" WHERE "CreatedAt" < {cutoff} RETURNING "StreamId", "Seq"
            ), top AS (
                SELECT "StreamId", max("Seq") AS "Seq" FROM gone GROUP BY "StreamId"
            )
            UPDATE "SyncStreams" SET "ChangesPrunedThroughSeq" = GREATEST("ChangesPrunedThroughSeq", top."Seq")
            FROM top WHERE "SyncStreams"."Id" = top."StreamId"
            """, ct);
}
