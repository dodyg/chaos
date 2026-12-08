using Chaos.Server.Data;
using Chaos.Server.Sync;

namespace Chaos.Server.Ports;

/// <summary>One row of the claim expiry sweep's candidate query.</summary>
public sealed record ExpiredClaim(Guid StreamId, string EntityKey, string? Until);

/// <summary>
/// Runs agent work as one atomic unit (the adapter owns the transaction and any retry), or joins the unit the caller
/// already has open: <see cref="Ambient"/> is for reads outside a transaction and for callers (space service, account
/// deletion) that stage agent changes inside their own.
/// </summary>
public interface IAgentStore
{
    Task<T> RunAsync<T>(Func<IAgentSession, Task<T>> work, CancellationToken ct);

    /// <summary>The session over the caller's current unit of work; <see cref="IAgentSession.CommitAsync"/> does nothing there.</summary>
    IAgentSession Ambient { get; }
}

/// <summary>Everything the agent service reads, locks and stages. <c>Lock*</c> calls hold the rows until the unit commits.</summary>
public interface IAgentSession : ISyncStreamStore, IMembershipStore
{
    Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct);

    Task<int> CountOwnedAgentsAsync(Guid accountId, CancellationToken ct);

    void AddAgent(AgentRow agent);

    void AddAudit(AuditEvent audit);

    void AddMember(SpaceMember member);

    /// <summary>The owner's live agents, no tracking, by name then ID.</summary>
    Task<List<AgentRow>> OwnedAgentsAsync(Guid accountId, CancellationToken ct);

    /// <summary>The owner's live agents, tracked.</summary>
    Task<List<AgentRow>> OwnedAgentsTrackedAsync(Guid accountId, CancellationToken ct);

    /// <summary>The live agents of any of the accounts, no tracking, by name then ID.</summary>
    Task<List<AgentRow>> AgentsOfAccountsAsync(Guid[] accounts, CancellationToken ct);

    /// <summary>The live agent, tracked, or null.</summary>
    Task<AgentRow?> FindLiveAgentAsync(Guid agentId, CancellationToken ct);

    /// <summary>The agent row, tracked, whatever its state.</summary>
    Task<AgentRow?> FindAgentAsync(Guid agentId, CancellationToken ct);

    /// <summary>The agent row, not tracked, whatever its state.</summary>
    Task<AgentRow?> ReadAgentAsync(Guid agentId, CancellationToken ct);

    /// <summary>The agent row locked for update and tracked, or null.</summary>
    Task<AgentRow?> LockAgentAsync(Guid agentId, CancellationToken ct);

    Task<string?> AgentNameAsync(Guid agentId, CancellationToken ct);

    /// <summary>Live agent memberships of the agents (any space), no tracking.</summary>
    Task<List<SpaceMember>> LiveAgentMembershipsAsync(Guid[] agentIds, CancellationToken ct);

    /// <summary>The agents' membership rows in the space, removed ones included, no tracking.</summary>
    Task<List<SpaceMember>> AgentMemberRowsAsync(Guid spaceId, Guid[] agentIds, CancellationToken ct);

    /// <summary>The agent's live memberships, tracked.</summary>
    Task<List<SpaceMember>> LiveAgentMembershipsTrackedAsync(Guid agentId, CancellationToken ct);

    /// <summary>Spaces where the agent is a live member.</summary>
    Task<List<Guid>> LiveAgentSpacesAsync(Guid agentId, CancellationToken ct);

    /// <summary>Spaces the agent has any membership row in.</summary>
    Task<List<Guid>> AgentSpacesEverAsync(Guid agentId, CancellationToken ct);

    Task<bool> IsLiveSpaceAsync(Guid spaceId, CancellationToken ct);

    /// <summary>True when the stream exists and is not deleted.</summary>
    Task<bool> IsLiveStreamAsync(Guid streamId, CancellationToken ct);

    Task LockStreamAsync(Guid streamId, CancellationToken ct);

    /// <summary>The stream, locked for update and tracked, when it is not deleted.</summary>
    Task<SyncStream?> LockLiveStreamAsync(Guid streamId, CancellationToken ct);

    Task LockMembersAsync(Guid spaceId, CancellationToken ct);

    /// <summary>The account's live person membership of the space.</summary>
    Task<SpaceMember?> FindLivePersonAsync(Guid accountId, Guid spaceId, CancellationToken ct);

    /// <summary>The member row of a person or agent, live or removed, tracked.</summary>
    Task<SpaceMember?> FindMemberRowAsync(Guid spaceId, Guid memberId, CancellationToken ct);

    /// <summary>The live member row of the given kind.</summary>
    Task<SpaceMember?> FindLiveMemberOfKindAsync(Guid spaceId, Guid memberId, short kind, CancellationToken ct);

    Task<bool> IsLiveMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct);

    Task<int> CountLiveAgentMembersAsync(Guid spaceId, CancellationToken ct);

    /// <summary>Live people of the space that have an account: display name and account.</summary>
    Task<List<(string DisplayName, Guid AccountId)>> SpacePeopleAsync(Guid spaceId, CancellationToken ct);

    Task<int> CountLiveContainersAsync(Guid spaceId, string[] keys, CancellationToken ct);

    /// <summary>The <c>Groups</c> JSON of the space's own entity row (not purged), or null.</summary>
    Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct);

    /// <summary>The streams among the candidates that hold a live task with this key.</summary>
    Task<List<Guid>> TaskStreamsAsync(IReadOnlyList<Guid> candidates, string taskId, CancellationToken ct);

    /// <summary>True when a live task with this key is in any space.</summary>
    Task<bool> TaskInAnySpaceAsync(string taskId, CancellationToken ct);

    /// <summary>Task keys of the stream whose claim names the actor (<c>person:…</c> or <c>agent:…</c>).</summary>
    Task<List<string>> ClaimedTasksAsync(Guid streamId, string actor, CancellationToken ct);

    /// <summary>Every live task in a live space that has a claim, with the claim's expiry.</summary>
    Task<List<ExpiredClaim>> ClaimedTaskCandidatesAsync(CancellationToken ct);

    /// <summary>True when the stream has a live <c>space_state</c> with this key whose base status is <paramref name="status"/>.</summary>
    Task<bool> StateBasedOnAsync(Guid streamId, string stateKey, long status, CancellationToken ct);

    /// <summary>The active GitHub issue link of the task, or null.</summary>
    Task<SyncEntityRow?> ActiveIssueLinkAsync(Guid streamId, string taskId, CancellationToken ct);

    Task<string?> MemberNameAsync(Guid streamId, Guid memberId, CancellationToken ct);

    /// <summary>The profile ID of the account.</summary>
    Task<Guid> ProfileIdAsync(Guid accountId, CancellationToken ct);

    /// <summary>The agent's upsert changes in the space since the time, oldest first.</summary>
    Task<List<SyncChangeRow>> AgentChangesAsync(Guid spaceId, Guid agentId, DateTimeOffset since, CancellationToken ct);

    Task<bool> ChangeBeforeExistsAsync(Guid spaceId, string kind, string key, long seq, CancellationToken ct);

    Task<bool> ChangeAfterExistsAsync(Guid spaceId, string kind, string key, long seq, CancellationToken ct);

    Task SaveAsync(CancellationToken ct);

    Task CommitAsync(CancellationToken ct);
}
