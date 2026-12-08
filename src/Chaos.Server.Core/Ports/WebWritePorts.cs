using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Ports;

/// <summary>The stable device identity the server writes its own changes under.</summary>
public static class ServerDevice
{
    public static readonly Guid Id = new("00000000-0000-0000-0000-000000000007");
}

/// <summary>Makes a clock newer than every stored group of an entity, for a server-written group.</summary>
public interface IHlcSource
{
    Task<Hlc> NextHlcAsync(Guid streamId, string kind, string key, CancellationToken ct);
}

/// <summary>The merge service's entry for a prepared push: the write path of a device's changes.</summary>
internal interface ISyncPush
{
    Task<(PushOutcome? Outcome, string? Refusal)> PushPreparedAsync(Guid accountId, Guid deviceId, int clientSchema, int protocolVersion,
        Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct);
}

/// <summary>The extra queries the web write services make on top of the read queries.</summary>
public interface IWebWriteStore : IWebReadStore
{
    /// <summary>Holds the live web device row until the write commits; false when there is none.</summary>
    Task<bool> LockWebDeviceAsync(Guid deviceId, Guid accountId, string platform, CancellationToken ct);

    /// <summary>Up to <paramref name="limit"/> rows of the entity across the streams, purged ones included.</summary>
    Task<List<SyncEntityRow>> EntityRowsAsync(IReadOnlyCollection<Guid> streams, string kind, string key, int limit, CancellationToken ct);

    /// <summary>The row of a stream that is not purged or moved, or null.</summary>
    Task<SyncEntityRow?> LiveEntityAsync(Guid stream, string kind, string key, CancellationToken ct);

    Task<bool> ChangeLoggedAsync(IReadOnlyCollection<Guid> streams, Guid changeId, CancellationToken ct);

    Task<bool> EntityExistsAsync(Guid stream, string kind, string key, CancellationToken ct);

    /// <summary>True when a purged <c>day_plan</c> or <c>day_plan_item</c> row has one of the keys.</summary>
    Task<bool> PurgedDayRowExistsAsync(Guid account, string[] keys, CancellationToken ct);

    Task<SpaceMember?> MemberAsync(Guid spaceId, Guid memberId, CancellationToken ct);

    /// <summary>Members of a space who are live people with an owner or editor role.</summary>
    Task<List<Guid>> LiveEditorIdsAsync(Guid spaceId, CancellationToken ct);

    /// <summary>Every <c>pad</c> row of the account stream, purged and moved included.</summary>
    Task<List<SyncEntityRow>> PadRowsAsync(Guid account, CancellationToken ct);

    /// <summary>The account's daily page for the day in the space (a live one first), or null.</summary>
    Task<SyncEntityRow?> DailyPageAsync(Guid account, string spaceKey, string date, CancellationToken ct);
}
