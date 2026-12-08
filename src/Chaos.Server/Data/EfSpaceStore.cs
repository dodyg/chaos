using Chaos.Server.Api;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Chaos.Server.Data;

/// <summary>EF Core / PostgreSQL adapter for the reads of <see cref="ISpaceReads"/>.</summary>
public class EfSpaceReads(ChaosDbContext db) : ISpaceReads
{
    protected ChaosDbContext Db { get; } = db;

    public async Task<SpaceMember?> CurrentMemberAsync(Guid accountId, Guid spaceId, CancellationToken ct) =>
        await Db.SpaceMembers.SingleOrDefaultAsync(m => m.SpaceId == spaceId && m.AccountId == accountId
            && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt == null
            && Db.SyncStreams.Any(s => s.Id == spaceId && s.DeletedAt == null), ct);

    public Task<List<MemberDto>> ListMembersAsync(Guid spaceId, CancellationToken ct) =>
        Db.SpaceMembers.AsNoTracking().Where(m => m.SpaceId == spaceId).OrderBy(m => m.JoinedAt)
            .Select(m => new MemberDto(m.MemberId, m.DisplayName, m.Role, m.MemberKind, m.JoinedAt, m.RemovedAt))
            .ToListAsync(ct);

    public Task<List<InviteDto>> ListInvitesAsync(Guid spaceId, CancellationToken ct) =>
        Db.SpaceInvites.AsNoTracking().Where(i => i.SpaceId == spaceId).OrderByDescending(i => i.CreatedAt)
            .Select(i => new InviteDto(i.Id, i.Email, i.Role, i.CreatedAt, i.ExpiresAt, i.MaxUses, i.Uses, i.RevokedAt))
            .ToListAsync(ct);

    public Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) =>
        Db.SyncEntities.AsNoTracking().Where(e => e.AccountId == spaceId && e.Kind == "space")
            .Select(e => e.Groups).FirstOrDefaultAsync(ct);

    public Task RevokeInviteAsync(Guid inviteId, DateTimeOffset now, CancellationToken ct) =>
        Db.SpaceInvites.Where(i => i.Id == inviteId).ExecuteUpdateAsync(s => s.SetProperty(i => i.RevokedAt, now), ct);

    public Task<long> MembershipVersionAsync(Guid accountId, CancellationToken ct) =>
        Db.Accounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.MembershipVersion).SingleAsync(ct);
}

/// <summary>One transaction per space operation, with the context's retry strategy.</summary>
public sealed class EfSpaceStore(ChaosDbContext db) : EfSpaceReads(db), ISpaceStore
{
    public Task<T> RunAsync<T>(Func<ISpaceSession, Task<T>> work, CancellationToken ct)
    {
        var strategy = Db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            Db.ChangeTracker.Clear();
            await using var transaction = await Db.Database.BeginTransactionAsync(ct);
            return await work(new EfSpaceSession(Db, transaction));
        });
    }
}

public sealed class EfSpaceSession(ChaosDbContext db, IDbContextTransaction transaction) : EfSpaceReads(db), ISpaceSession
{
    private readonly EfSyncStreamStore _streams = new(db);
    private readonly EfAttachmentStore _attachments = new(db);

