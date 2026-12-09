using System.Security.Cryptography;
using Chaos.Server.Auth;
using Chaos.Server.Blobs;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

internal sealed class FakeBlobBytes : IBlobStore
{
    public Dictionary<string, byte[]> Objects { get; } = [];

    public async Task PutAsync(string key, Stream content, CancellationToken ct)
    {
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, ct);
        Objects[key] = copy.ToArray();
    }

    public Task<bool> ExistsAsync(string key, CancellationToken ct) => Task.FromResult(Objects.ContainsKey(key));

    public Task<Stream?> OpenReadAsync(string key, long offset, CancellationToken ct) =>
        Task.FromResult<Stream?>(Objects.TryGetValue(key, out var bytes) ? new MemoryStream(bytes[(int)offset..], writable: false) : null);

    public Task DeleteAsync(string key, CancellationToken ct)
    {
        Objects.Remove(key);
        return Task.CompletedTask;
    }

    public Task DeletePrefixAsync(string prefix, CancellationToken ct)
    {
        foreach (var key in Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            Objects.Remove(key);
        }

        return Task.CompletedTask;
    }

    public Task CheckAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class FakeScanner : IMalwareScanner
{
    public bool Infected { get; set; }

    public async Task<ScanResult> ScanAsync(Stream content, CancellationToken ct)
    {
        await content.CopyToAsync(Stream.Null, ct);
        return Infected ? new ScanResult(false, "Test.Signature") : ScanResult.Ok;
    }

    public Task CheckAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class IdentityKeys : IKeyWrapper
{
    public byte[] Wrap(byte[] dataKey) => dataKey.Reverse().ToArray();

    public byte[] Unwrap(byte[] wrappedKey) => wrappedKey.Reverse().ToArray();
}

/// <summary>In-memory blob metadata; it is also its own session, so a refused unit leaves what it staged.</summary>
internal sealed class FakeBlobMetaStore : FakeSyncStreamStore, IBlobMetaStore, IBlobSession
{
    public List<Account> Accounts { get; } = [];
    public List<BlobRow> Blobs { get; } = [];
    public List<BlobObjectRow> Objects { get; } = [];
    public List<BlobUploadRow> Uploads { get; } = [];
    public List<BlobPartRow> Parts { get; } = [];
    public List<BlobDeletionRow> Deletions { get; } = [];
    public List<AuditEvent> Audits { get; } = [];
    public List<SpaceMember> Members { get; } = [];
    public List<AttachmentBlobBinding> Bindings { get; } = [];

    public Task<T> RunAsync<T>(Func<IBlobSession, Task<T>> work, CancellationToken ct) => work(this);

    public Task<BlobRow?> ReadBlobAsync(Guid stream, string sha256, CancellationToken ct) => Task.FromResult(Blobs.FirstOrDefault(b => b.StreamId == stream && b.Sha256 == sha256));

    public Task<SpaceMember?> LiveSpaceMemberAsync(Guid accountId, Guid streamId, CancellationToken ct) =>
        Task.FromResult(Streams.Any(s => s.Id == streamId && s.Kind == SyncStream.SpaceKind && s.DeletedAt is null)
            ? Members.FirstOrDefault(m => m.SpaceId == streamId && m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null)
            : null);

    public Task<AttachmentBlobBinding?> FindCustodianBindingAsync(Guid stream, string attachmentId, Guid custodian, string sha256, CancellationToken ct) =>
        Task.FromResult(Bindings.FirstOrDefault(b => b.StreamId == stream && b.AttachmentId == attachmentId && b.CustodianAccountId == custodian && b.Sha256 == sha256));

    public Task<BlobRow?> FindReadableBlobAsync(Guid accountId, Guid streamId, string sha256, CancellationToken ct) =>
        Task.FromResult(Members.Any(m => m.SpaceId == streamId && m.AccountId == accountId && m.RemovedAt is null) && Referenced(streamId, sha256)
            ? Blobs.FirstOrDefault(b => b.StreamId == streamId && b.Sha256 == sha256) : null);

    public Task<long> AccountStorageBytesAsync(Guid accountId, CancellationToken ct) => Task.FromResult(Accounts.Single(a => a.Id == accountId).StorageBytes);

    public Task<BlobUploadRow?> FindUploadAsync(Guid stream, string sha256, CancellationToken ct) => Task.FromResult(Uploads.FirstOrDefault(u => u.StreamId == stream && u.Sha256 == sha256));

    public Task<BlobUploadRow?> FindAccountUploadAsync(Guid accountId, Guid stream, string sha256, CancellationToken ct) =>
        Task.FromResult(Uploads.FirstOrDefault(u => u.StreamId == stream && u.AccountId == accountId && u.Sha256 == sha256));

    public Task<List<int>> ReceivedPartsAsync(Guid stream, string sha256, CancellationToken ct) =>
        Task.FromResult(Parts.Where(p => p.StreamId == stream && p.Sha256 == sha256).Select(p => p.PartIndex).Order().ToList());

    public Task<BlobUploadRow?> AddUploadAsync(BlobUploadRow upload, CancellationToken ct)
    {
        var existing = Uploads.FirstOrDefault(u => u.StreamId == upload.StreamId && u.Sha256 == upload.Sha256);
        if (existing is null)
        {
            Uploads.Add(upload);
        }

        return Task.FromResult(existing);
    }

    public Task RecordPartAsync(Guid accountId, Guid stream, string sha256, int index, int size, DateTimeOffset now, CancellationToken ct)
    {
        Parts.RemoveAll(p => p.StreamId == stream && p.Sha256 == sha256 && p.PartIndex == index);
        Parts.Add(new BlobPartRow { StreamId = stream, Sha256 = sha256, PartIndex = index, ByteSize = size });
        Uploads.First(u => u.StreamId == stream && u.AccountId == accountId && u.Sha256 == sha256).UpdatedAt = now;
        return Task.CompletedTask;
    }

    public Task DeleteUploadAsync(Guid accountId, Guid stream, string sha256, CancellationToken ct)
    {
        Uploads.RemoveAll(u => u.AccountId == accountId && u.StreamId == stream && u.Sha256 == sha256);
        Parts.RemoveAll(p => p.StreamId == stream && p.Sha256 == sha256);
        return Task.CompletedTask;
    }

    public Task RecordAuditAsync(AuditEvent audit, CancellationToken ct)
    {
        Audits.Add(audit);
        return Task.CompletedTask;
    }

    public Task AddPendingDeletionAsync(BlobDeletionRow deletion, CancellationToken ct)
    {
        Deletions.Add(deletion);
        return Task.CompletedTask;
    }

    public Task RemovePendingDeletionAsync(Guid id, CancellationToken ct)
    {
        Deletions.RemoveAll(d => d.Id == id);
        return Task.CompletedTask;
    }

    public Task<List<Guid>> AccountObjectIdsAsync(Guid accountId, CancellationToken ct) => Task.FromResult(Objects.Where(o => o.AccountId == accountId).Select(o => o.Id).ToList());

    private bool Referenced(Guid stream, string sha256) => Entities.Any(e => e.AccountId == stream && e.Kind == "attachment" && e.PurgedAt is null && e.MovedTo is null
        && SyncJson.ReadGroups(e.Groups) is var g && g.GetValueOrDefault("deleted")?.Values.Values.GetValueOrDefault("DeletedAtUtc") is null
        && g.GetValueOrDefault("file")?.Values.Values.GetValueOrDefault("Sha256")?.ToString() == sha256);

    public Task ClearReferencedMarksAsync(CancellationToken ct)
    {
        foreach (var blob in Blobs.Where(b => b.UnreferencedSince is not null && Referenced(b.StreamId, b.Sha256)))
        {
            blob.UnreferencedSince = null;
        }

        return Task.CompletedTask;
    }

    public Task MarkUnreferencedAsync(DateTimeOffset now, CancellationToken ct)
    {
        foreach (var blob in Blobs.Where(b => b.UnreferencedSince is null && !Referenced(b.StreamId, b.Sha256)))
        {
            blob.UnreferencedSince = now;
        }

        return Task.CompletedTask;
    }

    public Task<List<BlobReference>> ExpiredReferencesAsync(DateTimeOffset cutoff, CancellationToken ct) =>
        Task.FromResult(Blobs.Where(b => b.UnreferencedSince <= cutoff).Select(b => new BlobReference(b.StreamId, b.Sha256, b.ObjectId)).ToList());

    public Task<List<BlobReference>> ReferencesToObjectsAsync(IReadOnlyCollection<Guid> objects, CancellationToken ct) =>
        Task.FromResult(Blobs.Where(b => objects.Contains(b.ObjectId)).Select(b => new BlobReference(b.StreamId, b.Sha256, b.ObjectId)).ToList());

    public Task<List<Guid>> OrphanObjectsAsync(CancellationToken ct) => Task.FromResult(Objects.Where(o => Blobs.All(b => b.ObjectId != o.Id)).Select(o => o.Id).ToList());

    public Task<List<StaleUpload>> StaleUploadsAsync(DateTimeOffset staleBefore, CancellationToken ct) =>
        Task.FromResult(Uploads.Where(u => u.UpdatedAt <= staleBefore).Select(u => new StaleUpload(u.AccountId, u.StreamId, u.Sha256)).ToList());

    public Task<List<BlobDeletionRow>> DueDeletionsAsync(DateTimeOffset now, CancellationToken ct) => Task.FromResult(Deletions.Where(d => d.NotBefore <= now).ToList());

    public Task<int> DeleteStaleReferenceAsync(Guid streamId, string sha256, Guid objectId, DateTimeOffset? cutoff, CancellationToken ct) =>
        Task.FromResult(Blobs.RemoveAll(b => b.StreamId == streamId && b.Sha256 == sha256 && b.ObjectId == objectId
            && (cutoff is null || b.UnreferencedSince <= cutoff) && !Referenced(b.StreamId, b.Sha256)));

    public Task<bool> PurgeObjectAsync(Guid objectId, DateTimeOffset now, CancellationToken ct)
    {
        var obj = Objects.FirstOrDefault(o => o.Id == objectId);
        if (obj is null || Blobs.Any(b => b.ObjectId == objectId))
        {
            return Task.FromResult(false);
        }

        if (obj.State == BlobStates.Clean)
        {
            Accounts.Single(a => a.Id == obj.AccountId).StorageBytes -= obj.ByteSize;
        }

        if (obj.StorageKey.Length > 0)
        {
            Deletions.Add(new BlobDeletionRow { Id = obj.Id, StorageKey = obj.StorageKey, NotBefore = now });
        }

        Objects.Remove(obj);
        return Task.FromResult(true);
    }

    public Task<SyncStream?> LockStreamAsync(Guid streamId, CancellationToken ct) => Task.FromResult(Streams.FirstOrDefault(s => s.Id == streamId));

    public Task<bool> HasObjectBlobAsync(Guid stream, string sha256, Guid objectId, CancellationToken ct) =>
        Task.FromResult(Blobs.Any(b => b.StreamId == stream && b.Sha256 == sha256 && b.ObjectId == objectId));

    public Task<bool> ChargeQuotaAsync(Guid accountId, long bytes, long limit, CancellationToken ct)
    {
        var account = Accounts.Single(a => a.Id == accountId);
        if (account.StorageBytes + bytes > limit)
        {
            return Task.FromResult(false);
        }

        account.StorageBytes += bytes;
        return Task.FromResult(true);
    }

    public void AddObject(BlobObjectRow row) => Objects.Add(row);

    public Task<List<AttachmentBlobBinding>> CustodianBindingsAsync(Guid accountId, string sha256, CancellationToken ct) =>
        Task.FromResult(Bindings.Where(b => b.CustodianAccountId == accountId && b.Sha256 == sha256).ToList());

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) =>
        Task.FromResult(Bindings.FirstOrDefault(b => b.StreamId == stream && b.AttachmentId == attachmentId));

    public void RemoveBinding(AttachmentBlobBinding binding) => Bindings.Remove(binding);

    public void AddBinding(AttachmentBlobBinding binding) => Bindings.Add(binding);

    public Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) => ReadBlobAsync(stream, sha256, ct);

    public void AddBlob(BlobRow blob) => Blobs.Add(blob);
}

