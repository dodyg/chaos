using System.Globalization;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Realtime;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

/// <summary><see cref="IAccountDeletionStore"/> on D1: the session is the space unit of work, and the deletes ride at the end of its one batch.</summary>
internal sealed class D1AccountDeletionStore(CfD1Database db, D1SpaceUnit unit) : IAccountDeletionStore
{
    private const int Attempts = 8;
    private readonly D1AccountDeletionSession _session = new(db, unit);

    public async Task<AccountBrief?> BriefAsync(Guid accountId, CancellationToken ct) =>
        await new D1AccountStore(db).FindLiveAsync(accountId, ct) is { } account ? new AccountBrief(account.PrimaryEmail, account.ProfileId) : null;

    public async Task<T> RunAsync<T>(Func<IAccountDeletionSession, Task<T>> work, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            unit.Begin();
            try
            {
                return await work(_session);
            }
            catch (D1CommitConflictException) when (attempt < Attempts)
            {
                await Task.Yield();
            }
            catch (D1CommitConflictException)
            {
                throw new PushBusyException();
            }
        }
    }
}

internal sealed class D1AccountDeletionSession(CfD1Database db, D1SpaceUnit unit) : IAccountDeletionSession
{
    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) => unit.FindEntityAsync(stream, kind, key, ct);
    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => unit.StreamAsync(id, ct);
    public void AddEntity(SyncEntityRow row) => unit.AddEntity(row);
    public void AddChange(SyncChangeRow row) => unit.AddChange(row);
    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) => unit.LiveRowsAsync(stream, kind, keySuffix, ct);
    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => unit.DeviceBelongsToAsync(deviceId, accountId, ct);
    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => unit.IsLiveEditorAsync(spaceId, memberId, ct);

    public async Task<List<Guid>> MemberSpaceIdsAsync(Guid accountId, CancellationToken ct) =>
        [.. (await D1Queries.DeletionMemberSpaceIdsStatement(db, accountId).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];

    // Nothing is locked: the unit reads committed rows and its batch is guarded, so a change that raced this one makes the commit retry.
    public Task LockSpacesAsync(Guid[] spaceIds, CancellationToken ct) => Task.CompletedTask;

    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => unit.LockAccountAsync(accountId, ct);

    public async Task<List<SpaceMember>> PersonMembershipsAsync(Guid accountId, CancellationToken ct) =>
        [.. (await D1Queries.DeletionPersonMembershipsStatement(db, accountId).AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1).Select(D1WebReadStore.ToMember).Select(unit.AdoptMember)];

    public async Task<List<SpaceMember>> LivePeersAsync(Guid spaceId, Guid exceptAccount, CancellationToken ct) =>
        [.. (await D1Queries.DeletionLivePeersStatement(db, spaceId, exceptAccount).AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1).Select(D1WebReadStore.ToMember)];

    public async Task<List<StaleUpload>> UploadsInStreamAsync(Guid streamId, CancellationToken ct) =>
        [.. (await D1Queries.DeletionUploadsInStreamStatement(db, streamId).AllAsync()).DeserializeResults(D1JsonContext.Default.StaleUploadRow)
            .Select(row => new StaleUpload(Guid.Parse(row.AccountId), Guid.Parse(row.StreamId), row.Sha256))];

    public Task DeleteSpaceAsync(Guid spaceId, CancellationToken ct)
    {
        unit.AddTrailing(D1Queries.DeletionDeleteStreamStatement(db, spaceId));
        return Task.CompletedTask;
    }

    public Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) => unit.SpaceGroupsAsync(spaceId, ct);

    public Task RemoveAccountAsync(Account account, string primaryEmail, CancellationToken ct)
    {
        // The account's devices, logins, agents, sessions, OAuth grants and its own streams go by the schema's cascades; member rows keep their place with no account.
        unit.AddTrailing(D1Queries.DeletionRememberTokensStatement(db, account.Id));
        unit.AddTrailing(D1Queries.DeletionDeleteEmailCodesStatement(db, primaryEmail));
        unit.AddTrailing(D1Queries.DeletionDeleteAccountStatement(db, account.Id));
        return Task.CompletedTask;
    }

    public void AddAudit(AuditEvent audit) => unit.AddAudit(audit);

    public Task<List<Guid>> LiveMemberAccountsAsync(Guid spaceId, CancellationToken ct) => unit.LiveMemberAccountsAsync(spaceId, ct);

    public Task SaveAsync(CancellationToken ct) => unit.SaveAsync(ct);

    public Task CommitAsync(CancellationToken ct) => unit.CommitAsync(ct);
}

/// <summary>Tells the members' account hubs that a space's head moved.</summary>
internal sealed class HubPublisher(CfEnv env) : IStreamPublisher
{
    public async Task PublishAsync(Guid spaceId, long seq, IReadOnlyList<Guid> accounts, CancellationToken ct)
    {
        foreach (var account in accounts)
        {
            try
            {
                await AccountHub.PublishStream(env, account, spaceId, seq);
            }
            catch (Exception error)
            {
                Console.WriteLine("hub: stream notification failed: " + error.GetType().Name);
            }
        }
    }
}
