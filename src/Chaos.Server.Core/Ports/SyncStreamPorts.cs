using Chaos.Server.Data;

namespace Chaos.Server.Ports;

/// <summary>
/// A unit of work over the sync streams. Rows it hands out are the unit of work's own: Core changes them in place (the
/// stream's <c>NextSeq</c>, an entity's groups) and stages new rows, and the adapter commits everything together when the
/// caller saves. Finds see rows staged earlier in the same unit.
/// </summary>
public interface ISyncStreamStore
{
    /// <summary>The entity row, including one staged but not yet committed, or null.</summary>
    Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct);

    /// <summary>The stream row; throws when there is none.</summary>
    Task<SyncStream> StreamAsync(Guid id, CancellationToken ct);

    void AddEntity(SyncEntityRow row);

    void AddChange(SyncChangeRow row);

    /// <summary>The committed rows of a kind in a stream that are neither purged nor moved, optionally those whose key ends with the suffix.</summary>
    Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct);

    Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct);

    /// <summary>True when the member is a live person with an owner or editor role in the space.</summary>
    Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct);
}
