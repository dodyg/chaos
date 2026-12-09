using System.Text;
using System.Text.Json;
using Chaos.Server.Ports;
using Chaos.Sync;

namespace Chaos.Server.Sync;

public enum CalendarCacheOutcome { Stored, Invalid, AccountGone, SourceGone, TooLarge }

/// <summary>Validates and stores a device's fetched calendar events for one of the account's enabled calendar sources (for My Day on other devices).</summary>
public sealed class CalendarCacheService(ICalendarCacheStore store, TimeProvider clock)
{
    public async Task<CalendarCacheOutcome> StoreAsync(Guid accountId, CalendarCacheSnapshot cache, CancellationToken ct)
    {
        if (!Guid.TryParse(cache.SourceId, out _) || cache.Events is null || cache.Events.Count > 10000
            || cache.FetchedAt > clock.GetUtcNow().AddMinutes(10)
            || cache.Events.Any(e => e is null || string.IsNullOrEmpty(e.ExternalId) || e.ExternalId.Length > 2048
                || e.Title is null || e.Title.Length > 4096 || e.Location?.Length > 4096 || e.VideoUrl?.Length > 4096 || e.WebUrl?.Length > 4096
                || e.EndUtc < e.StartUtc || (e.AllDay && (e.StartDate is null || e.EndDate is null || e.EndDate <= e.StartDate))))
            return CalendarCacheOutcome.Invalid;

        return await store.RunAsync(async session =>
        {
            var account = await session.LockAccountAsync(accountId, ct);
            if (account is null || account.DeletedAt is not null) return CalendarCacheOutcome.AccountGone;
            var source = await session.FindSourceAsync(accountId, cache.SourceId, ct);
            if (source is null) return CalendarCacheOutcome.SourceGone;
            var groups = SyncJson.ReadGroups(source.Groups);
            if (groups.GetValueOrDefault("deleted")?.Values.Values.GetValueOrDefault("DeletedAtUtc") is not null
                || groups.GetValueOrDefault("enabled")?.Values.Values.GetValueOrDefault("Enabled") is not long enabled || enabled != 1)
                return CalendarCacheOutcome.SourceGone;
            var json = JsonSerializer.Serialize(cache, StoredJson.Default.CalendarCacheSnapshot);
            if (Encoding.UTF8.GetByteCount(json) > SyncProtocol.MaxPushBytes) return CalendarCacheOutcome.TooLarge;
            await session.UpsertCacheAsync(accountId, cache.SourceId, json, clock.GetUtcNow(), ct);
            await session.CommitAsync(ct);
            return CalendarCacheOutcome.Stored;
        }, ct);
    }
}
