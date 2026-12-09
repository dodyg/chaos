using Chaos.Server.Data;

namespace Chaos.Server.Ports;

/// <summary>The store saw a competing write win (a duplicate key); the caller re-reads to see who did.</summary>
public sealed class StoreConflictException(Exception inner) : Exception("A competing write won.", inner);

/// <summary>A blob stream reference as the sweep finds it.</summary>
public sealed record BlobReference(Guid StreamId, string Sha256, Guid ObjectId);

/// <summary>An unfinished upload as the sweep finds it.</summary>
public sealed record StaleUpload(Guid AccountId, Guid StreamId, string Sha256);

/// <summary>The blob metadata the service reads and writes in or out of a unit of work. Bytes live in <see cref="Chaos.Server.Blobs.IBlobStore"/>.</summary>
public interface IBlobMeta : ISyncStreamStore
{
    /// <summary>The stream's blob row, not tracked.</summary>
    Task<BlobRow?> ReadBlobAsync(Guid stream, string sha256, CancellationToken ct);

    /// <summary>The account's live person membership of a live space, or null.</summary>
    Task<SpaceMember?> LiveSpaceMemberAsync(Guid accountId, Guid streamId, CancellationToken ct);

    Task<AttachmentBlobBinding?> FindCustodianBindingAsync(Guid stream, string attachmentId, Guid custodian, string sha256, CancellationToken ct);

    /// <summary>The blob, only when the account is a live member of the space and a live attachment names its hash.</summary>
    Task<BlobRow?> FindReadableBlobAsync(Guid accountId, Guid streamId, string sha256, CancellationToken ct);

    Task<long> AccountStorageBytesAsync(Guid accountId, CancellationToken ct);

    /// <summary>The upload for the stream and hash, whoever started it.</summary>
    Task<BlobUploadRow?> FindUploadAsync(Guid stream, string sha256, CancellationToken ct);

    Task<BlobUploadRow?> FindAccountUploadAsync(Guid accountId, Guid stream, string sha256, CancellationToken ct);

    /// <summary>Indexes of the received parts, ascending.</summary>
    Task<List<int>> ReceivedPartsAsync(Guid stream, string sha256, CancellationToken ct);

    /// <summary>Inserts the upload; returns null, or the row that already holds the key when another start won.</summary>
    Task<BlobUploadRow?> AddUploadAsync(BlobUploadRow upload, CancellationToken ct);

    /// <summary>Records (or replaces) a part and touches the upload's time.</summary>
    Task RecordPartAsync(Guid accountId, Guid stream, string sha256, int index, int size, DateTimeOffset now, CancellationToken ct);

    Task DeleteUploadAsync(Guid accountId, Guid stream, string sha256, CancellationToken ct);

    /// <summary>Adds and saves an audit row.</summary>
    Task RecordAuditAsync(AuditEvent audit, CancellationToken ct);

    /// <summary>Adds and saves a durable object-cleanup entry.</summary>
    Task AddPendingDeletionAsync(BlobDeletionRow deletion, CancellationToken ct);

    Task RemovePendingDeletionAsync(Guid id, CancellationToken ct);
}

/// <summary>Blob metadata with the units of work: one transaction per call, retried by the adapter.</summary>
public interface IBlobMetaStore : IBlobMeta
{
    Task<T> RunAsync<T>(Func<IBlobSession, Task<T>> work, CancellationToken ct);

    Task<List<Guid>> AccountObjectIdsAsync(Guid accountId, CancellationToken ct);

    /// <summary>Clears the unreferenced mark on blobs a live attachment needs again.</summary>
    Task ClearReferencedMarksAsync(CancellationToken ct);

    /// <summary>Marks blobs no live attachment needs, when they are not already marked.</summary>
    Task MarkUnreferencedAsync(DateTimeOffset now, CancellationToken ct);

    Task<List<BlobReference>> ExpiredReferencesAsync(DateTimeOffset cutoff, CancellationToken ct);

    Task<List<BlobReference>> ReferencesToObjectsAsync(IReadOnlyCollection<Guid> objects, CancellationToken ct);

    Task<List<Guid>> OrphanObjectsAsync(CancellationToken ct);

    Task<List<StaleUpload>> StaleUploadsAsync(DateTimeOffset staleBefore, CancellationToken ct);

    Task<List<BlobDeletionRow>> DueDeletionsAsync(DateTimeOffset now, CancellationToken ct);

    /// <summary>Under the stream lock, deletes the reference when no live attachment needs it (and, with a cutoff, it is stale). Returns rows removed.</summary>
    Task<int> DeleteStaleReferenceAsync(Guid streamId, string sha256, Guid objectId, DateTimeOffset? cutoff, CancellationToken ct);

    /// <summary>Removes an object nothing references: gives back its storage bytes and queues its bytes for deletion. False when it is still referenced or gone.</summary>
    Task<bool> PurgeObjectAsync(Guid objectId, DateTimeOffset now, CancellationToken ct);
}

public interface IBlobSession : IBlobMeta, IAttachmentStore
{
    Task<SyncStream?> LockStreamAsync(Guid streamId, CancellationToken ct);

    Task<bool> HasObjectBlobAsync(Guid stream, string sha256, Guid objectId, CancellationToken ct);

    /// <summary>Adds the bytes to the account's total when they fit under the limit; false when they do not.</summary>
    Task<bool> ChargeQuotaAsync(Guid accountId, long bytes, long limit, CancellationToken ct);

    void AddObject(BlobObjectRow row);

    Task<List<AttachmentBlobBinding>> CustodianBindingsAsync(Guid accountId, string sha256, CancellationToken ct);

    Task SaveAsync(CancellationToken ct);

    Task CommitAsync(CancellationToken ct);
}
