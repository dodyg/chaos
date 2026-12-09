using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

/// <summary>The blob metadata of <see cref="IBlobMeta"/> on D1: reads, and the single writes that stand alone (parts, uploads, the deletion queue, audits).</summary>
internal class D1BlobMeta(CfD1Database database) : IBlobMeta
{
    protected CfD1Database Db { get; } = database;

    protected D1SyncPushSession Streams { get; set; } = new(database);

    private static async Task<List<BlobUploadRow>> Uploads(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.BlobUploadRowD1).Select(row => new BlobUploadRow
        {
            StreamId = Guid.Parse(row.StreamId), AccountId = Guid.Parse(row.AccountId), Sha256 = row.Sha256, ByteSize = row.ByteSize, PartCount = (int)row.PartCount,
            CreatedAt = D1Convert.At(row.CreatedAt), UpdatedAt = D1Convert.At(row.UpdatedAt), DeviceId = D1Convert.Id(row.DeviceId),
        })];

    protected static async Task<long> Count(CfD1PreparedStatement statement) =>
        (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.ValueRow) is { Count: > 0 } rows ? rows[0].Value : 0;

    // ---- ISyncStreamStore (the stream rows a blob completion reads)
    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) => Streams.FindEntityAsync(stream, kind, key, ct);
    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => Streams.StreamAsync(id, ct);
    public void AddEntity(SyncEntityRow row) => Streams.AddEntity(row);
    public void AddChange(SyncChangeRow row) => Streams.AddChange(row);
    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) => Streams.LiveRowsAsync(stream, kind, keySuffix, ct);
    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => Streams.DeviceBelongsToAsync(deviceId, accountId, ct);
    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => Streams.IsLiveEditorAsync(spaceId, memberId, ct);

    public async Task<BlobRow?> ReadBlobAsync(Guid stream, string sha256, CancellationToken ct) =>
        (await D1Queries.BlobReadRowStatement(Db, stream, sha256).AllAsync()).DeserializeResults(D1JsonContext.Default.BlobRowD1) is { Count: > 0 } rows ? D1BlobConvert.ToBlob(rows[0]) : null;

    public async Task<SpaceMember?> LiveSpaceMemberAsync(Guid accountId, Guid streamId, CancellationToken ct) =>
        (await D1Queries.SpaceCurrentMemberStatement(Db, streamId, accountId).AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1).Select(D1WebReadStore.ToMember).FirstOrDefault();

    public async Task<AttachmentBlobBinding?> FindCustodianBindingAsync(Guid stream, string attachmentId, Guid custodian, string sha256, CancellationToken ct) =>
        (await D1Queries.BlobCustodianBindingStatement(Db, stream, attachmentId, custodian, sha256).AllAsync()).DeserializeResults(D1JsonContext.Default.AttachmentBlobBindingD1) is { Count: > 0 } rows ? ToBinding(rows[0]) : null;

    protected static AttachmentBlobBinding ToBinding(AttachmentBlobBindingD1 row) => new()
    {
        StreamId = Guid.Parse(row.StreamId), AttachmentId = row.AttachmentId, Sha256 = row.Sha256, CustodianAccountId = Guid.Parse(row.CustodianAccountId),
    };

    public async Task<BlobRow?> FindReadableBlobAsync(Guid accountId, Guid streamId, string sha256, CancellationToken ct) =>
        (await D1Queries.BlobReadableRowStatement(Db, streamId, sha256, accountId).AllAsync()).DeserializeResults(D1JsonContext.Default.BlobRowD1) is { Count: > 0 } rows ? D1BlobConvert.ToBlob(rows[0]) : null;

    public async Task<long> AccountStorageBytesAsync(Guid accountId, CancellationToken ct) => await Count(D1Queries.BlobAccountStorageStatement(Db, accountId));

    public async Task<BlobUploadRow?> FindUploadAsync(Guid stream, string sha256, CancellationToken ct) => (await Uploads(D1Queries.BlobUploadOfStatement(Db, stream, sha256))).FirstOrDefault();

    public async Task<BlobUploadRow?> FindAccountUploadAsync(Guid accountId, Guid stream, string sha256, CancellationToken ct) =>
        (await Uploads(D1Queries.BlobUploadOfAccountStatement(Db, stream, accountId, sha256))).FirstOrDefault();

    public async Task<List<int>> ReceivedPartsAsync(Guid stream, string sha256, CancellationToken ct) =>
        [.. (await D1Queries.BlobPartIndexesStatement(Db, stream, sha256).AllAsync()).DeserializeResults(D1JsonContext.Default.ValueRow).Select(row => (int)row.Value)];

    public async Task<BlobUploadRow?> AddUploadAsync(BlobUploadRow upload, CancellationToken ct)
    {
        try
        {
            await D1Queries.InsertBlobUploadRowStatement(Db, upload).RunAsync();
            return null;
        }
        catch (Exception error) when (error.Message.Contains("constraint", StringComparison.OrdinalIgnoreCase))
        {
            // Another start of the same upload won the insert; the caller checks it is the same upload.
            var winner = await FindUploadAsync(upload.StreamId, upload.Sha256, ct);
            if (winner is null)
            {
                throw;
            }

            return winner;
        }
    }

    public async Task RecordPartAsync(Guid accountId, Guid stream, string sha256, int index, int size, DateTimeOffset now, CancellationToken ct) =>
        await Db.BatchAsync([D1Queries.BlobRecordPartStatement(Db, stream, sha256, index, size), D1Queries.BlobTouchUploadStatement(Db, D1Convert.Ms(now), stream, accountId, sha256)]);

    public async Task DeleteUploadAsync(Guid accountId, Guid stream, string sha256, CancellationToken ct) =>
        await Db.BatchAsync([D1Queries.BlobDeletePartsStatement(Db, stream, sha256), D1Queries.BlobDeleteUploadStatement(Db, accountId, stream, sha256)]);

    public virtual async Task RecordAuditAsync(AuditEvent audit, CancellationToken ct) => await D1Queries.InsertAuditEventStatement(Db, audit).RunAsync();

    public virtual async Task AddPendingDeletionAsync(BlobDeletionRow deletion, CancellationToken ct) => await D1Queries.InsertBlobDeletionRowStatement(Db, deletion).RunAsync();

    public virtual async Task RemovePendingDeletionAsync(Guid id, CancellationToken ct) =>
        await D1Queries.DeleteBlobDeletionRowStatement(Db, new BlobDeletionRow { Id = id, StorageKey = string.Empty }).RunAsync();
}

