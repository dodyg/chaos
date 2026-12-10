using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CloudNimble.Text.Xml;

namespace Chaos.Feeds;

/// <summary>
/// RSS 2.0 and Atom 1.0 reading on XmlEssentials: no System.Xml, so it also runs in a NetWasm Worker. One implementation for the server,
/// the desktop and the Worker. A DOCTYPE without an internal subset is dropped before parsing; one with a subset is refused (no entities, ever).
/// </summary>
public static partial class FeedParser
{
    private const string AtomNs = "http://www.w3.org/2005/Atom";
    private const string ContentNs = "http://purl.org/rss/1.0/modules/content/";
    private const string DcNs = "http://purl.org/dc/elements/1.1/";
    private const string MediaNs = "http://search.yahoo.com/mrss/";
    private const string ITunesNs = "http://www.itunes.com/dtds/podcast-1.0.dtd";

    private static readonly XmlDocumentOptions Limits = new() { MaxDepth = 64 };

    public static FeedDocument Parse(string text)
    {
        XmlDocument document;
        try
        {
            document = XmlDocument.Parse(DropPlainDoctype(text), Limits);
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException or ArgumentException)
        {
            throw new FeedFormatException("That address did not return valid feed XML.", error);
        }

        using (document)
        {
            var root = document.RootElement;
            return root.LocalName switch
            {
                "rss" or "RDF" => ReadRss(root),
                "feed" => ReadAtom(root),
                _ => throw new FeedFormatException("That address did not return an RSS or Atom feed."),
            };
        }
    }

    private static FeedDocument ReadRss(XmlElement root)
    {
        // RSS 2.0 wraps the items in a channel; RSS 1.0 (RDF) puts the items next to it.
        var channel = Child(root, "channel") ?? throw new FeedFormatException("That address did not return an RSS or Atom feed.");
        var entries = new List<FeedEntry>();
        foreach (var node in root.RootChildren(channel))
        {
            if (Is(node, "item"))
            {
                entries.Add(ReadRssItem(node));
            }
        }

        return new FeedDocument(Trim(Text(Child(channel, "title"))) ?? string.Empty, Absolute(Text(Child(channel, "link"))), entries);
    }

    private static FeedEntry ReadRssItem(XmlElement item)
    {
        var title = Trim(Text(Child(item, "title"))) ?? string.Empty;
        var link = Absolute(Text(Child(item, "link")));
        var html = First(Text(Child(item, ContentNs, "encoded")), Text(Child(item, "description")));
        string? enclosureUrl = null, enclosureType = null, image = null, thumbnail = null, mediaImage = null, itunesImage = null;
        foreach (var node in item.EnumerateChildren())
        {
            if (Is(node, "enclosure"))
            {
                var url = Absolute(Attr(node, "url"));
                var type = Attr(node, "type");
                if (url is null)
                {
                    continue;
                }
                if (enclosureUrl is null && IsAudio(url, type))
                {
                    (enclosureUrl, enclosureType) = (url, type ?? "audio/mpeg");
                }
                else if (image is null && type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)
                {
                    image = url;
                }
            }
            else if (node.NamespaceUri == MediaNs && node.LocalName == "content")
            {
                var url = Absolute(Attr(node, "url"));
                var type = Attr(node, "type");
                if (mediaImage is null && url is not null && (string.Equals(Attr(node, "medium"), "image", StringComparison.OrdinalIgnoreCase) || type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true))
                {
                    mediaImage = url;
                }
                thumbnail ??= Absolute(Attr(Child(node, MediaNs, "thumbnail"), "url"));
            }
            else if (node.NamespaceUri == MediaNs && node.LocalName == "thumbnail")
            {
                thumbnail ??= Absolute(Attr(node, "url"));
            }
            else if (node.NamespaceUri == ITunesNs && node.LocalName == "image")
            {
                itunesImage ??= Absolute(Attr(node, "href"));
            }
        }

        var guid = Trim(Text(Child(item, "guid")));
        var author = First(Text(Child(item, "author")), Text(Child(item, DcNs, "creator")), Text(Child(item, ITunesNs, "author")));
        var published = Date(Text(Child(item, "pubDate"))) ?? Date(Text(Child(item, DcNs, "date")));
        return new FeedEntry(IdOf(guid, link, title, html), title, link, author, published, html, mediaImage ?? thumbnail ?? image ?? itunesImage, enclosureUrl, enclosureType);
    }

    private static FeedDocument ReadAtom(XmlElement feed)
    {
        var entries = new List<FeedEntry>();
        foreach (var node in feed.EnumerateChildren())
        {
            if (Is(node, "entry"))
            {
                entries.Add(ReadAtomEntry(node));
            }
        }

        return new FeedDocument(AtomTitle(Child(feed, "title")) ?? string.Empty, AtomLink(feed), entries);
    }

    private static FeedEntry ReadAtomEntry(XmlElement entry)
    {
        var title = AtomTitle(Child(entry, "title")) ?? string.Empty;
        var link = AtomLink(entry);
        var html = First(AtomText(Child(entry, "content")), AtomText(Child(entry, "summary")));
        string? enclosureUrl = null, enclosureType = null, image = null;
        foreach (var node in entry.EnumerateChildren())
        {
            if (Is(node, "link") && Attr(node, "rel") == "enclosure" && Absolute(Attr(node, "href")) is { } url)
            {
                var type = Attr(node, "type");
                if (enclosureUrl is null && IsAudio(url, type))
                {
                    (enclosureUrl, enclosureType) = (url, type ?? "audio/mpeg");
                }
                else if (image is null && type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)
                {
                    image = url;
                }
            }
            else if (node.NamespaceUri == MediaNs && node.LocalName is "thumbnail" or "content")
            {
                image ??= Absolute(Attr(node, "url"));
            }
        }

        var author = First(Text(Child(Child(entry, "author"), "name")), Text(Child(entry, DcNs, "creator")));
        var published = Date(Text(Child(entry, "published"))) ?? Date(Text(Child(entry, "updated"))) ?? Date(Text(Child(entry, DcNs, "date")));
        return new FeedEntry(IdOf(Trim(Text(Child(entry, "id"))), link, title, html), title, link, author, published, html, image, enclosureUrl, enclosureType);
    }

