using Chaos.Application.Abstractions;
using Chaos.Feeds;

namespace Chaos.Infrastructure.Feeds;

/// <summary>The reader's <see cref="IFeedParser"/> over <see cref="FeedParser"/> (XmlEssentials), the same parser the Cloudflare Worker runs.</summary>
public sealed class XmlFeedParser : IFeedParser
{
    public ParsedFeed Parse(string text)
    {
        FeedDocument document;
        try
        {
            document = FeedParser.Parse(text);
        }
        catch (FeedFormatException error)
        {
            throw new FeedReaderException(error.Message, error);
        }

        return new ParsedFeed(document.Title, document.SiteUrl, [.. document.Entries.Select(Map)]);
    }

    private static ParsedFeedItem Map(FeedEntry entry) =>
        new(entry.Id, entry.Title, entry.Link, entry.Author, entry.PublishedUtc, entry.Html, entry.ImageUrl, entry.EnclosureUrl, entry.EnclosureType);
}
