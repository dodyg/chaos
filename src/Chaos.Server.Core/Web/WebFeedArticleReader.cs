using Chaos.Feeds;

namespace Chaos.Server.Web;

/// <summary>
/// What the web reader shows of a downloaded feed: the newest 50 articles, each with a plain-text excerpt. Shared by Chaos.Server and the Worker,
/// which differ only in how they download the text (<see cref="WebFeedAddress"/> decides which addresses they may).
/// Throws <see cref="FeedFormatException"/> when the text is not a feed.
/// </summary>
internal static class WebFeedArticleReader
{
    public static IReadOnlyList<WebFeedArticle> Read(string text) =>
        [.. FeedParser.Parse(text).Entries.OrderByDescending(entry => entry.PublishedUtc)
            .DistinctBy(entry => entry.Id).Take(50).Select(entry => new WebFeedArticle(
                Cap(entry.Id, 512), Cap(entry.Title, 300), Link(entry.Link), entry.PublishedUtc,
                entry.Html is { } html ? Cap(FeedHtml.StripHtml(html)?.Trim() ?? "", 500) : null))];

    private static string Cap(string value, int length) => value.Length <= length ? value : value[..length];

    private static string? Link(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && WebFeedAddress.IsFeedAddress(uri) ? uri.AbsoluteUri : null;
}
