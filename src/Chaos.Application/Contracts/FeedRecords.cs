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
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset? ReadAtUtc);

public sealed record FeedWithUnread(FeedRecord Feed, int Unread);

public sealed record FeedItemWithFeed(FeedItemRecord Item, string FeedTitle);

public sealed record FeedItemKey(string FeedId, string ExternalId);