/// <summary>
/// <see cref="IBlobMetaStore"/> on D1. A completion is one batch: the quota charge is a guarded update (the batch fails when the bytes no longer fit,
/// as another completion on the account would have used them), then the object, the blob row and what the completion binds. A competing
/// completion of the same blob fails the batch on the blob's key, which the service reads as <see cref="StoreConflictException"/>.
/// </summary>
internal sealed class D1BlobMetaStore(CfD1Database database) : D1BlobMeta(database), IBlobMetaStore
{
    public async Task<T> RunAsync<T>(Func<IBlobSession, Task<T>> work, CancellationToken ct)
    {
        try
        {
            return await work(new D1BlobSession(Db));
        }
        catch (D1CommitConflictException error)
        {
            throw new StoreConflictException(error);
        }
    }

    public async Task<List<Guid>> AccountObjectIdsAsync(Guid accountId, CancellationToken ct) => await Ids(D1Queries.BlobAccountObjectsStatement(Db, accountId));

    private static async Task<List<Guid>> Ids(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];

    public async Task ClearReferencedMarksAsync(CancellationToken ct) => await D1Queries.BlobClearMarksStatement(Db).RunAsync();

    public async Task MarkUnreferencedAsync(DateTimeOffset now, CancellationToken ct) => await D1Queries.BlobMarkUnreferencedStatement(Db, D1Convert.Ms(now)).RunAsync();

    private static List<BlobReference> References(IEnumerable<BlobRefRow> rows) =>
        [.. rows.Select(row => new BlobReference(Guid.Parse(row.StreamId), row.Sha256, Guid.Parse(row.ObjectId)))];

    public async Task<List<BlobReference>> ExpiredReferencesAsync(DateTimeOffset cutoff, CancellationToken ct) =>
        References((await D1Queries.BlobExpiredReferencesStatement(Db, D1Convert.Ms(cutoff)).AllAsync()).DeserializeResults(D1JsonContext.Default.BlobRefRow));

    public async Task<List<BlobReference>> ReferencesToObjectsAsync(IReadOnlyCollection<Guid> objects, CancellationToken ct) =>
        References((await D1Queries.BlobReferencesToObjectsStatement(Db, JsonSerializer.Serialize(objects.Select(id => id.ToString("D")).ToArray(), WorkerJsonContext.Default.StringArray)).AllAsync())
            .DeserializeResults(D1JsonContext.Default.BlobRefRow));

    public async Task<List<Guid>> OrphanObjectsAsync(CancellationToken ct) => await Ids(D1Queries.BlobOrphanObjectsStatement(Db));

    public async Task<List<StaleUpload>> StaleUploadsAsync(DateTimeOffset staleBefore, CancellationToken ct) =>
        [.. (await D1Queries.BlobStaleUploadsStatement(Db, D1Convert.Ms(staleBefore)).AllAsync()).DeserializeResults(D1JsonContext.Default.StaleUploadRow)
            .Select(row => new StaleUpload(Guid.Parse(row.AccountId), Guid.Parse(row.StreamId), row.Sha256))];

    public async Task<List<BlobDeletionRow>> DueDeletionsAsync(DateTimeOffset now, CancellationToken ct) =>
        [.. (await D1Queries.BlobDueDeletionsStatement(Db, D1Convert.Ms(now)).AllAsync()).DeserializeResults(D1JsonContext.Default.BlobDeletionRowD1)
            .Select(row => new BlobDeletionRow { Id = Guid.Parse(row.Id), StorageKey = row.StorageKey, NotBefore = D1Convert.At(row.NotBefore) })];

