using System.Text;
using System.Text.Json;
using Chaos.Feeds;
using SharpFlare;

namespace S10Spike;

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private const string Rss = """
        <?xml version="1.0" encoding="ISO-8859-1"?>
        <rss version="2.0" xmlns:media="http://search.yahoo.com/mrss/" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd" xmlns:content="http://purl.org/rss/1.0/modules/content/">
          <channel>
            <title>Example Cast</title><link>https://example.com/</link>
            <item><title>Episode one</title><link>https://example.com/1</link><guid>ep-1</guid>
              <pubDate>Mon, 30 Nov 2026 08:00:00 EST</pubDate>
              <description>&lt;p&gt;Notes &amp;amp; more&lt;/p&gt;</description>
              <content:encoded><![CDATA[<p>Full <b>text</b></p>]]></content:encoded>
              <enclosure url="https://example.com/ep1.mp3" length="1234" type="audio/mpeg"/>
              <media:thumbnail url="https://example.com/thumb.jpg"/></item>
            <item><title>Article two</title><link>https://example.com/2</link><pubDate>Sun, 29 Nov 2026 08:00:00 GMT</pubDate><description>Plain text</description></item>
          </channel>
        </rss>
        """;

    private const string Atom = """
        <?xml version="1.0" encoding="utf-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom"><title>An Atom Blog</title><id>urn:blog</id><link rel="self" href="https://atom.example/feed"/><link href="https://atom.example/"/>
          <entry><title>Hello</title><id>urn:entry-1</id><link href="https://atom.example/hello"/><updated>2026-11-30T08:00:00Z</updated>
            <author><name>Ada</name></author><content type="html">&lt;p&gt;Body&lt;/p&gt;</content></entry>
        </feed>
        """;

    private static readonly CfRouter Router = new CfRouter()
        .Get("/s10/rss", _ => Json(FeedParser.Parse(Rss)))
        .Get("/s10/atom", _ => Json(FeedParser.Parse(Atom)))
        .Get("/s10/bad", _ =>
        {
            try { FeedParser.Parse("<html><body/></html>"); return CfResponse.OkText("no error?"); }
            catch (FeedFormatException e) { return CfResponse.OkText("FeedFormatException: " + e.Message); }
        });

    private static CfResponse Json(FeedDocument feed)
    {
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("title", feed.Title);
            w.WriteString("site", feed.SiteUrl);
            w.WriteStartArray("entries");
            foreach (var e in feed.Entries)
            {
                w.WriteStartObject();
                w.WriteString("id", e.Id); w.WriteString("title", e.Title); w.WriteString("link", e.Link); w.WriteString("author", e.Author);
                w.WriteString("published", e.PublishedUtc?.ToString("O")); w.WriteString("html", e.Html); w.WriteString("image", e.ImageUrl);
                w.WriteString("enclosure", e.EnclosureUrl); w.WriteString("enclosureType", e.EnclosureType);
                w.WriteString("text", FeedHtml.StripHtml(e.Html));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return CfResponse.OkText(Encoding.UTF8.GetString(ms.ToArray()));
    }

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
