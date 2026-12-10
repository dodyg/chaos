using Chaos.Server.Data;

namespace Chaos.Server.Ports;

/// <summary>Attachment custody: which account's blob holds the bytes of an attachment in a space stream.</summary>
public interface IAttachmentStore
{
    Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct);

    void RemoveBinding(AttachmentBlobBinding binding);

    void AddBinding(AttachmentBlobBinding binding);

    Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct);

    void AddBlob(BlobRow blob);
}

/// <summary>Tells every member's live devices, in-process and on other instances, that a stream's head moved.</summary>
public interface IStreamNotifier
{
    Task NotifyAsync(Guid streamId, CancellationToken ct);
}

/// <summary>Runs one push as a single atomic unit: the adapter owns the transaction and any retry.</summary>
public interface ISyncPushStore
{
    /// <summary>Runs <paramref name="work"/> from a clean unit of work; it may run again after a transient failure. Nothing commits unless the work calls <see cref="ISyncPushSession.CommitAsync"/>.</summary>
    Task<T> RunAsync<T>(Func<ISyncPushSession, Task<T>> work, CancellationToken ct);
}

/// <summary>
/// Everything a push reads and stages. Locking calls (<c>Lock*</c>) hold the row until the unit commits, which gives a push
/// its definite order against sign-out, member removal and other pushes. Reads that name a stored row ignore rows staged in
/// this unit unless the method says it includes them.
/// </summary>
public interface ISyncPushSession : ISyncStreamStore, IMembershipStore, IAttachmentStore
{
    Task<AgentRow?> LockAgentAsync(Guid agentId, CancellationToken ct);

    /// <summary>
    /// Called once, before the changes are applied, with what they will read: the streams, the (kind, key) of each change and the change IDs.
    /// A store with slow reads loads them together here; the default does nothing.
    /// </summary>
    Task PrefetchAsync(Guid[] streams, IReadOnlyList<(string Kind, string Key)> entities, IReadOnlyList<Guid> changeIds, CancellationToken ct) => Task.CompletedTask;

    Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct);

    /// <summary>The live spaces the agent is a member of.</summary>
    Task<Guid[]> AgentSpacesAsync(Guid agentId, CancellationToken ct);

    Task<Dictionary<Guid, SyncStream>> LockStreamsAsync(Guid[] ids, CancellationToken ct);

    /// <summary>The stream whose change log holds the change ID, among the streams, or null.</summary>
    Task<Guid?> LoggedStreamAsync(Guid[] streams, Guid changeId, CancellationToken ct);

    Task<bool> ChangeLoggedAsync(Guid stream, Guid changeId, CancellationToken ct);

    /// <summary>The streams among <paramref name="readable"/> that hold a live row of the entity, committed or staged.</summary>
    Task<List<Guid>> EntityStreamsAsync(Guid[] readable, string kind, string key, CancellationToken ct);

    /// <summary>Every space stream that holds a live row of the entity, readable or not.</summary>
    Task<List<Guid>> SpaceStreamsHoldingAsync(string kind, string key, CancellationToken ct);

    Task<bool> SpaceStreamLiveAsync(Guid spaceId, CancellationToken ct);

    /// <summary>A live owner or editor person, or a live agent in the agent role.</summary>
    Task<bool> IsLiveRecipientAsync(Guid spaceId, Guid memberId, CancellationToken ct);

    Task<bool> IsLiveAgentAsync(Guid spaceId, Guid memberId, CancellationToken ct);

    /// <summary>The agent member's allowed-lists JSON, or null.</summary>
    Task<string?> AllowedContainersAsync(Guid spaceId, Guid agentId, CancellationToken ct);

    /// <summary>The <c>Groups</c> JSON of the committed row that is neither purged nor moved, or null.</summary>
    Task<string?> StoredGroupsAsync(Guid stream, string kind, string key, CancellationToken ct);

    /// <summary>The <c>Groups</c> JSON of every committed live row of the kind.</summary>
    Task<List<string>> LiveGroupsAsync(Guid stream, string kind, CancellationToken ct);

    Task<List<SyncEntityRow>> OccurrenceRowsAsync(Guid stream, string seriesId, CancellationToken ct);

    /// <summary>Writes everything staged so far.</summary>
    Task SaveAsync(CancellationToken ct);

    /// <summary>Drops the account's calendar caches whose source is gone or disabled.</summary>
    Task CleanCalendarCacheAsync(Guid accountId, CancellationToken ct);

    Task CommitAsync(CancellationToken ct);
}

/// <summary>The change-log reads behind pull and snapshot, and pruning.</summary>
public interface ISyncReadStore : IMembershipStore
{
    Task<long> PrunedThroughAsync(Guid stream, CancellationToken ct);

    /// <summary>Changes after <paramref name="after"/> in sequence order, at most <paramref name="take"/>.</summary>
    Task<List<SyncChangeRow>> ChangesAfterAsync(Guid stream, long after, int take, CancellationToken ct);

    Task<long> NextSeqAsync(Guid stream, CancellationToken ct);

    /// <summary>Live rows of a kind in key order, those whose key sorts after <paramref name="afterKey"/> when it is given.</summary>
    Task<List<SyncEntityRow>> SnapshotRowsAsync(Guid stream, string kind, string? afterKey, int take, CancellationToken ct);

    Task<List<SyncStream>> LiveStreamsAsync(Guid[] ids, CancellationToken ct);

    /// <summary>Deletes changes older than the cutoff and records, per stream, the highest seq removed; returns the rows deleted.</summary>
    Task<long> PruneChangesAsync(DateTimeOffset cutoff, CancellationToken ct);
}
