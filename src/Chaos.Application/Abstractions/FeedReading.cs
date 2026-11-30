using Chaos.Application.Contracts;

namespace Chaos.Application.Abstractions;

/// <summary>A failure a person can read: the feed refused, timed out, was too big or was not a feed.</summary>
public sealed class FeedReaderException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Device-local feed storage (migration 052), within the caller's transaction.</summary>
public interface IFeedStore
{
    Task<IReadOnlyList<FeedRecord>> ListFeedsAsync(CancellationToken ct);
    Task<FeedRecord?> GetFeedAsync(string id, CancellationToken ct);
    Task<FeedRecord?> FindByUrlAsync(string url, CancellationToken ct);
    Task AddFeedAsync(FeedRecord feed, CancellationToken ct);
    /// <summary>Replaces the title, site and fetch state of an existing feed.</summary>
    Task SaveFeedAsync(FeedRecord feed, CancellationToken ct);
    Task DeleteFeedAsync(string id, CancellationToken ct);
    Task<IReadOnlyDictionary<string, int>> UnreadCountsAsync(CancellationToken ct);
    /// <summary>Inserts new items and refreshes the content of known ones; read state is kept. Returns how many were new.</summary>
    Task<int> UpsertItemsAsync(string feedId, IReadOnlyList<FeedItemRecord> items, CancellationToken ct);
    /// <summary>Keeps every unread item and the newest <paramref name="keep"/> items of the feed; drops older read ones.</summary>
    Task PruneAsync(string feedId, int keep, CancellationToken ct);
    Task<IReadOnlyList<FeedItemWithFeed>> ListItemsAsync(string? feedId, bool unreadOnly, int limit, CancellationToken ct);
    Task SetReadAsync(IReadOnlyList<FeedItemKey> keys, DateTimeOffset? readAtUtc, CancellationToken ct);
    Task MarkAllReadAsync(string? feedId, DateTimeOffset readAtUtc, CancellationToken ct);
    Task<int> GetRefreshMinutesAsync(CancellationToken ct);
    Task SetRefreshMinutesAsync(int minutes, CancellationToken ct);
}

public sealed record ParsedFeedItem(
    string ExternalId,
    string Title,
    string? Link,
    string? Author,
    DateTimeOffset? PublishedUtc,
    string? Html,
    string? ImageUrl,
    string? EnclosureUrl,
    string? EnclosureType);

public sealed record ParsedFeed(string Title, string? SiteUrl, IReadOnlyList<ParsedFeedItem> Items);

/// <summary>Turns RSS or Atom text into a <see cref="ParsedFeed"/>; throws <see cref="FeedReaderException"/> when it is not a feed.</summary>
public interface IFeedParser
{
    ParsedFeed Parse(string text);
}

/// <summary>Downloads a feed: http or https, size and time limits, capped redirects, conditional GET.</summary>
public interface IFeedFetcher
{
    Task<FeedFetchResult> FetchAsync(Uri address, string? etag, string? lastModified, CancellationToken ct);
}

public sealed record OpmlFeed(string Title, string FeedUrl, string? SiteUrl, string? Category);

public interface IOpmlReader
{
    /// <summary>Every feed outline in the document, in document order; throws <see cref="FeedReaderException"/> for a document that is not OPML.</summary>
    Task<IReadOnlyList<OpmlFeed>> ReadAsync(string xml, CancellationToken ct);
}