public class BlobServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeBlobMetaStore _meta = new();
    private readonly FakeBlobBytes _bytes = new();
    private readonly FakeScanner _scanner = new();
    private readonly FakeClock _clock = new(T0);
    private readonly FakeLog _log = new();
    private readonly BlobOptions _options = new() { PartSize = 4 };
    private readonly LimitsOptions _limits = new();
    private readonly Account _account = new() { Id = Guid.NewGuid(), PrimaryEmail = "a@example.com" };
    private readonly Guid _device = Guid.NewGuid();
    private static readonly byte[] Data = "hello blob 12".u8();

    public BlobServiceTests()
    {
        _meta.Accounts.Add(_account);
        _meta.Streams.Add(new SyncStream { Id = _account.Id, Kind = SyncStream.AccountKind, AccountId = _account.Id });
    }

    private BlobService Service() => new(_meta, _bytes, _scanner, new IdentityKeys(), _options, _limits, _clock, _log);

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private async Task UploadAllAsync(byte[] data, string hash)
    {
        var start = await Service().StartAsync(_account.Id, _device, _account.Id, hash, data.Length, default);
        await Assert.That(start.Succeeded).IsTrue();
        for (var i = 0; i * _options.PartSize < data.Length; i++)
        {
            var part = data.Skip(i * _options.PartSize).Take(_options.PartSize).ToArray();
            await Assert.That(await Service().PutPartAsync(_account.Id, _account.Id, hash, i, new MemoryStream(part), default)).IsEqualTo(BlobFailure.None);
        }
    }

    [Test]
    public async Task A_complete_upload_is_scanned_encrypted_stored_and_charged()
    {
        var hash = Hash(Data);
        await UploadAllAsync(Data, hash);

        var done = await Service().CompleteAsync(_account.Id, _device, _account.Id, hash, null, default);

        await Assert.That(done.Succeeded).IsTrue();
        await Assert.That(done.Value!.State).IsEqualTo(BlobStates.Clean);
        await Assert.That(_meta.Blobs.Count).IsEqualTo(1);
        await Assert.That(_account.StorageBytes).IsEqualTo((long)Data.Length);
        await Assert.That(_meta.Deletions.Count).IsEqualTo(0);
        await Assert.That(_meta.Uploads.Count).IsEqualTo(0);
        await Assert.That(_bytes.Objects.Keys.Any(k => k.StartsWith("parts/"))).IsFalse();
        await Assert.That(_bytes.Objects.Keys.Any(k => k == done.Value.StorageKey)).IsTrue();
    }

    [Test]
    public async Task A_stored_blob_reads_back_as_the_original_range()
    {
        var hash = Hash(Data);
        await UploadAllAsync(Data, hash);
        var blob = (await Service().CompleteAsync(_account.Id, _device, _account.Id, hash, null, default)).Value!;

        using var output = new MemoryStream();
        await Service().WriteRangeAsync(blob, 6, 9, output, default);

        await Assert.That(output.ToArray()).IsEquivalentTo(Data[6..10]);
    }

    [Test]
    public async Task A_hash_mismatch_discards_the_upload_and_stores_nothing()
    {
        var wrong = Hash("other".u8());
        await UploadAllAsync(Data, wrong);

        var done = await Service().CompleteAsync(_account.Id, _device, _account.Id, wrong, null, default);

        await Assert.That(done.Failure).IsEqualTo(BlobFailure.HashMismatch);
        await Assert.That(_meta.Blobs.Count).IsEqualTo(0);
        await Assert.That(_meta.Uploads.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_blocked_file_leaves_a_blocked_row_and_no_bytes_or_charge()
    {
        _scanner.Infected = true;
        var hash = Hash(Data);
        await UploadAllAsync(Data, hash);

        var done = await Service().CompleteAsync(_account.Id, _device, _account.Id, hash, null, default);

        await Assert.That(done.Value!.State).IsEqualTo(BlobStates.Blocked);
        await Assert.That(done.Value.StorageKey).IsEqualTo(string.Empty);
        await Assert.That(_account.StorageBytes).IsEqualTo(0L);
        await Assert.That(_log.Warnings.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Completing_with_parts_missing_is_incomplete_and_a_restart_lists_what_arrived()
    {
        var hash = Hash(Data);
        await Service().StartAsync(_account.Id, _device, _account.Id, hash, Data.Length, default);
        await Service().PutPartAsync(_account.Id, _account.Id, hash, 1, new MemoryStream(Data[4..8]), default);

        var done = await Service().CompleteAsync(_account.Id, _device, _account.Id, hash, null, default);
        var again = await Service().StartAsync(_account.Id, _device, _account.Id, hash, Data.Length, default);

        await Assert.That(done.Failure).IsEqualTo(BlobFailure.Incomplete);
        await Assert.That(again.Value!.Received.Single()).IsEqualTo(1);
        await Assert.That(again.Value.PartCount).IsEqualTo(4);
    }

    [Test]
    public async Task A_wrong_sized_part_is_refused()
    {
        var hash = Hash(Data);
        await Service().StartAsync(_account.Id, _device, _account.Id, hash, Data.Length, default);

        var result = await Service().PutPartAsync(_account.Id, _account.Id, hash, 0, new MemoryStream(Data[..3]), default);

        await Assert.That(result).IsEqualTo(BlobFailure.BadPart);
    }

    [Test]
    public async Task Starting_over_the_quota_fails_and_is_audited()
    {
        _limits.AccountQuotaBytes = 5;

        var start = await Service().StartAsync(_account.Id, _device, _account.Id, Hash(Data), Data.Length, default);

        await Assert.That(start.Failure).IsEqualTo(BlobFailure.Quota);
        await Assert.That(_meta.Audits.Single().Kind).IsEqualTo(AuditKinds.Quota);
    }

    [Test]
    public async Task A_bad_hash_or_oversize_blob_is_refused_at_start()
    {
        var badHash = await Service().StartAsync(_account.Id, _device, _account.Id, "XYZ", 1, default);
        var huge = await Service().StartAsync(_account.Id, _device, _account.Id, Hash(Data), _options.MaxBlobBytes + 1, default);

        await Assert.That(badHash.Failure).IsEqualTo(BlobFailure.InvalidHash);
        await Assert.That(huge.Failure).IsEqualTo(BlobFailure.TooLarge);
    }

    [Test]
    public async Task The_sweep_removes_an_unreferenced_blob_after_the_grace_period_and_gives_the_bytes_back()
    {
        var hash = Hash(Data);
        await UploadAllAsync(Data, hash);
        var blob = (await Service().CompleteAsync(_account.Id, _device, _account.Id, hash, null, default)).Value!;

        var first = await Service().SweepAsync(default);
        await Assert.That(first.Blobs).IsEqualTo(0);
        await Assert.That(_meta.Blobs.Single().UnreferencedSince).IsNotNull();

        _clock.Now = T0.Add(_options.UnreferencedGrace).AddMinutes(1);
        var second = await Service().SweepAsync(default);

        await Assert.That(second.Blobs).IsEqualTo(1);
        await Assert.That(_meta.Blobs.Count).IsEqualTo(0);
        await Assert.That(_account.StorageBytes).IsEqualTo(0L);
        await Assert.That(_bytes.Objects.ContainsKey(blob.StorageKey)).IsFalse();
    }

    [Test]
    public async Task The_sweep_keeps_a_blob_a_live_attachment_still_names()
    {
        var hash = Hash(Data);
        await UploadAllAsync(Data, hash);
        await Service().CompleteAsync(_account.Id, _device, _account.Id, hash, null, default);
        _meta.Entities.Add(new SyncEntityRow
        {
            AccountId = _account.Id, Kind = "attachment", EntityKey = "a1",
            Groups = SyncJson.WriteGroups(new Dictionary<string, SyncGroupState>
            {
                ["file"] = new(Hlc.Create(1, 0, Guid.NewGuid()), new SyncGroupValues(new Dictionary<string, object?> { ["Sha256"] = hash })),
            }),
        });

        _clock.Now = T0.Add(_options.UnreferencedGrace).AddDays(1);
        var swept = await Service().SweepAsync(default);

        await Assert.That(swept.Blobs).IsEqualTo(0);
        await Assert.That(_meta.Blobs.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Stale_uploads_are_discarded_with_their_parts()
    {
        var hash = Hash(Data);
        await Service().StartAsync(_account.Id, _device, _account.Id, hash, Data.Length, default);
        await Service().PutPartAsync(_account.Id, _account.Id, hash, 0, new MemoryStream(Data[..4]), default);

        _clock.Now = T0.Add(_options.UploadExpiry).AddMinutes(1);
        var swept = await Service().SweepAsync(default);

        await Assert.That(swept.Uploads).IsEqualTo(1);
        await Assert.That(_meta.Uploads.Count).IsEqualTo(0);
        await Assert.That(_bytes.Objects.Count).IsEqualTo(0);
    }
}

internal static class Utf8Extensions
{
    public static byte[] u8(this string value) => System.Text.Encoding.UTF8.GetBytes(value);
}
