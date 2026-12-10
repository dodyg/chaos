using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Chaos.Feeds;

/// <summary>Plain text from a publisher's markup, for search and short previews. Not a sanitizer: the reader sanitizes what it shows.</summary>
public static partial class FeedHtml
{
    public static string? StripHtml(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return html;
        }

        var withoutBlocks = Blocks().Replace(html, " ");
        var withBreaks = Breaks().Replace(withoutBlocks, " ");
        var withoutTags = Tags().Replace(withBreaks, string.Empty);
        var decoded = WebUtility.HtmlDecode(withoutTags);
        return Whitespace().Replace(decoded, " ").Trim();
    }

    [GeneratedRegex(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Blocks();

    [GeneratedRegex(@"</?(p|br|div|li|ul|ol|h[1-6]|tr|blockquote)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Breaks();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