    /// <summary>The alternate link (or the one with no rel); a feed's own address is not a site.</summary>
    private static string? AtomLink(XmlElement parent)
    {
        string? fallback = null;
        foreach (var node in parent.EnumerateChildren())
        {
            if (!Is(node, "link"))
            {
                continue;
            }
            var href = Absolute(Attr(node, "href"));
            var rel = Attr(node, "rel");
            if (href is null)
            {
                continue;
            }
            if (rel is null or "alternate")
            {
                return href;
            }
            if (rel is not ("self" or "enclosure" or "edit" or "replies"))
            {
                fallback ??= href;
            }
        }

        return fallback;
    }

    /// <summary>A title is plain text; Atom allows markup in one (type html or xhtml), which is reduced to its text.</summary>
    private static string? AtomTitle(XmlElement? element) =>
        element is { } node ? Trim(Attr(node, "type") is "html" or "xhtml" ? FeedHtml.StripHtml(AtomText(node)) : Text(node)) : null;

    /// <summary>Atom text is escaped HTML for type text, markup for html and an XHTML div for xhtml; the reader stores HTML for all three.</summary>
    private static string? AtomText(XmlElement? element)
    {
        if (element is not { } node)
        {
            return null;
        }
        var type = Attr(node, "type");
        if (type == "xhtml")
        {
            foreach (var div in node.EnumerateChildren())
            {
                if (div.LocalName == "div")
                {
                    return InnerXml(div);
                }
            }
            return Text(node);
        }
        var text = Text(node);
        return type is null or "text" && text is not null ? WebUtility.HtmlEncode(text) : text;
    }

    /// <summary>The markup inside an element: the raw XML minus its own start and end tag.</summary>
    private static string InnerXml(XmlElement element)
    {
        var raw = element.GetRawXml();
        var open = raw.IndexOf('>');
        var close = raw.LastIndexOf("</", StringComparison.Ordinal);
        return open < 0 || raw[open - 1] == '/' || close <= open ? string.Empty : raw[(open + 1)..close];
    }

    private static string IdOf(string? id, string? link, string title, string? html) =>
        First(id, link, title.Length > 0 ? title : null)
        ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html ?? string.Empty)));

    private static bool IsAudio(string url, string? type) =>
        type?.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) == true
        || (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase));

    private static XmlElement? Child(XmlElement? parent, string name)
    {
        if (parent is not { } element)
        {
            return null;
        }
        foreach (var node in element.EnumerateChildren())
        {
            if (Is(node, name))
            {
                return node;
            }
        }
        return null;
    }

    private static XmlElement? Child(XmlElement? parent, string ns, string name)
    {
        if (parent is not { } element)
        {
            return null;
        }
        foreach (var node in element.EnumerateChildren())
        {
            if (node.NamespaceUri == ns && node.LocalName == name)
            {
                return node;
            }
        }
        return null;
    }

    /// <summary>A core element: no namespace (RSS) or the Atom one.</summary>
    private static bool Is(XmlElement node, string name) => node.LocalName == name && (node.NamespaceUri.Length == 0 || node.NamespaceUri == AtomNs || node.NamespaceUri.StartsWith("http://purl.org/rss/1.0/", StringComparison.Ordinal));

    private static string? Text(XmlElement? element) => element is { } node ? node.GetInnerText() : null;

    private static string? Attr(XmlElement? element, string name) => element is { } node && node.TryGetAttribute(name, out var value) ? Trim(value.GetString()) : null;

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? First(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static string? Absolute(string? value) => Trim(value) is { } text && Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri.ToString() : null;

    private static IEnumerable<XmlElement> RootChildren(this XmlElement root, XmlElement channel)
    {
        foreach (var node in channel.EnumerateChildren())
        {
            yield return node;
        }
        foreach (var node in root.EnumerateChildren())
        {
            yield return node;
        }
    }

    private static readonly (string Zone, string Offset)[] Zones =
        [("UT", "+0000"), ("GMT", "+0000"), ("EST", "-0500"), ("EDT", "-0400"), ("CST", "-0600"), ("CDT", "-0500"), ("MST", "-0700"), ("MDT", "-0600"), ("PST", "-0800"), ("PDT", "-0700")];

    /// <summary>RFC 822 (RSS) and ISO 8601 (Atom, Dublin Core), including the zone names RFC 822 allows.</summary>
    internal static DateTimeOffset? Date(string? value)
    {
        if (Trim(value) is not { } text)
        {
            return null;
        }
        const DateTimeStyles styles = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, styles, out var parsed))
        {
            return parsed;
        }
        foreach (var (zone, offset) in Zones)
        {
            if (text.EndsWith(" " + zone, StringComparison.OrdinalIgnoreCase) && DateTimeOffset.TryParse(text[..^zone.Length] + offset, CultureInfo.InvariantCulture, styles, out parsed))
            {
                return parsed;
            }
        }
        return null;
    }

    private static string DropPlainDoctype(string text)
    {
        var start = text.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return text;
        }
        var match = PlainDoctype().Match(text, start);
        return match.Success && match.Index == start ? text.Remove(start, match.Length) : text;
    }

    [GeneratedRegex(@"<!DOCTYPE[^\[>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex PlainDoctype();
}
