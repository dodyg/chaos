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
    /// <summary>Inserts new items and refreshes the content of known ones. Returns how many were new.</summary>
    Task<int> UpsertItemsAsync(string feedId, IReadOnlyList<FeedItemRecord> items, CancellationToken ct);
    /// <summary>
    /// Deletes articles beyond the newest <paramref name="keep"/> of each feed and, when <paramref name="publishedBefore"/> is set, those published
    /// before it. One feed, or every feed when <paramref name="feedId"/> is null. Returns how many were deleted.
    /// </summary>
    Task<int> PruneAsync(string? feedId, int keep, DateTimeOffset? publishedBefore, CancellationToken ct);
    Task<IReadOnlyList<FeedItemWithFeed>> ListItemsAsync(string? feedId, int limit, CancellationToken ct);
    /// <summary>The articles with these keys, in the order of <paramref name="keys"/>; keys that no longer exist are skipped.</summary>
    Task<IReadOnlyList<FeedItemWithFeed>> GetItemsAsync(IReadOnlyList<FeedItemKey> keys, CancellationToken ct);
    Task<int> CountItemsAsync(CancellationToken ct);
    Task<FeedSettingsRecord> GetSettingsAsync(CancellationToken ct);
    Task SetSettingsAsync(FeedSettingsRecord settings, CancellationToken ct);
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

/// <summary>What the search index keeps of one article; the markup is stripped by the index.</summary>
public sealed record FeedSearchDocument(string FeedId, string ExternalId, string Title, string FeedTitle, string? Author, string? Html);

/// <summary>Full-text search over the stored articles. Derived data: it can always be rebuilt from the database.</summary>
public interface IFeedSearch
{
    /// <summary>Makes the index hold exactly <paramref name="documents"/> for this feed.</summary>
    Task ReplaceFeedAsync(string feedId, IReadOnlyList<FeedSearchDocument> documents, CancellationToken ct);
    Task RemoveFeedsAsync(IReadOnlyList<string> feedIds, CancellationToken ct);
    /// <summary>The best matches for what the person typed, most relevant first. Blank or unusable text matches nothing.</summary>
    Task<IReadOnlyList<FeedItemKey>> SearchAsync(string text, int limit, CancellationToken ct);
    Task<int> CountAsync(CancellationToken ct);
    /// <summary>Drops everything and indexes <paramref name="documents"/>.</summary>
    Task RebuildAsync(IReadOnlyList<FeedSearchDocument> documents, CancellationToken ct);
}
