using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Rocket.Syndication.Models;
using Rocket.Syndication.Parsing;

namespace Chaos.Server.Web;

/// <summary>The text is not an RSS or Atom feed.</summary>
internal sealed class WebFeedFormatException(string message) : Exception(message);

/// <summary>
/// What the web reader shows of a downloaded feed: the newest 50 articles, each with a plain-text excerpt. Shared by Chaos.Server and the Worker,
/// which differ only in how they download the text (<see cref="WebFeedAddress"/> decides which addresses they may).
/// Parsing is Rocket.Syndication. Throws <see cref="WebFeedFormatException"/> when the text is not a feed.
/// </summary>
internal static class WebFeedArticleReader
{
    private static readonly FeedParserPipeline Pipeline = new([new RssFeedParser(), new AtomFeedParser()], NullLogger<FeedParserPipeline>.Instance);

    public static IReadOnlyList<WebFeedArticle> Read(string text)
    {
        var result = Pipeline.Parse(text);
        if (!result.IsSuccess || result.Feed is not { } feed)
        {
            throw new WebFeedFormatException("That address did not return an RSS or Atom feed.");
        }

        return [.. feed.Items.Select(Map).OrderByDescending(article => article.PublishedAt).DistinctBy(article => article.Id).Take(50)];
    }

    private static WebFeedArticle Map(FeedItem item)
    {
        var title = item.Title?.Trim() ?? string.Empty;
        var link = item.Link?.ToString();
        var id = FirstText(item.Id, item.RssData?.Guid, link, title.Length > 0 ? title : null)
            ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.Content?.Html ?? item.Content?.PlainText ?? string.Empty)));
        var html = FirstText(item.Content?.Html, item.Content?.PlainText);
        return new WebFeedArticle(
            Cap(id, 512), Cap(title, 300), Link(link), item.PublishedDate ?? item.UpdatedDate,
            html is null ? null : Cap(HtmlUtils.StripHtml(html)?.Trim() ?? "", 500));
    }

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static string Cap(string value, int length) => value.Length <= length ? value : value[..length];

    private static string? Link(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && WebFeedAddress.IsFeedAddress(uri) ? uri.AbsoluteUri : null;
}
