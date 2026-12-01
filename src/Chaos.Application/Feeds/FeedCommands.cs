using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;

namespace Chaos.Application.Feeds;

/// <summary>One feed of an OPML file, with whether this device already follows it.</summary>
public sealed record OpmlCandidate(string Title, string FeedUrl, string? SiteUrl, string? Category, bool AlreadySubscribed);

public sealed record ImportChoice(string FeedUrl, string? Title);

public sealed record ImportResult(IReadOnlyList<FeedRecord> Added, int Skipped, int Invalid);

/// <summary>Subscribing, unsubscribing, the refresh interval and OPML import (device-local).</summary>
public sealed class FeedCommands(IApplicationStore store, IOpmlReader opml, IFeedSearch search, IIdGenerator ids, TimeProvider clock)
{
    public const int MaxOpmlChars = 4 * 1024 * 1024;

    /// <summary>A bare host or path gets https://; only absolute http and https addresses are accepted.</summary>
    public static Uri? NormalizeUrl(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 2000)
        {
            return null;
        }

        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = "https://" + trimmed;
        }

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host) ? uri : null;
    }

    public Task<IReadOnlyList<FeedRecord>> ListAsync(CancellationToken ct) =>
        store.QueryAsync(async (session, token) => await session.Feeds.ListFeedsAsync(token), ct);

    /// <summary>Newest first; with <paramref name="query"/> the best matches for that text, most relevant first.</summary>
    public async Task<IReadOnlyList<FeedItemWithFeed>> ItemsAsync(string? query, int limit, CancellationToken ct)
    {
        limit = Math.Clamp(limit, 1, 500);
        if (string.IsNullOrWhiteSpace(query))
        {
            return await store.QueryAsync(async (session, token) => await session.Feeds.ListItemsAsync(null, limit, token), ct);
        }

        var keys = await search.SearchAsync(query, limit, ct);
        return await store.QueryAsync(async (session, token) => await session.Feeds.GetItemsAsync(keys, token), ct);
    }

    public async Task<FeedRecord> SubscribeAsync(string url, CancellationToken ct)
    {
        var uri = NormalizeUrl(url) ?? throw AppException.Validation("url", "Enter a web address that starts with http:// or https://.");
        return await store.ExecuteAsync(async (session, token) =>
        {
            if (await session.Feeds.FindByUrlAsync(uri.AbsoluteUri, token) is not null)
            {
                throw AppException.Validation("url", "You already follow this feed.");
            }

            var feed = NewFeed(uri.AbsoluteUri, null);
            await session.Feeds.AddFeedAsync(feed, token);
            return feed;
        }, ct);
    }

    public async Task UnsubscribeAsync(string feedId, CancellationToken ct)
    {
        await store.ExecuteAsync(async (session, token) =>
        {
            await session.Feeds.DeleteFeedAsync(feedId, token);
            return 0;
        }, ct);
        await search.RemoveFeedsAsync([feedId], ct);
    }

    /// <summary>Unfollows several feeds in one transaction; ids that are not followed are ignored. Returns how many were removed.</summary>
    public async Task<int> UnsubscribeManyAsync(IReadOnlyList<string> feedIds, CancellationToken ct)
    {
        var removedIds = await store.ExecuteAsync<IReadOnlyList<string>>(async (session, token) =>
        {
            var removed = new List<string>();
            foreach (var id in feedIds.Distinct(StringComparer.Ordinal).Take(5000))
            {
                if (await session.Feeds.GetFeedAsync(id, token) is not null)
                {
                    await session.Feeds.DeleteFeedAsync(id, token);
                    removed.Add(id);
                }
            }

            return removed;
        }, ct);
        await search.RemoveFeedsAsync(removedIds, ct);
        return removedIds.Count;
    }

    public Task<FeedSettingsRecord> GetSettingsAsync(CancellationToken ct) =>
        store.QueryAsync(async (session, token) => await session.Feeds.GetSettingsAsync(token), ct);

    /// <summary>Saves the settings and applies the retention limits at once, so lowering them frees the space now.</summary>
    public async Task SetSettingsAsync(FeedSettingsRecord settings, CancellationToken ct)
    {
        if (settings.RefreshMinutes is < 1 or > 1440)
        {
            throw AppException.Validation("refreshMinutes", "Choose between 1 minute and 24 hours.");
        }

        if (settings.MaxItemsPerFeed is < FeedSettingsRecord.MinItemsPerFeed or > FeedSettingsRecord.MaxItemsPerFeedLimit)
        {
            throw AppException.Validation("maxItemsPerFeed", $"Keep between {FeedSettingsRecord.MinItemsPerFeed} and {FeedSettingsRecord.MaxItemsPerFeedLimit} articles per feed.");
        }

        if (settings.ExpireDays is < 0 or > FeedSettingsRecord.MaxExpireDays)
        {
            throw AppException.Validation("expireDays", "Choose never, or between 1 day and 10 years.");
        }

        await store.ExecuteAsync(async (session, token) =>
        {
            await session.Feeds.SetSettingsAsync(settings, token);
            await session.Feeds.PruneAsync(null, settings.MaxItemsPerFeed, settings.ExpiryCutoff(clock.GetUtcNow()), token);
            return 0;
        }, ct);
    }

    /// <summary>The feeds an OPML file lists, once each, marked when already followed. Nothing is stored.</summary>
    public async Task<IReadOnlyList<OpmlCandidate>> PreviewOpmlAsync(string xml, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > MaxOpmlChars)
        {
            throw AppException.Validation("file", "Choose an OPML file smaller than 4 MB.");
        }

        IReadOnlyList<OpmlFeed> listed;
        try
        {
            listed = await opml.ReadAsync(xml, ct);
        }
        catch (FeedReaderException error)
        {
            throw AppException.Validation("file", error.Message);
        }

        var known = await store.QueryAsync(async (session, token) => (await session.Feeds.ListFeedsAsync(token)).Select(feed => feed.Url).ToHashSet(StringComparer.Ordinal), ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<OpmlCandidate>();
        foreach (var feed in listed)
        {
            if (NormalizeUrl(feed.FeedUrl) is not { } uri || !seen.Add(uri.AbsoluteUri))
            {
                continue;
            }

            candidates.Add(new OpmlCandidate(feed.Title, uri.AbsoluteUri, feed.SiteUrl, feed.Category, known.Contains(uri.AbsoluteUri)));
        }

        return candidates;
    }

    /// <summary>Subscribes to exactly the chosen feeds; ones already followed are skipped. The caller fetches them afterwards.</summary>
    public Task<ImportResult> ImportAsync(IReadOnlyList<ImportChoice> choices, CancellationToken ct) =>
        store.ExecuteAsync(async (session, token) =>
        {
            var added = new List<FeedRecord>();
            int skipped = 0, invalid = 0;
            foreach (var choice in choices.Take(2000))
            {
                if (NormalizeUrl(choice.FeedUrl) is not { } uri)
                {
                    invalid++;
                    continue;
                }

                if (await session.Feeds.FindByUrlAsync(uri.AbsoluteUri, token) is not null)
                {
                    skipped++;
                    continue;
                }

                var feed = NewFeed(uri.AbsoluteUri, choice.Title);
                await session.Feeds.AddFeedAsync(feed, token);
                added.Add(feed);
            }

            return new ImportResult(added, skipped, invalid);
        }, ct);

    private FeedRecord NewFeed(string url, string? title)
    {
        var name = string.IsNullOrWhiteSpace(title) ? new Uri(url).Host : title.Trim();
        return new FeedRecord(StorageFormats.Id(ids.NewId()), url, name.Length > 200 ? name[..200] : name, null, clock.GetUtcNow(), null, null, null, null, null);
    }
}