    // ---- ISyncStreamStore
    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) => _streams.FindEntityAsync(stream, kind, key, ct);
    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => _streams.StreamAsync(id, ct);
    public void AddEntity(SyncEntityRow row) => _streams.AddEntity(row);
    public void AddChange(SyncChangeRow row) => _streams.AddChange(row);
    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) => _streams.LiveRowsAsync(stream, kind, keySuffix, ct);
    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => _streams.DeviceBelongsToAsync(deviceId, accountId, ct);
    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => _streams.IsLiveEditorAsync(spaceId, memberId, ct);

    // ---- IAttachmentStore
    public Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) => _attachments.FindBindingAsync(stream, attachmentId, ct);
    public void RemoveBinding(AttachmentBlobBinding binding) => _attachments.RemoveBinding(binding);
    public void AddBinding(AttachmentBlobBinding binding) => _attachments.AddBinding(binding);
    public Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) => _attachments.FindBlobAsync(stream, sha256, ct);
    public void AddBlob(BlobRow blob) => _attachments.AddBlob(blob);

    // ---- locks
    public async Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) =>
        await Db.Accounts.FromSqlInterpolated($"""SELECT * FROM "Accounts" WHERE "Id" = {accountId} FOR UPDATE""").SingleOrDefaultAsync(ct);

    public Task<Account?> FindAccountAsync(Guid accountId, CancellationToken ct) =>
        Db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId, ct);

    public async Task<SyncStream?> LockSpaceStreamAsync(Guid spaceId, StreamDeletion deletion, CancellationToken ct)
    {
        var rows = deletion switch
        {
            StreamDeletion.Deleted => await Db.SyncStreams.FromSqlInterpolated($"""
                SELECT * FROM "SyncStreams" WHERE "Id" = {spaceId} AND "DeletedAt" IS NOT NULL FOR UPDATE
                """).ToListAsync(ct),
            StreamDeletion.NotDeleted => await Db.SyncStreams.FromSqlInterpolated($"""
                SELECT * FROM "SyncStreams" WHERE "Id" = {spaceId} AND "DeletedAt" IS NULL FOR UPDATE
                """).ToListAsync(ct),
            _ => await Db.SyncStreams.FromSqlInterpolated($"""
                SELECT * FROM "SyncStreams" WHERE "Id" = {spaceId} FOR UPDATE
                """).ToListAsync(ct),
        };
        return rows.SingleOrDefault();
    }

    public Task<List<SyncStream>> LockStreamsAsync(Guid[] ids, CancellationToken ct) =>
        Db.SyncStreams.FromSqlInterpolated(
            $"""SELECT * FROM "SyncStreams" WHERE "Id" = ANY({ids}) ORDER BY "Id" FOR UPDATE""").ToListAsync(ct);

    public async Task LockMembersAsync(Guid spaceId, CancellationToken ct) =>
        await Db.SpaceMembers.FromSqlInterpolated($"""
            SELECT * FROM "SpaceMembers" WHERE "SpaceId" = {spaceId}
            ORDER BY "MemberId" FOR UPDATE
            """).ToListAsync(ct);

    public async Task<SpaceInvite?> LockInviteByHashAsync(byte[] tokenHash, CancellationToken ct) =>
        await Db.SpaceInvites.FromSqlInterpolated(
            $"""SELECT * FROM "SpaceInvites" WHERE "TokenHash" = {tokenHash} FOR UPDATE""").SingleOrDefaultAsync(ct);

    // ---- finds and staging
    public Task<SyncStream?> FindStreamAsync(Guid id, CancellationToken ct) =>
        Db.SyncStreams.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);

    public void AddStream(SyncStream stream) => Db.SyncStreams.Add(stream);

    public void AddMember(SpaceMember member) => Db.SpaceMembers.Add(member);

    public void AddInvite(SpaceInvite invite) => Db.SpaceInvites.Add(invite);

    public void AddAudit(AuditEvent audit) => Db.AuditEvents.Add(audit);

    public Task<SpaceMember?> FindMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Db.SpaceMembers.SingleOrDefaultAsync(m => m.SpaceId == spaceId && m.MemberId == memberId, ct);

    public Task<SpaceMember?> FindLiveMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Db.SpaceMembers.SingleOrDefaultAsync(m => m.SpaceId == spaceId && m.MemberId == memberId && m.RemovedAt == null, ct);

    public Task<SpaceMember?> FindPersonAsync(Guid accountId, Guid spaceId, CancellationToken ct) =>
        Db.SpaceMembers.SingleOrDefaultAsync(m => m.SpaceId == spaceId && m.AccountId == accountId
            && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt == null, ct);

    public Task<int> CountOwnedSpacesAsync(Guid accountId, CancellationToken ct) =>
        Db.SpaceMembers.CountAsync(m => m.AccountId == accountId && m.Role == SpaceMember.OwnerRole && m.RemovedAt == null, ct);

    public Task<int> CountLiveOwnersAsync(Guid spaceId, CancellationToken ct) =>
        Db.SpaceMembers.CountAsync(m => m.SpaceId == spaceId && m.Role == SpaceMember.OwnerRole && m.RemovedAt == null, ct);

    public Task<int> CountLivePeopleAsync(Guid spaceId, CancellationToken ct) =>
        Db.SpaceMembers.CountAsync(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt == null, ct);

    public Task<bool> GitHubLoginTakenAsync(Guid spaceId, Guid exceptMember, string loweredLogin, CancellationToken ct) =>
        Db.SpaceMembers.AnyAsync(other => other.SpaceId == spaceId && other.MemberId != exceptMember && other.RemovedAt == null
            && other.GitHubLogin != null && other.GitHubLogin.ToLower() == loweredLogin, ct);

    public Task<int> CountOpenInvitesAsync(Guid spaceId, DateTimeOffset now, CancellationToken ct) =>
        Db.SpaceInvites.CountAsync(i => i.SpaceId == spaceId && i.RevokedAt == null
            && (i.ExpiresAt == null || i.ExpiresAt > now)
            && (i.MaxUses == null || i.Uses < i.MaxUses), ct);

    public Task<int> CountEmailInvitesSinceAsync(Guid accountId, DateTimeOffset since, CancellationToken ct) =>
        Db.SpaceInvites.CountAsync(i => i.Email != null
            && Db.SpaceMembers.Any(m => m.SpaceId == i.SpaceId && m.MemberId == i.CreatedByMemberId && m.AccountId == accountId)
            && i.CreatedAt >= since, ct);

    public Task<SpaceInvite?> FindInviteAsync(Guid spaceId, Guid inviteId, CancellationToken ct) =>
        Db.SpaceInvites.SingleOrDefaultAsync(i => i.SpaceId == spaceId && i.Id == inviteId, ct);

    public Task<List<Guid>> LiveMemberAccountsAsync(Guid spaceId, CancellationToken ct) =>
        Db.SpaceMembers.Where(m => m.SpaceId == spaceId && m.RemovedAt == null && m.AccountId != null)
            .Select(m => m.AccountId!.Value).ToListAsync(ct);

    public Task<bool> HasLoginAsync(Guid accountId, string email, CancellationToken ct) =>
        Db.AccountLogins.AsNoTracking().AnyAsync(l => l.AccountId == accountId && l.Email == email, ct);

    public Task<bool> ChangeLoggedAsync(Guid stream, Guid changeId, CancellationToken ct) =>
        Db.SyncChanges.AsNoTracking().AnyAsync(c => c.AccountId == stream && c.ChangeId == changeId, ct);

    public async Task<List<(Guid? ActorId, string Groups)>> SpaceWritesAsync(Guid spaceId, CancellationToken ct)
    {
        var rows = await Db.SyncChanges.AsNoTracking()
            .Where(c => c.AccountId == spaceId && c.Kind == "space" && c.EntityKey == spaceId.ToString("D") && c.Op == "upsert")
            .OrderByDescending(c => c.Seq)
            .Select(c => new { c.ActorId, c.Groups })
            .ToListAsync(ct);
        return rows.Select(r => (r.ActorId, r.Groups)).ToList();
    }

    public Task<SyncEntityRow?> FindLiveContainerAsync(Guid stream, string key, CancellationToken ct) =>
        Db.SyncEntities.SingleOrDefaultAsync(e => e.AccountId == stream && e.Kind == "container" && e.EntityKey == key
            && e.PurgedAt == null && e.MovedTo == null, ct);

    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, CancellationToken ct) =>
        Db.SyncEntities.Where(e => e.AccountId == stream && e.PurgedAt == null && e.MovedTo == null).ToListAsync(ct);

    public Task<List<SyncEntityRow>> UnpurgedRowsAsync(Guid stream, CancellationToken ct) =>
        Db.SyncEntities.Where(e => e.AccountId == stream && e.PurgedAt == null).ToListAsync(ct);

    public async Task<HashSet<string>> UnpurgedKeysAsync(Guid stream, CancellationToken ct) =>
        (await Db.SyncEntities.AsNoTracking().Where(e => e.AccountId == stream && e.PurgedAt == null)
            .Select(e => e.EntityKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

    public Task BumpMembershipAsync(Guid accountId, CancellationToken ct) =>
        Db.Accounts.Where(a => a.Id == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.MembershipVersion, a => a.MembershipVersion + 1), ct);

    public Task SaveAsync(CancellationToken ct) => Db.SaveChangesAsync(ct);

    public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
}

/// <summary>Publishes a membership version to this instance's devices and to other instances through LISTEN/NOTIFY.</summary>
public sealed class EfMembershipNotifier(ChaosDbContext db, SyncBroadcaster broadcaster) : IMembershipNotifier
{
    public async Task NotifyMembershipAsync(Guid accountId, long version, CancellationToken ct)
    {
        broadcaster.PublishMembership(accountId, version);
        var payload = SyncNotificationListener.Payload(accountId, version);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_notify({SyncNotificationListener.MembershipChannel}, {payload})", CancellationToken.None);
    }
}
