using Chaos.Server.Data;

namespace Chaos.Server.Ports;

/// <summary>What deletion needs to know about the account before it starts.</summary>
public sealed record AccountBrief(string PrimaryEmail, Guid? ProfileId);

/// <summary>Tells the members' devices (this instance's and other instances') that a space stream reached <paramref name="Seq"/>.</summary>
public interface IStreamPublisher
{
    Task PublishAsync(Guid spaceId, long seq, IReadOnlyList<Guid> accounts, CancellationToken ct);
}

/// <summary>Runs account deletion as one atomic unit: the adapter owns the transaction and any retry.</summary>
public interface IAccountDeletionStore
{
    Task<AccountBrief?> BriefAsync(Guid accountId, CancellationToken ct);

    Task<T> RunAsync<T>(Func<IAccountDeletionSession, Task<T>> work, CancellationToken ct);
}

public interface IAccountDeletionSession : ISyncStreamStore
{
    /// <summary>Spaces the account has any member row in, ascending.</summary>
    Task<List<Guid>> MemberSpaceIdsAsync(Guid accountId, CancellationToken ct);

    /// <summary>Locks the streams, then every member row of those spaces, in ID order.</summary>
    Task LockSpacesAsync(Guid[] spaceIds, CancellationToken ct);

    Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct);

    /// <summary>The account's person member rows, tracked, by space then member.</summary>
    Task<List<SpaceMember>> PersonMembershipsAsync(Guid accountId, CancellationToken ct);

    /// <summary>The space's live members that belong to other accounts, tracked.</summary>
    Task<List<SpaceMember>> LivePeersAsync(Guid spaceId, Guid exceptAccount, CancellationToken ct);

    Task<List<StaleUpload>> UploadsInStreamAsync(Guid streamId, CancellationToken ct);

    /// <summary>Deletes the space stream; the database removes everything under it. Forgets tracked rows of it.</summary>
    Task DeleteSpaceAsync(Guid spaceId, CancellationToken ct);

    /// <summary>The <c>Groups</c> JSON of the space's entity row, or null.</summary>
    Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct);

    /// <summary>Removes the account's sign-in grants, its own stream, its email codes and the account row.</summary>
    Task RemoveAccountAsync(Account account, string primaryEmail, CancellationToken ct);

    void AddAudit(AuditEvent audit);

    Task<List<Guid>> LiveMemberAccountsAsync(Guid spaceId, CancellationToken ct);

    Task SaveAsync(CancellationToken ct);

    Task CommitAsync(CancellationToken ct);
}
