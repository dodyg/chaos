using System.Collections.Concurrent;
using Chaos.Server.Ports;

namespace Chaos.Server.Sync;

public sealed record SpaceMembershipVersion(long Version, IReadOnlyDictionary<Guid, short> Roles);

/// <summary>In-process role snapshots, invalidated by the account membership version and by the host's change notifications.</summary>
public sealed class SpaceMembershipCache
{
    private readonly ConcurrentDictionary<Guid, SpaceMembershipVersion> _entries = new();

    public async Task<SpaceMembershipVersion> GetAsync(IMembershipStore store, Guid accountId, CancellationToken ct)
    {
        var version = await store.MembershipVersionAsync(accountId, ct);
        if (version is null)
        {
            return new SpaceMembershipVersion(0, new Dictionary<Guid, short>());
        }

        if (_entries.TryGetValue(accountId, out var entry) && entry.Version == version)
        {
            return entry;
        }

        var loaded = new SpaceMembershipVersion(version.Value, await store.MemberRolesAsync(accountId, ct));
        _entries[accountId] = loaded;
        return loaded;
    }

    public void Invalidate(Guid accountId) => _entries.TryRemove(accountId, out _);
}
