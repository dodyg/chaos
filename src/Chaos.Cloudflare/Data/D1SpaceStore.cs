using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Server.Api;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

/// <summary>The reads of <see cref="ISpaceReads"/> on D1. A subclass that keeps a unit of work adopts the rows it reads, so it sees its own changes.</summary>
internal class D1SpaceReads(CfD1Database database) : ISpaceReads
{
    protected CfD1Database Db { get; } = database;

    protected static string Json(IEnumerable<Guid> ids) => JsonSerializer.Serialize(ids.Select(id => id.ToString("D")).ToArray(), WorkerJsonContext.Default.StringArray);

    protected virtual SpaceMember Adopt(SpaceMember committed) => committed;

    protected virtual SpaceInvite Adopt(SpaceInvite committed) => committed;

    protected virtual SyncEntityRow Adopt(SyncEntityRow committed) => committed;

    protected virtual SyncStream Adopt(SyncStream committed) => committed;

    protected async Task<List<SpaceMember>> Members(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1).Select(D1WebReadStore.ToMember).Select(Adopt)];

    protected async Task<List<SpaceInvite>> Invites(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceInviteD1).Select(row => Adopt(new SpaceInvite
        {
            Id = Guid.Parse(row.Id), SpaceId = Guid.Parse(row.SpaceId), TokenHash = [.. row.TokenHash.Select(b => (byte)b)], Email = row.Email, Role = (short)row.Role,
            CreatedByMemberId = Guid.Parse(row.CreatedByMemberId), CreatedAt = D1Convert.At(row.CreatedAt), ExpiresAt = D1Convert.At(row.ExpiresAt), RevokedAt = D1Convert.At(row.RevokedAt),
            MaxUses = row.MaxUses is { } uses ? (int)uses : null, Uses = (int)row.Uses, LastUsedAt = D1Convert.At(row.LastUsedAt),
        }))];

    protected async Task<List<SyncEntityRow>> Rows(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SyncEntityRowD1).Select(D1WebReadStore.ToRow).Select(Adopt)];

    protected static async Task<long> Count(CfD1PreparedStatement statement) =>
        (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.ValueRow) is { Count: > 0 } rows ? rows[0].Value : 0;

    public async Task<SpaceMember?> CurrentMemberAsync(Guid accountId, Guid spaceId, CancellationToken ct) =>
        (await Members(D1Queries.SpaceCurrentMemberStatement(Db, spaceId, accountId))).FirstOrDefault();

    public async Task<List<MemberDto>> ListMembersAsync(Guid spaceId, CancellationToken ct) =>
        [.. (await Members(D1Queries.SpaceMembersOfStatement(Db, spaceId))).Select(m => new MemberDto(m.MemberId, m.DisplayName, m.Role, m.MemberKind, m.JoinedAt, m.RemovedAt))];

    public async Task<List<InviteDto>> ListInvitesAsync(Guid spaceId, CancellationToken ct) =>
        [.. (await Invites(D1Queries.SpaceInvitesOfStatement(Db, spaceId))).Select(i => new InviteDto(i.Id, i.Email, i.Role, i.CreatedAt, i.ExpiresAt, i.MaxUses, i.Uses, i.RevokedAt))];

    public async Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) =>
        (await D1Queries.SpaceGroupsOfStatement(Db, spaceId).AllAsync()).DeserializeResults(D1JsonContext.Default.TextRow) is { Count: > 0 } rows ? rows[0].Value : null;

    public async Task RevokeInviteAsync(Guid inviteId, DateTimeOffset now, CancellationToken ct) =>
        await D1Queries.SpaceRevokeInviteStatement(Db, D1Convert.Ms(now), inviteId).RunAsync();

    public async Task<long> MembershipVersionAsync(Guid accountId, CancellationToken ct) => await Count(D1Queries.SpaceMembershipVersionOfStatement(Db, accountId));
}

/// <summary>
/// <see cref="ISpaceStore"/> on D1. A space operation reads committed rows, changes them in memory, and commits one batch (new streams first, moved
/// stream heads guarded, then members, invites, the account's membership version, audit rows and the stream rows and changes). When a guard fails the
/// work runs again from fresh reads. The unit is shared with <c>ServerChangeWriter</c>, which writes through it as it does through the EF store.
/// </summary>
internal sealed class D1SpaceStore(D1SpaceUnit unit) : D1SpaceReads(unit.Database), ISpaceStore
{
    private const int Attempts = 8;