    public async Task<int> DeleteStaleReferenceAsync(Guid streamId, string sha256, Guid objectId, DateTimeOffset? cutoff, CancellationToken ct) =>
        (int)(await (cutoff is { } before
            ? D1Queries.BlobDeleteStaleReferenceBeforeStatement(Db, streamId, sha256, objectId, D1Convert.Ms(before))
            : D1Queries.BlobDeleteStaleReferenceStatement(Db, streamId, sha256, objectId)).RunAsync()).Meta.Changes;

    public async Task<bool> PurgeObjectAsync(Guid objectId, DateTimeOffset now, CancellationToken ct)
    {
        var rows = (await D1Queries.BlobObjectOfStatement(Db, objectId).AllAsync()).DeserializeResults(D1JsonContext.Default.BlobObjectRowD1);
        if (rows.Count == 0 || await Count(D1Queries.BlobObjectReferencedStatement(Db, objectId)) != 0)
        {
            return false;
        }

        var row = new BlobObjectRow { Id = objectId, AccountId = Guid.Parse(rows[0].AccountId), ByteSize = rows[0].ByteSize, State = rows[0].State, StorageKey = rows[0].StorageKey };
        var statements = new List<CfD1PreparedStatement>();
        if (row.State == BlobStates.Clean)
        {
            statements.Add(D1Queries.BlobRefundQuotaStatement(Db, row.ByteSize, row.AccountId));
        }

        if (row.StorageKey.Length > 0)
        {
            statements.Add(D1Queries.InsertBlobDeletionRowStatement(Db, new BlobDeletionRow { Id = objectId, StorageKey = row.StorageKey, NotBefore = now }));
        }

        statements.Add(D1Queries.DeleteBlobObjectRowStatement(Db, row));
        await Db.BatchAsync([.. statements]);
        return true;
    }
}

/// <summary><see cref="IBlobSession"/> on D1: what a completion stages is sent in one batch by <see cref="CommitAsync"/>.</summary>
internal sealed class D1BlobSession(CfD1Database database) : D1BlobMeta(database), IBlobSession
{
    private readonly List<(Guid Account, long Bytes, long Limit)> _charges = [];
    private readonly List<BlobObjectRow> _objects = [];
    private readonly List<BlobDeletionRow> _unqueued = [];

    public async Task<SyncStream?> LockStreamAsync(Guid streamId, CancellationToken ct) =>
        (await D1Queries.FindStreamStatement(Db, streamId).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncStreamD1) is { Count: > 0 } rows ? D1SyncReadStore.ToStream(rows[0]) : null;

    public async Task<bool> HasObjectBlobAsync(Guid stream, string sha256, Guid objectId, CancellationToken ct) => await Count(D1Queries.BlobHasObjectStatement(Db, stream, sha256, objectId)) != 0;

    public async Task<bool> ChargeQuotaAsync(Guid accountId, long bytes, long limit, CancellationToken ct)
    {
        var staged = _charges.Where(charge => charge.Account == accountId).Sum(charge => charge.Bytes);
        if (await AccountStorageBytesAsync(accountId, ct) + staged + bytes > limit)
        {
            return false;
        }

        _charges.Add((accountId, bytes, limit));
        return true;
    }

    public void AddObject(BlobObjectRow row) => _objects.Add(row);

    public async Task<List<AttachmentBlobBinding>> CustodianBindingsAsync(Guid accountId, string sha256, CancellationToken ct) =>
        [.. (await D1Queries.BlobCustodianBindingsStatement(Db, accountId, sha256).AllAsync()).DeserializeResults(D1JsonContext.Default.AttachmentBlobBindingD1).Select(ToBinding)];

    // The completion's own removal of its pending deletion joins the batch, as it joins the transaction in PostgreSQL.
    public override Task RemovePendingDeletionAsync(Guid id, CancellationToken ct)
    {
        _unqueued.Add(new BlobDeletionRow { Id = id, StorageKey = string.Empty });
        return Task.CompletedTask;
    }

    public Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) => Streams.FindBindingAsync(stream, attachmentId, ct);
    public void RemoveBinding(AttachmentBlobBinding binding) => Streams.RemoveBinding(binding);
    public void AddBinding(AttachmentBlobBinding binding) => Streams.AddBinding(binding);
    public Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) => Streams.FindBlobAsync(stream, sha256, ct);
    public void AddBlob(BlobRow blob) => Streams.AddBlob(blob);

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task CommitAsync(CancellationToken ct)
    {
        var statements = new List<CfD1PreparedStatement>();
        statements.AddRange(_charges.Select(charge => D1Queries.BlobChargeQuotaStatement(Db, charge.Bytes, charge.Limit, charge.Account)));
        statements.AddRange(_objects.Select(row => D1Queries.InsertBlobObjectRowStatement(Db, row)));
        Streams.AddRowStatements(statements);
        statements.AddRange(_unqueued.Select(row => D1Queries.DeleteBlobDeletionRowStatement(Db, row)));
        await D1SyncPushSession.Commit(Db, statements);
    }
}
