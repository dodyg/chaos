using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Chaos.Server.Data;

/// <summary>EF Core / PostgreSQL adapter for <see cref="IAccountDeletionStore"/>: one transaction with the context's retry strategy.</summary>
public sealed class EfAccountDeletionStore(ChaosDbContext db) : IAccountDeletionStore
{
    public async Task<AccountBrief?> BriefAsync(Guid accountId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var row = await db.Accounts.AsNoTracking().Where(a => a.Id == accountId)
            .Select(a => new { a.PrimaryEmail, a.ProfileId }).FirstOrDefaultAsync(ct);
        return row is null ? null : new AccountBrief(row.PrimaryEmail, row.ProfileId);
    }

    public Task<T> RunAsync<T>(Func<IAccountDeletionSession, Task<T>> work, CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            return await work(new EfAccountDeletionSession(db, transaction));
        });
    }
}

public sealed class EfAccountDeletionSession(ChaosDbContext db, IDbContextTransaction transaction) : IAccountDeletionSession
{
    private readonly EfSyncStreamStore _streams = new(db);

    // ---- ISyncStreamStore
    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) => _streams.FindEntityAsync(stream, kind, key, ct);
    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => _streams.StreamAsync(id, ct);
    public void AddEntity(SyncEntityRow row) => _streams.AddEntity(row);
    public void AddChange(SyncChangeRow row) => _streams.AddChange(row);
    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) => _streams.LiveRowsAsync(stream, kind, keySuffix, ct);
    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => _streams.DeviceBelongsToAsync(deviceId, accountId, ct);
    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => _streams.IsLiveEditorAsync(spaceId, memberId, ct);

    public Task<List<Guid>> MemberSpaceIdsAsync(Guid accountId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(m => m.AccountId == accountId).Select(m => m.SpaceId).Distinct().Order().ToListAsync(ct);

    public async Task LockSpacesAsync(Guid[] spaceIds, CancellationToken ct)
    {
        await db.SyncStreams.FromSqlInterpolated($"""
            SELECT * FROM "SyncStreams" WHERE "Id" = ANY({spaceIds}) ORDER BY "Id" FOR UPDATE
            """).ToListAsync(ct);
        await db.SpaceMembers.FromSqlInterpolated($"""
            SELECT * FROM "SpaceMembers" WHERE "SpaceId" = ANY({spaceIds})
            ORDER BY "SpaceId", "MemberId" FOR UPDATE
            """).ToListAsync(ct);
    }

    public async Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) =>
        await db.Accounts.FromSqlInterpolated($"""SELECT * FROM "Accounts" WHERE "Id" = {accountId} FOR UPDATE""").SingleOrDefaultAsync(ct);

    public Task<List<SpaceMember>> PersonMembershipsAsync(Guid accountId, CancellationToken ct) =>
        db.SpaceMembers.Where(m => m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind)
            .OrderBy(m => m.SpaceId).ThenBy(m => m.MemberId).ToListAsync(ct);

    public Task<List<SpaceMember>> LivePeersAsync(Guid spaceId, Guid exceptAccount, CancellationToken ct) =>
        db.SpaceMembers.Where(m => m.SpaceId == spaceId && m.RemovedAt == null && m.AccountId != exceptAccount).ToListAsync(ct);

    public Task<List<StaleUpload>> UploadsInStreamAsync(Guid streamId, CancellationToken ct) =>
        db.BlobUploads.AsNoTracking().Where(u => u.StreamId == streamId)
            .Select(u => new StaleUpload(u.AccountId, u.StreamId, u.Sha256)).ToListAsync(ct);

    public async Task DeleteSpaceAsync(Guid spaceId, CancellationToken ct)
    {
        await db.SyncStreams.Where(s => s.Id == spaceId).ExecuteDeleteAsync(ct);
        // The database cascade removed these rows. Do not let EF's tracked relationship fix-up
        // issue updates for member rows that no longer exist when the account is removed.
        foreach (var tracked in db.ChangeTracker.Entries<SpaceMember>().Where(e => e.Entity.SpaceId == spaceId).ToList())
        {
            tracked.State = EntityState.Detached;
        }
        foreach (var tracked in db.ChangeTracker.Entries<SyncStream>().Where(e => e.Entity.Id == spaceId).ToList())
        {
            tracked.State = EntityState.Detached;
        }
    }

    public Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().Where(e => e.AccountId == spaceId && e.Kind == "space")
            .Select(e => (string?)e.Groups).FirstOrDefaultAsync(ct);

    public async Task RemoveAccountAsync(Account account, string primaryEmail, CancellationToken ct)
    {
        var subject = account.Id.ToString("D");
        await db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken>()
            .Where(t => t.Subject == subject).ExecuteDeleteAsync(ct);
        await db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization>()
            .Where(a => a.Subject == subject).ExecuteDeleteAsync(ct);
        await db.SyncStreams.Where(s => s.Id == account.Id).ExecuteDeleteAsync(ct);
        await db.EmailCodes.Where(c => c.Email == primaryEmail).ExecuteDeleteAsync(ct);
        db.Accounts.Remove(account);
    }

    public void AddAudit(AuditEvent audit) => db.AuditEvents.Add(audit);

    public Task<List<Guid>> LiveMemberAccountsAsync(Guid spaceId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(m => m.SpaceId == spaceId && m.RemovedAt == null && m.AccountId != null)
            .Select(m => m.AccountId!.Value).ToListAsync(ct);

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public Task CommitAsync(CancellationToken ct) => transaction.CommitAsync(ct);
}

/// <summary>Publishes a space stream's new head to the members' devices here and, through LISTEN/NOTIFY, on other instances.</summary>
public sealed class EfStreamPublisher(ChaosDbContext db, SyncBroadcaster broadcaster) : IStreamPublisher
{
    public async Task PublishAsync(Guid spaceId, long seq, IReadOnlyList<Guid> accounts, CancellationToken ct)
    {
        foreach (var account in accounts)
        {
            broadcaster.PublishStream(account, spaceId, seq);
        }

        var payload = SyncNotificationListener.Payload(spaceId, seq);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_notify({SyncNotificationListener.Channel}, {payload})", CancellationToken.None);
    }
}
