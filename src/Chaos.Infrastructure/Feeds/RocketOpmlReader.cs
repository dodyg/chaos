using System.Text;
using Chaos.Application.Abstractions;
using Rocket.OPML;

namespace Chaos.Infrastructure.Feeds;

/// <summary>OPML reading through Rocket.OPML. A feed is an outline with an xmlUrl; the text of the folder outline around it is its category.</summary>
public sealed class RocketOpmlReader : IOpmlReader
{
    public async Task<IReadOnlyList<OpmlFeed>> ReadAsync(string xml, CancellationToken ct)
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        var parsed = await OpmlDocument.ParseAsync(stream, OpmlParserOptions.Default, ct);
        if (!parsed.IsSuccess || parsed.Document is not { } document)
        {
            throw new FeedReaderException("That file is not an OPML document.");
        }

        var feeds = new List<OpmlFeed>();
        Walk(document.Body.Outlines, null, feeds);
        return feeds;
    }

    private static void Walk(IEnumerable<Outline> outlines, string? category, List<OpmlFeed> feeds)
    {
        foreach (var outline in outlines)
        {
            var url = outline.XmlUrl?.Original;
            if (!string.IsNullOrWhiteSpace(url))
            {
                feeds.Add(new OpmlFeed(FirstText(outline.Title, outline.Text) ?? url, url.Trim(), outline.HtmlUrl?.Original, category));
            }

            Walk(outline.Children, string.IsNullOrWhiteSpace(url) ? FirstText(outline.Text, outline.Title) ?? category : category, feeds);
        }
    }

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
}
