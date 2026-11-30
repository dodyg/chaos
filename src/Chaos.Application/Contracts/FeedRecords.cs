namespace Chaos.Application.Contracts;

/// <summary>A subscribed RSS or Atom feed (device-local) with this device's last fetch.</summary>
public sealed record FeedRecord(
    string Id,
    string Url,
    string Title,
    string? SiteUrl,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastAttemptUtc,
    DateTimeOffset? LastSuccessUtc,
    string? LastError,
    string? ETag,
    string? LastModified);

/// <summary>One article. <see cref="Html"/> is the publisher's markup and is sanitized by the reader before it is shown.</summary>
public sealed record FeedItemRecord(
    string FeedId,
    string ExternalId,
    string Title,
    string? Link,
    string? Author,
    DateTimeOffset PublishedUtc,
    string? Html,
    string? ImageUrl,
    string? EnclosureUrl,
    string? EnclosureType,
    DateTimeOffset FirstSeenUtc);

public sealed record FeedItemWithFeed(FeedItemRecord Item, string FeedTitle);

public sealed record FeedItemKey(string FeedId, string ExternalId);

/// <summary>How often feeds are fetched and how long their articles are kept.</summary>
public sealed record FeedSettingsRecord(int RefreshMinutes, int MaxItemsPerFeed, int ExpireDays)
{
    public const int DefaultRefreshMinutes = 10;
    public const int DefaultMaxItemsPerFeed = 500;
    public const int MinItemsPerFeed = 10;
    public const int MaxItemsPerFeedLimit = 5000;
    public const int MaxExpireDays = 3650;

    public static FeedSettingsRecord Default { get; } = new(DefaultRefreshMinutes, DefaultMaxItemsPerFeed, 0);

    /// <summary>Articles published before this instant are expired; null when articles never expire.</summary>
    public DateTimeOffset? ExpiryCutoff(DateTimeOffset now) => ExpireDays > 0 ? now.AddDays(-ExpireDays) : null;
}