    public async Task<T> RunAsync<T>(Func<ISpaceSession, Task<T>> work, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            unit.Begin();
            try
            {
                return await work(unit);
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

/// <summary><see cref="ISpaceSession"/> on D1: one object per request that is also the <see cref="ISyncStreamStore"/> of the change writer.</summary>
internal sealed class D1SpaceUnit(CfD1Database database) : D1SpaceReads(database), ISpaceSession
{
    public CfD1Database Database => Db;

    private D1SyncPushSession _inner = new(database);
    private readonly Dictionary<(Guid, Guid), (SpaceMember Member, string Signature, bool Added)> _members = [];
    private readonly Dictionary<Guid, (SpaceInvite Invite, string Signature, bool Added)> _invites = [];
    private readonly Dictionary<Guid, (Account Account, long Original)> _accounts = [];
    private readonly List<AuditEvent> _audits = [];
    private readonly List<CfD1PreparedStatement> _trailing = [];
    private readonly Dictionary<Guid, (AgentRow Agent, string Signature, bool Added)> _agents = [];

    public void Begin()
    {
        _inner = new D1SyncPushSession(Db);
        _members.Clear();
        _invites.Clear();
        _accounts.Clear();
        _audits.Clear();
        _agents.Clear();
        _trailing.Clear();
    }

    private static string Sign(SpaceMember m) => $"{m.Role}|{m.RemovedAt?.UtcTicks}|{m.DisplayName}|{m.GitHubLogin}|{m.AccountId}|{m.JoinedAt.UtcTicks}|{m.InvitedByMemberId}|{m.AllowedContainers}";

    private static string Sign(SpaceInvite i) => $"{i.Uses}|{i.RevokedAt?.UtcTicks}|{i.LastUsedAt?.UtcTicks}";

    protected override SpaceMember Adopt(SpaceMember committed)
    {
        if (_members.TryGetValue((committed.SpaceId, committed.MemberId), out var known))
        {
            return known.Member;
        }

        _members[(committed.SpaceId, committed.MemberId)] = (committed, Sign(committed), false);
        return committed;
    }

    protected override SpaceInvite Adopt(SpaceInvite committed)
    {
        if (_invites.TryGetValue(committed.Id, out var known))
        {
            return known.Invite;
        }

        _invites[committed.Id] = (committed, Sign(committed), false);
        return committed;
    }

    protected override SyncEntityRow Adopt(SyncEntityRow committed) => _inner.Track(committed);

    protected override SyncStream Adopt(SyncStream committed) => _inner.TrackStream(committed);

    private async Task<SyncStream?> Stream(CfD1PreparedStatement statement) =>
        (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SyncStreamD1).Select(D1SyncReadStore.ToStream).Select(Adopt).FirstOrDefault();

    // ---- ISyncStreamStore and IAttachmentStore: the inner unit holds the entity rows, changes and attachment bindings.
    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) => _inner.FindEntityAsync(stream, kind, key, ct);
    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => _inner.StreamAsync(id, ct);
    public void AddEntity(SyncEntityRow row) => _inner.AddEntity(row);
    public void AddChange(SyncChangeRow row) => _inner.AddChange(row);
    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) => _inner.LiveRowsAsync(stream, kind, keySuffix, ct);
    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => _inner.DeviceBelongsToAsync(deviceId, accountId, ct);
    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => _inner.IsLiveEditorAsync(spaceId, memberId, ct);
    public Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) => _inner.FindBindingAsync(stream, attachmentId, ct);
    public void RemoveBinding(AttachmentBlobBinding binding) => _inner.RemoveBinding(binding);
    public void AddBinding(AttachmentBlobBinding binding) => _inner.AddBinding(binding);
    public Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) => _inner.FindBlobAsync(stream, sha256, ct);
    public void AddBlob(BlobRow blob) => _inner.AddBlob(blob);

    // ---- accounts and streams (reads: D1 has no row lock, the guarded batch is the order)
    public async Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => await FindAccountAsync(accountId, ct);

    public async Task<Account?> FindAccountAsync(Guid accountId, CancellationToken ct)
    {
        if (_accounts.TryGetValue(accountId, out var known))
        {
            return known.Account;
        }

        var account = await new D1AccountStore(Db).FindLiveAsync(accountId, ct);
        if (account is not null)
        {
            _accounts[accountId] = (account, account.MembershipVersion);
        }

        return account;
    }

    public Task<SyncStream?> LockSpaceStreamAsync(Guid spaceId, StreamDeletion deletion, CancellationToken ct) =>
        Stream(D1Queries.SpaceStreamWhereStatement(Db, spaceId, (long)deletion));

    public async Task<List<SyncStream>> LockStreamsAsync(Guid[] ids, CancellationToken ct)
    {
        var rows = (await D1Queries.StreamsInStatement(Db, Json(ids)).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncStreamD1);
        return [.. rows.Select(D1SyncReadStore.ToStream).Select(Adopt).OrderBy(stream => stream.Id)];
    }

    public Task LockMembersAsync(Guid spaceId, CancellationToken ct) => Task.CompletedTask;

    public async Task<SyncStream?> FindStreamAsync(Guid id, CancellationToken ct)
    {
        var rows = (await D1Queries.FindStreamStatement(Db, id).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncStreamD1);
        return rows.Count == 0 ? null : D1SyncReadStore.ToStream(rows[0]);
    }

    public void AddStream(SyncStream stream) => _inner.AddStream(stream);

    public void AddMember(SpaceMember member) => _members[(member.SpaceId, member.MemberId)] = (member, Sign(member), true);

    public void AddInvite(SpaceInvite invite) => _invites[invite.Id] = (invite, Sign(invite), true);

    // ---- agents (CF13): tracked like members, written before them
    private static string Sign(AgentRow a) => $"{a.Name}|{a.PausedAt?.UtcTicks}|{a.RemovedAt?.UtcTicks}|{a.RateWindowStart?.UtcTicks}|{a.AddsInWindow}|{a.ClaimsInWindow}|{a.ClientId}";

    internal SpaceMember AdoptMember(SpaceMember committed) => Adopt(committed);

    internal SyncEntityRow AdoptEntity(SyncEntityRow committed) => Adopt(committed);

    internal AgentRow AdoptAgent(AgentRow committed)
    {
        if (_agents.TryGetValue(committed.Id, out var known))
        {
            return known.Agent;
        }

        _agents[committed.Id] = (committed, Sign(committed), false);
        return committed;
    }

    internal void AddAgent(AgentRow agent) => _agents[agent.Id] = (agent, Sign(agent), true);

    public void AddAudit(AuditEvent audit) => _audits.Add(audit);

    /// <summary>A statement that runs last in the commit batch (the deletes of an account removal, after every row change that names what they delete).</summary>
    internal void AddTrailing(CfD1PreparedStatement statement) => _trailing.Add(statement);

    public async Task<SpaceMember?> FindMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        _members.TryGetValue((spaceId, memberId), out var known) ? known.Member : (await Members(D1Queries.SpaceMemberByKeyStatement(Db, spaceId, memberId))).FirstOrDefault();

    public async Task<SpaceMember?> FindLiveMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        await FindMemberAsync(spaceId, memberId, ct) is { RemovedAt: null } member ? member : null;

    public async Task<SpaceMember?> FindPersonAsync(Guid accountId, Guid spaceId, CancellationToken ct) =>
        _members.Values.Select(entry => entry.Member).FirstOrDefault(m => m.SpaceId == spaceId && m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null)
        ?? (await Members(D1Queries.SpacePersonOfAccountStatement(Db, accountId, spaceId))).FirstOrDefault();

    public async Task<int> CountOwnedSpacesAsync(Guid accountId, CancellationToken ct) => (int)await Count(D1Queries.SpaceOwnedCountStatement(Db, accountId));

    public async Task<int> CountLiveOwnersAsync(Guid spaceId, CancellationToken ct) => (int)await Count(D1Queries.SpaceLiveOwnerCountStatement(Db, spaceId));

    public async Task<int> CountLivePeopleAsync(Guid spaceId, CancellationToken ct) => (int)await Count(D1Queries.SpaceLivePeopleCountStatement(Db, spaceId));

    public async Task<bool> GitHubLoginTakenAsync(Guid spaceId, Guid exceptMember, string loweredLogin, CancellationToken ct) =>
        await Count(D1Queries.SpaceGitHubLoginTakenStatement(Db, spaceId, exceptMember, loweredLogin)) != 0;

    public async Task<int> CountOpenInvitesAsync(Guid spaceId, DateTimeOffset now, CancellationToken ct) => (int)await Count(D1Queries.SpaceOpenInviteCountStatement(Db, spaceId, D1Convert.Ms(now)));

    public async Task<int> CountEmailInvitesSinceAsync(Guid accountId, DateTimeOffset since, CancellationToken ct) => (int)await Count(D1Queries.SpaceEmailInvitesSinceStatement(Db, accountId, D1Convert.Ms(since)));

    public async Task<SpaceInvite?> FindInviteAsync(Guid spaceId, Guid inviteId, CancellationToken ct) =>
        _invites.TryGetValue(inviteId, out var known) ? known.Invite : (await Invites(D1Queries.SpaceInviteByKeyStatement(Db, spaceId, inviteId))).FirstOrDefault();

    public async Task<SpaceInvite?> LockInviteByHashAsync(byte[] tokenHash, CancellationToken ct) =>
        (await Invites(D1Queries.SpaceInviteByHashStatement(Db, Convert.ToHexString(tokenHash)))).FirstOrDefault();

    public async Task<List<Guid>> LiveMemberAccountsAsync(Guid spaceId, CancellationToken ct) =>
        [.. (await D1Queries.SpaceLiveMemberAccountsStatement(Db, spaceId).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];

    public async Task<bool> HasLoginAsync(Guid accountId, string email, CancellationToken ct) => await Count(D1Queries.SpaceHasLoginStatement(Db, accountId, email)) != 0;

    public Task<bool> ChangeLoggedAsync(Guid stream, Guid changeId, CancellationToken ct) => _inner.ChangeLoggedAsync(stream, changeId, ct);

    public async Task<List<(Guid? ActorId, string Groups)>> SpaceWritesAsync(Guid spaceId, CancellationToken ct) =>
        [.. (await D1Queries.SpaceWritesStatement(Db, spaceId, spaceId.ToString("D")).AllAsync()).DeserializeResults(D1JsonContext.Default.ActorGroupsRow).Select(row => (D1Convert.Id(row.ActorId), row.Groups))];

    public async Task<SyncEntityRow?> FindLiveContainerAsync(Guid stream, string key, CancellationToken ct) =>
        (await Rows(D1Queries.SpaceLiveContainerStatement(Db, stream, key))).FirstOrDefault();

    public async Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, CancellationToken ct) => await Rows(D1Queries.SpaceLiveRowsStatement(Db, stream));

    public async Task<List<SyncEntityRow>> UnpurgedRowsAsync(Guid stream, CancellationToken ct) => await Rows(D1Queries.SpaceUnpurgedRowsStatement(Db, stream));

    public async Task<HashSet<string>> UnpurgedKeysAsync(Guid stream, CancellationToken ct) =>
        (await D1Queries.SpaceUnpurgedKeysStatement(Db, stream).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>Adds one to the membership version at once, as the PostgreSQL adapter does, so a device that polls sees it even if the unit then fails.</summary>
    public async Task BumpMembershipAsync(Guid accountId, CancellationToken ct) => await D1Queries.SpaceBumpMembershipStatement(Db, 1, accountId).RunAsync();

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    public async Task CommitAsync(CancellationToken ct)
    {
        var statements = new List<CfD1PreparedStatement>();
        _inner.AddStreamStatements(statements);
        foreach (var (agent, signature, added) in _agents.Values)
        {
            if (added)
            {
                statements.Add(D1Queries.InsertAgentRowStatement(Db, agent));
            }
            else if (Sign(agent) != signature)
            {
                statements.Add(D1Queries.UpdateAgentRowStatement(Db, agent));
            }
        }

        foreach (var (member, signature, added) in _members.Values)
        {
            if (added)
            {
                statements.Add(D1Queries.InsertSpaceMemberStatement(Db, member));
            }
            else if (Sign(member) != signature)
            {
                statements.Add(D1Queries.UpdateSpaceMemberStatement(Db, member));
            }
        }

        foreach (var (invite, signature, added) in _invites.Values)
        {
            if (added)
            {
                statements.Add(D1Queries.InsertSpaceInviteStatement(Db, invite));
            }
            else if (Sign(invite) != signature)
            {
                statements.Add(D1Queries.UpdateSpaceInviteStatement(Db, invite));
            }
        }

        foreach (var (account, original) in _accounts.Values.Where(entry => entry.Account.MembershipVersion != entry.Original))
        {
            statements.Add(D1Queries.SpaceBumpMembershipStatement(Db, account.MembershipVersion - original, account.Id));
        }

        statements.AddRange(_audits.Select(audit => D1Queries.InsertAuditEventStatement(Db, audit)));
        _inner.AddRowStatements(statements);
        statements.AddRange(_trailing);
        await D1SyncPushSession.Commit(Db, statements);
    }
}
