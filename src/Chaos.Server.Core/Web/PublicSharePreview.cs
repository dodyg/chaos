using System.Net;

namespace Chaos.Server.Web;

/// <summary>
/// The small HTML page a public link answers with, so a chat or social app that unfurls the link (it reads the first response and runs no
/// script) shows the page's title and its <c>description</c> property. A browser is sent on to the web app at once. A locked page shares
/// only its title: its properties are inside the encrypted text.
/// </summary>
public static class PublicSharePreview
{
    private const int DescriptionLimit = 300;

    public static string Html(WebPublicItem item, string kind, string stream, string id, string secret, string origin)
    {
        var path = $"{kind}/{stream}/{id}/{secret}";
        var locked = item.Markdown.StartsWith("chaos-lock:", StringComparison.Ordinal);
        var title = Title(item, locked);
        var description = locked ? null : DescriptionOf(item.Markdown);
        var target = $"/app/#share/{path}";
        static string E(string text) => WebUtility.HtmlEncode(text);
        var meta = new List<string>
        {
            $"<title>{E(title)}</title>",
            "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />",
            "<meta name=\"robots\" content=\"noindex, nofollow\" />",
            "<meta property=\"og:type\" content=\"article\" />",
            "<meta property=\"og:site_name\" content=\"Chaos\" />",
            $"<meta property=\"og:title\" content=\"{E(title)}\" />",
            $"<meta property=\"og:url\" content=\"{E($"{origin}/share/{path}")}\" />",
            "<meta name=\"twitter:card\" content=\"summary\" />",
        };
        if (description is not null)
        {
            meta.Add($"<meta property=\"og:description\" content=\"{E(description)}\" />");
            meta.Add($"<meta name=\"description\" content=\"{E(description)}\" />");
        }

        meta.Add($"<meta http-equiv=\"refresh\" content=\"0;url={E(target)}\" />");
        return "<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\" />\n" + string.Join("\n", meta)
            + $"\n</head>\n<body>\n<p><a href=\"{E(target)}\">Open {E(title)}</a></p>\n</body>\n</html>\n";
    }

    private static string Title(WebPublicItem item, bool locked)
    {
        if (item.Kind == "page") return item.Title.Length > 0 ? item.Title : "Untitled";
        if (locked) return "Locked note";
        var first = item.Markdown.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? "Note";
        return Clip(first.TrimStart('#', ' ', '>', '-', '*'), 80);
    }

    /// <summary>The <c>description:</c> line of the front matter block at the top of a page, unquoted, or null.</summary>
    public static string? DescriptionOf(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 2 || lines[0].TrimEnd() != "---") return null;
        for (var i = 1; i < lines.Length && lines[i].TrimEnd() != "---"; i++)
        {
            var line = lines[i];
            if (!line.StartsWith("description:", StringComparison.Ordinal)) continue;
            var value = line["description:".Length..].Trim();
            if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
            {
                value = value[1..^1];
            }

            return value.Length == 0 ? null : Clip(value, DescriptionLimit);
        }

        return null;
    }

    private static string Clip(string text, int limit) => text.Length <= limit ? text : text[..(limit - 1)] + "…";
}
