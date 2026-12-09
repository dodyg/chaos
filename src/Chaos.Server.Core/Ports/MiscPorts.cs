using Chaos.Server.Data;
using Chaos.Sync;

namespace Chaos.Server.Ports;

/// <summary>Delivers a presence event line to one account's connected event streams.</summary>
public interface IPresencePublisher
{
    void PublishPresence(Guid accountId, string payload);
}

/// <summary>The accounts of a space's people, to tell about a presence change.</summary>
public interface IPresenceAudience
{
    Task<IReadOnlyList<Guid>> AudienceAsync(Guid spaceId, CancellationToken ct);
}

/// <summary>An upload row of a purged space, to clean its parts.</summary>
public sealed record PurgedUpload(Guid AccountId, Guid StreamId, string Sha256);

/// <summary>What the space purge reads and deletes. Each call is its own unit.</summary>
public interface ISpacePurgeStore
{
    /// <summary>IDs of deleted spaces whose restore window has ended.</summary>
    Task<List<Guid>> DueSpacesAsync(DateTimeOffset now, CancellationToken ct);

    Task<List<Guid>> ObjectsOfAsync(Guid[] streams, CancellationToken ct);

    Task<List<PurgedUpload>> UploadsOfAsync(Guid[] streams, CancellationToken ct);

    /// <summary>Hard-deletes the streams (their rows go with them); returns how many.</summary>
    Task<int> DeleteStreamsAsync(Guid[] streams, CancellationToken ct);
}

/// <summary>Stores a device's calendar cache as one unit; the adapter owns the transaction and retry.</summary>
public interface ICalendarCacheStore
{
    Task<T> RunAsync<T>(Func<ICalendarCacheSession, Task<T>> work, CancellationToken ct);
}

public interface ICalendarCacheSession
{
    /// <summary>The account locked for update, or null.</summary>
    Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct);

    /// <summary>The account's calendar source entity (not purged), or null.</summary>
    Task<SyncEntityRow?> FindSourceAsync(Guid accountId, string sourceId, CancellationToken ct);

    /// <summary>Inserts or replaces the cache unless a newer fetch is stored.</summary>
    Task UpsertCacheAsync(Guid accountId, string sourceId, string json, DateTimeOffset now, CancellationToken ct);

    Task CommitAsync(CancellationToken ct);
}
