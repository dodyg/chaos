using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Chaos.Server.Data;

/// <summary>Presence events go to the in-process broadcaster (and from there to the account's event streams).</summary>
public sealed class BroadcasterPresencePublisher(SyncBroadcaster broadcaster) : IPresencePublisher
{
    public void PublishPresence(Guid accountId, string payload) => broadcaster.PublishPresence(accountId, payload);
}

public sealed class EfPresenceAudience(ChaosDbContext db) : IPresenceAudience
{
    public async Task<IReadOnlyList<Guid>> AudienceAsync(Guid spaceId, CancellationToken ct) =>
        await db.SpaceMembers.AsNoTracking()
            .Where(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt == null)
            .Where(m => m.AccountId != null).Select(m => m.AccountId!.Value).ToListAsync(ct);
}

public sealed class EfSpacePurgeStore(ChaosDbContext db) : ISpacePurgeStore
{
    public Task<List<Guid>> DueSpacesAsync(DateTimeOffset now, CancellationToken ct) =>
        db.SyncStreams.Where(s => s.Kind == SyncStream.SpaceKind && s.DeletedAt != null && s.PurgeAfter != null && s.PurgeAfter <= now)
            .Select(s => s.Id).ToListAsync(ct);

    public Task<List<Guid>> ObjectsOfAsync(Guid[] streams, CancellationToken ct) =>
        db.Blobs.AsNoTracking().Where(b => streams.Contains(b.StreamId)).Select(b => b.ObjectId).Distinct().ToListAsync(ct);

    public async Task<List<PurgedUpload>> UploadsOfAsync(Guid[] streams, CancellationToken ct) =>
        (await db.BlobUploads.AsNoTracking().Where(u => streams.Contains(u.StreamId))
            .Select(u => new { u.AccountId, u.StreamId, u.Sha256 }).ToListAsync(ct))
        .Select(u => new PurgedUpload(u.AccountId, u.StreamId, u.Sha256)).ToList();

    public Task<int> DeleteStreamsAsync(Guid[] streams, CancellationToken ct) =>
        db.SyncStreams.Where(s => streams.Contains(s.Id)).ExecuteDeleteAsync(ct);
}

public sealed class EfCalendarCacheStore(ChaosDbContext db) : ICalendarCacheStore
{
    public Task<T> RunAsync<T>(Func<ICalendarCacheSession, Task<T>> work, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            return await work(new EfCalendarCacheSession(db, transaction));
        });
    }
}

public sealed class EfCalendarCacheSession(ChaosDbContext db, IDbContextTransaction transaction) : ICalendarCacheSession
{
    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) =>
        db.Accounts.FromSqlInterpolated($"""SELECT * FROM "Accounts" WHERE "Id" = {accountId} FOR UPDATE""").SingleOrDefaultAsync(ct);

    public Task<SyncEntityRow?> FindSourceAsync(Guid accountId, string sourceId, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().SingleOrDefaultAsync(e => e.AccountId == accountId
            && e.Kind == "calendar_source" && e.EntityKey == sourceId && e.PurgedAt == null, ct);

    public async Task UpsertCacheAsync(Guid accountId, string sourceId, string json, DateTimeOffset now, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SyncEntities" ("StreamId", "Kind", "EntityKey", "Groups", "LastSeq", "UpdatedAt")
            VALUES ({accountId}, 'calendar_cache', {sourceId}, CAST({json} AS jsonb), 0, {now})
            ON CONFLICT ("StreamId", "Kind", "EntityKey") DO UPDATE
            SET "Groups" = EXCLUDED."Groups", "UpdatedAt" = EXCLUDED."UpdatedAt"
            WHERE ("SyncEntities"."Groups" ->> 'FetchedAt')::timestamptz <= (EXCLUDED."Groups" ->> 'FetchedAt')::timestamptz
            """, ct);

    public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
}
