using Chaos.Server.Data;
using Chaos.Server.Sync;

namespace Chaos.Server.Ports;

/// <summary>The reads of the agent work tools, all untracked. Entity rows are the live ones (not purged, not moved).</summary>
public interface IAgentWorkReads
{
    /// <summary>The agent row, whatever its state, or null.</summary>
    Task<AgentRow?> ReadAgentAsync(Guid agentId, CancellationToken ct);

    /// <summary>The agent's live memberships, any space.</summary>
    Task<List<SpaceMember>> LiveAgentMembersAsync(Guid agentId, CancellationToken ct);

    /// <summary>The space's own entity row, or null when the stream is deleted or has no live space row.</summary>
    Task<SyncEntityRow?> LiveSpaceAsync(Guid spaceId, CancellationToken ct);

    Task<List<SyncEntityRow>> ContainersAsync(Guid spaceId, CancellationToken ct);

    /// <summary>At most two task rows with the key in any of the streams (two is enough to see an ambiguity).</summary>
    Task<List<SyncEntityRow>> TasksByKeyAsync(Guid[] streams, string taskKey, CancellationToken ct);

    /// <summary>Whether a change by the agent carried the task's create group.</summary>
    Task<bool> TaskCreatedByAsync(Guid streamId, string taskKey, Guid agentId, CancellationToken ct);

    /// <summary>Tasks of the stream whose place is one of the lists (lowercase "D" IDs).</summary>
    Task<List<SyncEntityRow>> TasksInListsAsync(Guid streamId, string[] lists, CancellationToken ct);

    /// <summary>Rows of <paramref name="kind"/> (subtask, diary_entry) whose create group names the task.</summary>
    Task<List<SyncEntityRow>> ChildrenOfTaskAsync(Guid streamId, string kind, string taskKey, CancellationToken ct);

    Task<List<SyncEntityRow>> EntitiesOfKindAsync(Guid streamId, string kind, CancellationToken ct);
}

/// <summary>An agent's push through the merge path of a device's push, under the agent's identity.</summary>
public interface IAgentPush
{
    /// <summary>The outcome, or null and the refusal (<c>paused</c>, or not a member) when the agent cannot act.</summary>
    Task<(PushOutcome? Outcome, string? Refusal)> PushAsAgentAsync(Guid agentId, IReadOnlyList<IncomingChange> incoming, CancellationToken ct);
}
