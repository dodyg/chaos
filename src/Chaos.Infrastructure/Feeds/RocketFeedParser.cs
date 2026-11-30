using Chaos.Application.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Rocket.Syndication.Models;
using Rocket.Syndication.Parsing;

namespace Chaos.Infrastructure.Feeds;

/// <summary>RSS 2.0 and Atom parsing through Rocket.Syndication, mapped to what the reader stores.</summary>
public sealed class RocketFeedParser : Chaos.Application.Abstractions.IFeedParser
{
    private readonly FeedParserPipeline _pipeline = new([new RssFeedParser(), new AtomFeedParser()], NullLogger<FeedParserPipeline>.Instance);

    public ParsedFeed Parse(string text)
    {
        var result = _pipeline.Parse(text);
        if (!result.IsSuccess || result.Feed is not { } feed)
        {
            throw new FeedReaderException("That address did not return an RSS or Atom feed.");
        }

        return new ParsedFeed(feed.Title?.Trim() ?? string.Empty, feed.Link?.ToString(), [.. feed.Items.Select(Map)]);
    }

    private static ParsedFeedItem Map(FeedItem item)
    {
        var link = item.Link?.ToString();
        // An article without a title stays without one: the reader shows no title rather than inventing one.
        var title = item.Title?.Trim() ?? string.Empty;
        var id = FirstText(item.Id, item.RssData?.Guid, link, title.Length > 0 ? title : null)
            ?? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(item.Content?.Html ?? item.Content?.PlainText ?? string.Empty)));
        var audio = item.Enclosures.FirstOrDefault(IsAudio);
        return new ParsedFeedItem(
            id,
            title,
            link,
            FirstText(item.Authors.FirstOrDefault()?.Name, item.DublinCore?.Creator, item.ITunes?.Author),
            item.PublishedDate ?? item.UpdatedDate,
            FirstText(item.Content?.Html, item.Content?.PlainText),
            LeadImage(item),
            audio?.Url.ToString(),
            audio is null ? null : (audio.MimeType ?? "audio/mpeg"));
    }

    private static bool IsAudio(FeedEnclosure enclosure) =>
        enclosure.Url is not null
        && (enclosure.MimeType?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true
            || enclosure.Url.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase));

    /// <summary>The picture a publisher attached outside the article text: media content, its thumbnail, an image enclosure or the podcast artwork.</summary>
    private static string? LeadImage(FeedItem item)
    {
        var media = item.Media;
        if (media?.Url is { } url && (string.Equals(media.Medium, "image", StringComparison.OrdinalIgnoreCase) || media.MimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true))
        {
            return url.ToString();
        }

        return media?.ThumbnailUrl?.ToString()
            ?? item.Enclosures.FirstOrDefault(e => e.Url is not null && e.MimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)?.Url.ToString()
            ?? item.ITunes?.ImageUrl?.ToString();
    }

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
}
