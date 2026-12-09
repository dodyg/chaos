using Chaos.Server.Api;
using Chaos.Server.Data;
using Chaos.Server.Sync;

namespace Chaos.Server.Ports;

/// <summary>How the space service keeps this instance's and other instances' devices told about a membership change.</summary>
public interface IMembershipNotifier
{
    /// <summary>Publishes the account's new membership version in-process and to the other instances.</summary>
    Task NotifyMembershipAsync(Guid accountId, long version, CancellationToken ct);
}

/// <summary>What the agent service does for the space service: take an agent out of a space inside the caller's unit of work.</summary>
public interface ISpaceAgents
{
    Task<Sync.SpaceOperation<MemberDto>> RemoveFromSpaceAsync(SpaceMember remover, SpaceMember target, DateTimeOffset now, CancellationToken ct);
}

/// <summary>The reads the space service makes outside a unit of work, and the one write that must outlive a rolled-back one.</summary>
public interface ISpaceReads
{
    /// <summary>The caller's live person membership of a live space, or null. Tracked inside a unit of work.</summary>
    Task<SpaceMember?> CurrentMemberAsync(Guid accountId, Guid spaceId, CancellationToken ct);

    Task<List<MemberDto>> ListMembersAsync(Guid spaceId, CancellationToken ct);

    Task<List<InviteDto>> ListInvitesAsync(Guid spaceId, CancellationToken ct);

    /// <summary>The <c>Groups</c> JSON of the space's own entity row, or null.</summary>
    Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct);

    /// <summary>Turns an invite off after its email could not be sent. Takes effect even when the caller's unit of work is gone.</summary>
    Task RevokeInviteAsync(Guid inviteId, DateTimeOffset now, CancellationToken ct);

    Task<long> MembershipVersionAsync(Guid accountId, CancellationToken ct);
}

/// <summary>Runs one space operation as a single atomic unit: the adapter owns the transaction and any retry.</summary>
public interface ISpaceStore : ISpaceReads
{
    Task<T> RunAsync<T>(Func<ISpaceSession, Task<T>> work, CancellationToken ct);
}

public enum StreamDeletion
{
    Any,
    NotDeleted,
    Deleted,
}

/// <summary>Everything a space operation reads, locks and stages. <c>Lock*</c> calls hold the rows until the unit commits.</summary>
public interface ISpaceSession : ISpaceReads, ISyncStreamStore, IAttachmentStore
{
    Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct);

    /// <summary>The account row, tracked, without locking it.</summary>
    Task<Account?> FindAccountAsync(Guid accountId, CancellationToken ct);

    /// <summary>The space stream locked for update, or null when it is absent or its deletion state does not match.</summary>
    Task<SyncStream?> LockSpaceStreamAsync(Guid spaceId, StreamDeletion deletion, CancellationToken ct);

    /// <summary>Locks the streams in ID order and returns them.</summary>
    Task<List<SyncStream>> LockStreamsAsync(Guid[] ids, CancellationToken ct);

    Task LockMembersAsync(Guid spaceId, CancellationToken ct);

    /// <summary>The stream row without tracking, whatever its state, or null.</summary>
    Task<SyncStream?> FindStreamAsync(Guid id, CancellationToken ct);

    void AddStream(SyncStream stream);

    void AddMember(SpaceMember member);

    void AddInvite(SpaceInvite invite);

    void AddAudit(AuditEvent audit);

    /// <summary>The member row (live or removed), tracked.</summary>
    Task<SpaceMember?> FindMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct);

    /// <summary>The live member row, tracked.</summary>
    Task<SpaceMember?> FindLiveMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct);

    /// <summary>The live person membership of the account in the space, tracked, whatever the space's state.</summary>
    Task<SpaceMember?> FindPersonAsync(Guid accountId, Guid spaceId, CancellationToken ct);

    Task<int> CountOwnedSpacesAsync(Guid accountId, CancellationToken ct);

    Task<int> CountLiveOwnersAsync(Guid spaceId, CancellationToken ct);

    Task<int> CountLivePeopleAsync(Guid spaceId, CancellationToken ct);

    /// <summary>True when another live member of the space already uses the GitHub login (compared case-insensitively).</summary>
    Task<bool> GitHubLoginTakenAsync(Guid spaceId, Guid exceptMember, string loweredLogin, CancellationToken ct);

    Task<int> CountOpenInvitesAsync(Guid spaceId, DateTimeOffset now, CancellationToken ct);

    /// <summary>Email invites the account's memberships created since <paramref name="since"/>.</summary>
    Task<int> CountEmailInvitesSinceAsync(Guid accountId, DateTimeOffset since, CancellationToken ct);

    Task<SpaceInvite?> FindInviteAsync(Guid spaceId, Guid inviteId, CancellationToken ct);

    Task<SpaceInvite?> LockInviteByHashAsync(byte[] tokenHash, CancellationToken ct);

    /// <summary>The accounts of the space's live members that have one.</summary>
    Task<List<Guid>> LiveMemberAccountsAsync(Guid spaceId, CancellationToken ct);

    Task<bool> HasLoginAsync(Guid accountId, string email, CancellationToken ct);

    Task<bool> ChangeLoggedAsync(Guid stream, Guid changeId, CancellationToken ct);

    /// <summary>The space entity's upsert changes, newest first: the actor and the groups JSON.</summary>
    Task<List<(Guid? ActorId, string Groups)>> SpaceWritesAsync(Guid spaceId, CancellationToken ct);

    /// <summary>The tracked, live (not purged, not moved) container row in the stream, or null.</summary>
    Task<SyncEntityRow?> FindLiveContainerAsync(Guid stream, string key, CancellationToken ct);

    /// <summary>Every tracked row of the stream that is neither purged nor moved.</summary>
    Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, CancellationToken ct);

    /// <summary>Tracked rows of the stream that are not purged, moved ones included.</summary>
    Task<List<SyncEntityRow>> UnpurgedRowsAsync(Guid stream, CancellationToken ct);

    Task<HashSet<string>> UnpurgedKeysAsync(Guid stream, CancellationToken ct);

    /// <summary>Adds one to the account's membership version in the database, immediately.</summary>
    Task BumpMembershipAsync(Guid accountId, CancellationToken ct);

    Task SaveAsync(CancellationToken ct);

    Task CommitAsync(CancellationToken ct);
}
