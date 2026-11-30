using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;

namespace Chaos.Application.Feeds;

public sealed record FeedRefreshOutcome(string FeedId, bool Ok, int NewItems, string? Error);

/// <summary>
/// Fetches the subscribed feeds and stores their articles. Network and parsing happen outside any transaction; each feed's
/// articles and fetch state are then saved in one. A failed fetch keeps what was stored and records the error. How often a
/// feed is fetched is the person's setting (default 10 minutes); the timer only asks for the feeds that are due.
/// </summary>
public sealed class FeedRefresher(IApplicationStore store, IFeedFetcher fetcher, IFeedParser parser, IFeedSearch search, TimeProvider clock)
{
    public const int MaxItemsPerFetch = 200;
    private const int MaxParallel = 4;
    private static readonly TimeSpan DueSlack = TimeSpan.FromSeconds(20);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _active;

    /// <summary>True while any feed is being fetched, whoever started it.</summary>
    public bool Active => Volatile.Read(ref _active) > 0;

    public async Task<bool> HasFeedsAsync(CancellationToken ct = default) =>
        await store.QueryAsync(async (session, token) => (await session.Feeds.ListFeedsAsync(token)).Count > 0, ct);

    /// <summary>Runs <paramref name="work"/> while no refresh is writing (restore and reset replace the database).</summary>
    public async Task RunPausedAsync(Func<Task> work, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await work();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>One feed, or every feed when <paramref name="feedId"/> is null. With <paramref name="onlyDue"/> a feed fetched within the interval is skipped.</summary>
    public async Task<IReadOnlyList<FeedRefreshOutcome>> RefreshAsync(string? feedId = null, CancellationToken ct = default, bool onlyDue = false)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var (feeds, settings) = await store.QueryAsync(async (session, token) =>
                ((await session.Feeds.ListFeedsAsync(token)).Where(feed => feedId is null || feed.Id == feedId).ToList(), await session.Feeds.GetSettingsAsync(token)), ct);
            if (onlyDue)
            {
                var interval = TimeSpan.FromMinutes(settings.RefreshMinutes) - DueSlack;
                var now = clock.GetUtcNow();
                feeds = [.. feeds.Where(feed => feed.LastAttemptUtc is not { } last || now - last >= interval)];
            }

            var outcomes = new System.Collections.Concurrent.ConcurrentBag<FeedRefreshOutcome>();
            Interlocked.Increment(ref _active);
            try
            {
                await Parallel.ForEachAsync(feeds, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = ct },
                    async (feed, token) => outcomes.Add(await RefreshOneAsync(feed, settings, token)));
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }

            return [.. outcomes];
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<FeedRefreshOutcome> RefreshOneAsync(FeedRecord feed, FeedSettingsRecord settings, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        try
        {
            var fetched = await fetcher.FetchAsync(new Uri(feed.Url), feed.ETag, feed.LastModified, ct);
            if (fetched.Status == FeedFetchStatus.NotModified)
            {
                await SaveAsync(feed with { LastAttemptUtc = now, LastSuccessUtc = now, LastError = null }, null, settings, ct);
                return new FeedRefreshOutcome(feed.Id, true, 0, null);
            }

            var parsed = parser.Parse(fetched.Text ?? string.Empty);
            var items = parsed.Items
                .OrderByDescending(item => item.PublishedUtc ?? DateTimeOffset.MinValue)
                .Where(item => settings.ExpiryCutoff(now) is not { } cutoff || (item.PublishedUtc ?? now) >= cutoff)
                .Take(MaxItemsPerFetch)
                .GroupBy(item => item.ExternalId, StringComparer.Ordinal)
                .Select(group => group.First())
                .Select(item => new FeedItemRecord(feed.Id, item.ExternalId, item.Title, item.Link, item.Author, item.PublishedUtc ?? now, item.Html,
                    item.ImageUrl, item.EnclosureUrl, item.EnclosureType, now))
                .ToList();
            var title = string.IsNullOrWhiteSpace(parsed.Title) ? feed.Title : parsed.Title;
            var added = await SaveAsync(feed with
            {
                Title = title.Length > 200 ? title[..200] : title,
                SiteUrl = parsed.SiteUrl ?? feed.SiteUrl,
                LastAttemptUtc = now,
                LastSuccessUtc = now,
                LastError = null,
                ETag = fetched.ETag,
                LastModified = fetched.LastModified,
            }, items, settings, ct);
            if (added > 0)
            {
                await ReindexFeedAsync(feed.Id, ct);
            }

            return new FeedRefreshOutcome(feed.Id, true, added, null);
        }
        catch (FeedReaderException error)
        {
            await SaveAsync(feed with { LastAttemptUtc = now, LastError = error.Message }, null, settings, ct);
            return new FeedRefreshOutcome(feed.Id, false, 0, error.Message);
        }
    }

    /// <summary>
    /// Applies the retention settings to every feed. Expiry depends on the clock, not on a fetch, so the scheduler calls this on
    /// every tick: a feed that stopped publishing, or that cannot be reached, still loses its expired articles.
    /// </summary>
    public async Task ApplyRetentionAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await store.ExecuteAsync(async (session, token) =>
            {
                var settings = await session.Feeds.GetSettingsAsync(token);
                await session.Feeds.PruneAsync(null, settings.MaxItemsPerFeed, settings.ExpiryCutoff(clock.GetUtcNow()), token);
                return 0;
            }, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static FeedSearchDocument ToDocument(FeedItemWithFeed row) =>
        new(row.Item.FeedId, row.Item.ExternalId, row.Item.Title, row.FeedTitle, row.Item.Author, row.Item.Html);

    /// <summary>Makes the index match what is stored for one feed (new articles in, pruned ones out).</summary>
    private async Task ReindexFeedAsync(string feedId, CancellationToken ct)
    {
        var rows = await store.QueryAsync(async (session, token) => await session.Feeds.ListItemsAsync(feedId, FeedSettingsRecord.MaxItemsPerFeedLimit, token), ct);
        await search.ReplaceFeedAsync(feedId, [.. rows.Select(ToDocument)], ct);
    }

    /// <summary>
    /// The index is derived data. When it holds a different number of articles than the database (first run, a restore, a reset,
    /// a lost folder) it is rebuilt from the database.
    /// </summary>
    public async Task EnsureSearchIndexAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var stored = await store.QueryAsync(async (session, token) => await session.Feeds.CountItemsAsync(token), ct);
            if (stored == await search.CountAsync(ct))
            {
                return;
            }

            var rows = await store.QueryAsync(async (session, token) => await session.Feeds.ListItemsAsync(null, int.MaxValue, token), ct);
            await search.RebuildAsync([.. rows.Select(ToDocument)], ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<int> SaveAsync(FeedRecord feed, IReadOnlyList<FeedItemRecord>? items, FeedSettingsRecord settings, CancellationToken ct) =>
        await store.ExecuteAsync(async (session, token) =>
        {
            // Unsubscribed while the fetch ran: do not bring it back.
            if (await session.Feeds.GetFeedAsync(feed.Id, token) is null)
            {
                return 0;
            }

            await session.Feeds.SaveFeedAsync(feed, token);
            if (items is null)
            {
                return 0;
            }

            var added = await session.Feeds.UpsertItemsAsync(feed.Id, items, token);
            await session.Feeds.PruneAsync(feed.Id, settings.MaxItemsPerFeed, settings.ExpiryCutoff(clock.GetUtcNow()), token);
            return added;
        }, ct);
}
