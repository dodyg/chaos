using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Chaos.Server.Data;

/// <summary>EF Core / PostgreSQL adapter for the blob metadata reads and single writes of <see cref="IBlobMeta"/>.</summary>
public class EfBlobMeta(ChaosDbContext db) : IBlobMeta
{
    protected ChaosDbContext Db { get; } = db;

    private readonly EfSyncStreamStore _streams = new(db);

    // ---- ISyncStreamStore
    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) => _streams.FindEntityAsync(stream, kind, key, ct);
    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => _streams.StreamAsync(id, ct);
    public void AddEntity(SyncEntityRow row) => _streams.AddEntity(row);
    public void AddChange(SyncChangeRow row) => _streams.AddChange(row);
    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) => _streams.LiveRowsAsync(stream, kind, keySuffix, ct);
    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => _streams.DeviceBelongsToAsync(deviceId, accountId, ct);
    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => _streams.IsLiveEditorAsync(spaceId, memberId, ct);

    public Task<BlobRow?> ReadBlobAsync(Guid stream, string sha256, CancellationToken ct) =>
        Db.Blobs.AsNoTracking().FirstOrDefaultAsync(b => b.StreamId == stream && b.Sha256 == sha256, ct);

    public Task<SpaceMember?> LiveSpaceMemberAsync(Guid accountId, Guid streamId, CancellationToken ct) =>
        Db.SpaceMembers.AsNoTracking().FirstOrDefaultAsync(m => m.SpaceId == streamId && m.AccountId == accountId
            && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt == null
            && Db.SyncStreams.Any(s => s.Id == streamId && s.Kind == SyncStream.SpaceKind && s.DeletedAt == null), ct);

    public Task<AttachmentBlobBinding?> FindCustodianBindingAsync(Guid stream, string attachmentId, Guid custodian, string sha256, CancellationToken ct) =>
        Db.AttachmentBlobBindings.AsNoTracking().FirstOrDefaultAsync(b => b.StreamId == stream
            && b.AttachmentId == attachmentId && b.CustodianAccountId == custodian && b.Sha256 == sha256, ct);

    public Task<BlobRow?> FindReadableBlobAsync(Guid accountId, Guid streamId, string sha256, CancellationToken ct) =>
        Db.Blobs.FromSqlInterpolated($"""
            SELECT b.* FROM "Blobs" b WHERE b."StreamId" = {streamId} AND b."Sha256" = {sha256}
              AND EXISTS (SELECT 1 FROM "SpaceMembers" member JOIN "SyncStreams" stream ON stream."Id" = member."SpaceId"
                WHERE member."SpaceId" = b."StreamId" AND member."AccountId" = {accountId}
                  AND member."MemberKind" = 1 AND member."RemovedAt" IS NULL AND stream."Kind" = 2 AND stream."DeletedAt" IS NULL)
              AND EXISTS (SELECT 1 FROM "SyncEntities" e WHERE e."StreamId" = b."StreamId" AND e."Kind" = 'attachment'
                AND e."PurgedAt" IS NULL AND e."MovedTo" IS NULL
                AND e."Groups" -> 'deleted' -> 'values' ->> 'DeletedAtUtc' IS NULL
                AND e."Groups" -> 'file' -> 'values' ->> 'Sha256' = b."Sha256")
            """).AsNoTracking().FirstOrDefaultAsync(ct);

    public Task<long> AccountStorageBytesAsync(Guid accountId, CancellationToken ct) =>
        Db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.StorageBytes).FirstAsync(ct);

    public Task<BlobUploadRow?> FindUploadAsync(Guid stream, string sha256, CancellationToken ct) =>
        Db.BlobUploads.AsNoTracking().FirstOrDefaultAsync(u => u.StreamId == stream && u.Sha256 == sha256, ct);

    public Task<BlobUploadRow?> FindAccountUploadAsync(Guid accountId, Guid stream, string sha256, CancellationToken ct) =>
        Db.BlobUploads.AsNoTracking().FirstOrDefaultAsync(u => u.StreamId == stream && u.AccountId == accountId && u.Sha256 == sha256, ct);

    public Task<List<int>> ReceivedPartsAsync(Guid stream, string sha256, CancellationToken ct) =>
        Db.BlobParts.AsNoTracking().Where(p => p.StreamId == stream && p.Sha256 == sha256).OrderBy(p => p.PartIndex).Select(p => p.PartIndex).ToListAsync(ct);

    public async Task<BlobUploadRow?> AddUploadAsync(BlobUploadRow upload, CancellationToken ct)
    {
        Db.BlobUploads.Add(upload);
        try
        {
            await Db.SaveChangesAsync(ct);
            return null;
        }
        catch (DbUpdateException)
        {
            Db.ChangeTracker.Clear();
            var winner = await FindUploadAsync(upload.StreamId, upload.Sha256, ct);
            if (winner is null)
            {
                throw;
            }

            return winner;
        }
    }

    public async Task RecordPartAsync(Guid accountId, Guid stream, string sha256, int index, int size, DateTimeOffset now, CancellationToken ct)
    {
        await Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "BlobParts" ("StreamId", "Sha256", "PartIndex", "ByteSize") VALUES ({stream}, {sha256}, {index}, {size})
            ON CONFLICT ("StreamId", "Sha256", "PartIndex") DO UPDATE SET "ByteSize" = EXCLUDED."ByteSize"
            """, ct);
        await Db.BlobUploads.Where(u => u.StreamId == stream && u.AccountId == accountId && u.Sha256 == sha256)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.UpdatedAt, now), ct);
    }

    public Task DeleteUploadAsync(Guid accountId, Guid stream, string sha256, CancellationToken ct) =>
        Db.BlobUploads.Where(u => u.AccountId == accountId && u.StreamId == stream && u.Sha256 == sha256).ExecuteDeleteAsync(ct);

    public async Task RecordAuditAsync(AuditEvent audit, CancellationToken ct)
    {
        Db.AuditEvents.Add(audit);
        await Db.SaveChangesAsync(ct);
    }

    public async Task AddPendingDeletionAsync(BlobDeletionRow deletion, CancellationToken ct)
    {
        Db.BlobDeletions.Add(deletion);
        await Db.SaveChangesAsync(ct);
    }

    public Task RemovePendingDeletionAsync(Guid id, CancellationToken ct) => Db.BlobDeletions.Where(d => d.Id == id).ExecuteDeleteAsync(ct);
}

/// <summary>True for a blob that a live attachment needs, as SQL over an aliased <c>"Blobs" b</c>.</summary>
internal static class BlobSql
{
    public const string Referenced = """
        (EXISTS (
            SELECT 1 FROM "SyncEntities" e
            WHERE e."StreamId" = b."StreamId" AND e."Kind" = 'attachment' AND e."PurgedAt" IS NULL AND e."MovedTo" IS NULL
              AND e."Groups" -> 'deleted' -> 'values' ->> 'DeletedAtUtc' IS NULL
              AND e."Groups" -> 'file' -> 'values' ->> 'Sha256' = b."Sha256"))
        """;
}

public sealed class EfBlobMetaStore(ChaosDbContext db) : EfBlobMeta(db), IBlobMetaStore
{
    public async Task<T> RunAsync<T>(Func<IBlobSession, Task<T>> work, CancellationToken ct)
    {
        try
        {
            var strategy = Db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                Db.ChangeTracker.Clear();
                await using var transaction = await Db.Database.BeginTransactionAsync(ct);
                return await work(new EfBlobSession(Db, transaction));
            });
        }
        catch (DbUpdateException error)
        {
            Db.ChangeTracker.Clear();
            throw new StoreConflictException(error);
        }
    }

    public Task<List<Guid>> AccountObjectIdsAsync(Guid accountId, CancellationToken ct) =>
        Db.BlobObjects.AsNoTracking().Where(o => o.AccountId == accountId).Select(o => o.Id).ToListAsync(ct);

    public Task ClearReferencedMarksAsync(CancellationToken ct) =>
        Db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Blobs\" b SET \"UnreferencedSince\" = NULL WHERE b.\"UnreferencedSince\" IS NOT NULL AND " + BlobSql.Referenced, ct);

    public Task MarkUnreferencedAsync(DateTimeOffset now, CancellationToken ct) =>
        Db.Database.ExecuteSqlRawAsync(
            "UPDATE \"Blobs\" b SET \"UnreferencedSince\" = {0} WHERE b.\"UnreferencedSince\" IS NULL AND NOT " + BlobSql.Referenced, [now], ct);

    public Task<List<BlobReference>> ExpiredReferencesAsync(DateTimeOffset cutoff, CancellationToken ct) =>
        Db.Blobs.AsNoTracking().Where(b => b.UnreferencedSince != null && b.UnreferencedSince <= cutoff)
            .Select(b => new BlobReference(b.StreamId, b.Sha256, b.ObjectId)).ToListAsync(ct);

    public Task<List<BlobReference>> ReferencesToObjectsAsync(IReadOnlyCollection<Guid> objects, CancellationToken ct) =>
        Db.Blobs.AsNoTracking().Where(b => objects.Contains(b.ObjectId))
            .Select(b => new BlobReference(b.StreamId, b.Sha256, b.ObjectId)).ToListAsync(ct);

    public Task<List<Guid>> OrphanObjectsAsync(CancellationToken ct) =>
        Db.BlobObjects.AsNoTracking().Where(o => !Db.Blobs.Any(b => b.ObjectId == o.Id)).Select(o => o.Id).ToListAsync(ct);

    public Task<List<StaleUpload>> StaleUploadsAsync(DateTimeOffset staleBefore, CancellationToken ct) =>
        Db.BlobUploads.AsNoTracking().Where(u => u.UpdatedAt <= staleBefore)
            .Select(u => new StaleUpload(u.AccountId, u.StreamId, u.Sha256)).ToListAsync(ct);

    public Task<List<BlobDeletionRow>> DueDeletionsAsync(DateTimeOffset now, CancellationToken ct) =>
        Db.BlobDeletions.AsNoTracking().Where(d => d.NotBefore <= now).ToListAsync(ct);

    public Task<int> DeleteStaleReferenceAsync(Guid streamId, string sha256, Guid objectId, DateTimeOffset? cutoff, CancellationToken ct) =>
        Db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            Db.ChangeTracker.Clear();
            await using var transaction = await Db.Database.BeginTransactionAsync(ct);
            var stream = await Db.SyncStreams.FromSqlInterpolated($"SELECT * FROM \"SyncStreams\" WHERE \"Id\" = {streamId} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            if (stream is null) return 0;
            var sql = "DELETE FROM \"Blobs\" b WHERE b.\"StreamId\" = {0} AND b.\"Sha256\" = {1} AND b.\"ObjectId\" = {2} AND "
                + (cutoff is null ? "" : "b.\"UnreferencedSince\" <= {3} AND ") + "NOT " + BlobSql.Referenced;
            object[] parameters = cutoff is null ? [streamId, sha256, objectId] : [streamId, sha256, objectId, cutoff.Value];
            var removed = await Db.Database.ExecuteSqlRawAsync(sql, parameters, ct);
            await transaction.CommitAsync(ct);
            return removed;
        });

    public Task<bool> PurgeObjectAsync(Guid objectId, DateTimeOffset now, CancellationToken ct) =>
        Db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            Db.ChangeTracker.Clear();
            await using var tx = await Db.Database.BeginTransactionAsync(ct);
            var obj = await Db.BlobObjects.FromSqlInterpolated($"SELECT * FROM \"BlobObjects\" WHERE \"Id\" = {objectId} FOR UPDATE").SingleOrDefaultAsync(ct);
            if (obj is null || await Db.Blobs.AnyAsync(b => b.ObjectId == objectId, ct)) return false;
            if (obj.State == BlobStates.Clean)
            {
                await Db.Accounts.Where(a => a.Id == obj.AccountId)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.StorageBytes, a => a.StorageBytes - obj.ByteSize), ct);
            }
            if (obj.StorageKey.Length > 0) Db.BlobDeletions.Add(new BlobDeletionRow { Id = obj.Id, StorageKey = obj.StorageKey, NotBefore = now });
            Db.BlobObjects.Remove(obj);
            await Db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        });
}

public sealed class EfBlobSession(ChaosDbContext db, IDbContextTransaction transaction) : EfBlobMeta(db), IBlobSession
{
    private readonly EfAttachmentStore _attachments = new(db);

    public Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) => _attachments.FindBindingAsync(stream, attachmentId, ct);
    public void RemoveBinding(AttachmentBlobBinding binding) => _attachments.RemoveBinding(binding);
    public void AddBinding(AttachmentBlobBinding binding) => _attachments.AddBinding(binding);
    public Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) => _attachments.FindBlobAsync(stream, sha256, ct);
    public void AddBlob(BlobRow blob) => _attachments.AddBlob(blob);

    public async Task<SyncStream?> LockStreamAsync(Guid streamId, CancellationToken ct) =>
        await Db.SyncStreams.FromSqlInterpolated($"SELECT * FROM \"SyncStreams\" WHERE \"Id\" = {streamId} FOR UPDATE").SingleOrDefaultAsync(ct);

    public Task<bool> HasObjectBlobAsync(Guid stream, string sha256, Guid objectId, CancellationToken ct) =>
        Db.Blobs.AsNoTracking().AnyAsync(b => b.StreamId == stream && b.Sha256 == sha256 && b.ObjectId == objectId, ct);

    public async Task<bool> ChargeQuotaAsync(Guid accountId, long bytes, long limit, CancellationToken ct) =>
        await Db.Accounts.Where(a => a.Id == accountId && a.StorageBytes + bytes <= limit)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.StorageBytes, a => a.StorageBytes + bytes), ct) > 0;

    public void AddObject(BlobObjectRow row) => Db.BlobObjects.Add(row);

    public Task<List<AttachmentBlobBinding>> CustodianBindingsAsync(Guid accountId, string sha256, CancellationToken ct) =>
        Db.AttachmentBlobBindings.AsNoTracking().Where(b => b.CustodianAccountId == accountId && b.Sha256 == sha256).ToListAsync(ct);

    public Task SaveAsync(CancellationToken ct) => Db.SaveChangesAsync(ct);

    public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
}
