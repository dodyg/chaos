namespace Chaos.Feeds;

/// <summary>A feed as the publisher wrote it, before the reader maps it to what it stores.</summary>
public sealed record FeedDocument(string Title, string? SiteUrl, IReadOnlyList<FeedEntry> Entries);

/// <summary>One article. <see cref="Id"/> is never empty: the publisher's id, the link, the title or a hash of the content.</summary>
public sealed record FeedEntry(
    string Id,
    string Title,
    string? Link,
    string? Author,
    DateTimeOffset? PublishedUtc,
    string? Html,
    string? ImageUrl,
    string? EnclosureUrl,
    string? EnclosureType);

/// <summary>The text is not a well-formed RSS or Atom document, or it is too deeply nested to read.</summary>
public sealed class FeedFormatException(string message, Exception? inner = null) : Exception(message, inner);
