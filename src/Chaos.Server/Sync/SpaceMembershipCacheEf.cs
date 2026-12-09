using Chaos.Server.Data;

namespace Chaos.Server.Sync;

public static class SpaceMembershipCacheEf
{
    /// <summary>The cache read through the EF adapter, for callers that hold a <see cref="ChaosDbContext"/>.</summary>
    public static Task<SpaceMembershipVersion> GetAsync(this SpaceMembershipCache cache, ChaosDbContext db, Guid accountId, CancellationToken ct) =>
        cache.GetAsync(new EfWebReadStore(db), accountId, ct);
}
