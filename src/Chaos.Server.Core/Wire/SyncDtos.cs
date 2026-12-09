using Chaos.Server.Data;
using Chaos.Sync;

namespace Chaos.Server.Sync;

// Wire types moved from Chaos.Server (CLOUDFLARE.md CF3). Serialized by ServerJsonContext.

public sealed record PauseAgentRequest(bool Paused);
public sealed record CreateAgentRequest(string? Name);
public sealed record UpdateAgentRequest(string? Name, bool? Paused);
public sealed record AgentMembershipDto(Guid SpaceId, DateTimeOffset JoinedAt, IReadOnlyList<Guid>? AllowedContainerIds);
public sealed record AgentDto(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset? PausedAt,
    IReadOnlyList<AgentMembershipDto> Memberships);
public sealed record AddAgentRequest(Guid AgentId, IReadOnlyList<Guid>? AllowedContainerIds);
/// <summary>An agent the caller could add to the space (their own, or one whose owner is a live member) and whether it is in it.</summary>
public sealed record SpaceAgentDto(AgentDto Agent, string OwnerName, bool Member);
public sealed record RevertAgentRequest(Guid SpaceId, int Hours);
/// <summary><paramref name="Skipped"/> names the groups a person changed after the agent, as <c>kind:key:group</c>.</summary>
public sealed record RevertAgentDto(int RestoredGroups, int Trashed, IReadOnlyList<string> Skipped);
/// <summary>A task's claim as the REST endpoints return it. <paramref name="ClaimedById"/> is an actor ID (<c>person:…</c> or <c>agent:…</c>).</summary>
public sealed record ClaimDto(Guid TaskId, Guid StreamId, string? ClaimedById, string? ClaimedAtUtc, string? ClaimExpiresAtUtc, string Status);
public sealed record CreateSpaceRequest(Guid SpaceId, string? Name, string? ColorKey, string? Icon);
public sealed record MemberRoleRequest(short Role);
public sealed record MemberProfileRequest(string? DisplayName, string? GitHubLogin);
public sealed record CreateInviteRequest(string? Email, short Role, DateTimeOffset? ExpiresAt, int? MaxUses);
public sealed record AcceptInviteRequest(string? Token);
public sealed record MoveRequest(Guid MoveId, Guid ContainerId);
public sealed record SpaceDto(Guid Id, string Name, short Role);
public sealed record MemberDto(Guid MemberId, string Name, short Role, short Kind, DateTimeOffset JoinedAt, DateTimeOffset? RemovedAt);
public sealed record InviteDto(Guid Id, string? Email, short Role, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt,
    int? MaxUses, int Uses, DateTimeOffset? RevokedAt);
public sealed record CreatedInviteDto(InviteDto Invite, string? Link);
public sealed record MoveDto(Guid MoveId, Guid SpaceId, int EntityCount);
public sealed record PushRejection(string ChangeId, string Reason);
public sealed record PushOutcome(
    IReadOnlyList<string> Accepted,
    IReadOnlyList<PushRejection> Rejected,
    string? ServerHlc,
    long LastSeq,
    IReadOnlyDictionary<string, Guid>? Streams = null);
public sealed record SyncStreamDto(Guid Id, short Kind, Guid? SpaceId, short? Role, long Head, long Pruned);
public sealed record PresenceRequest(Guid SpaceId, string EntityKind, string EntityId, string? State);

/// <summary>The body of a refusal written outside Problem Details (MCP, wrong protocol).</summary>
public sealed record ErrorBody(string Error);

public sealed record SyncStreamsResponse(long MembershipVersion, IReadOnlyList<SyncStreamDto> Streams);

/// <summary>Protocol v1 push answer: accepted change IDs only.</summary>
public sealed record PushResponseV1(IReadOnlyList<string> Accepted, IReadOnlyList<PushRejection> Rejected, string? ServerHlc);

public sealed record PushAcceptedV2(string ChangeId, Guid Stream);

/// <summary>Protocol v2 push answer: each accepted change names its stream.</summary>
public sealed record PushResponseV2(IReadOnlyList<PushAcceptedV2> Accepted, IReadOnlyList<PushRejection> Rejected, string? ServerHlc);

public sealed record PresenceBody(Guid SpaceId, string EntityKind, string EntityId, IReadOnlyList<Guid> Members, IReadOnlyList<Guid> Editing);

public sealed record PresenceEvent(PresenceBody Presence);
