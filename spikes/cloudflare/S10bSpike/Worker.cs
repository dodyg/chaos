using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Rocket.Syndication.Parsing;
using SharpFlare;

namespace S10bSpike;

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

    private static readonly FeedParserPipeline Pipeline = new([new RssFeedParser(), new AtomFeedParser()], NullLogger<FeedParserPipeline>.Instance);

    private static readonly CfRouter Router = new CfRouter()
        .Get("/s10b/rss", _ => Describe(Rss))
        .Get("/s10b/atom", _ => Describe(Atom))
        .Get("/s10b/bad", _ => Describe("<html><body/></html>"));

    private static CfResponse Describe(string text)
    {
        var result = Pipeline.Parse(text);
        if (!result.IsSuccess || result.Feed is not { } feed)
        {
            return CfResponse.OkText("not a feed");
        }

        var sb = new StringBuilder();
        sb.Append("title=").Append(feed.Title).Append(" link=").Append(feed.Link).Append(" items=").Append(feed.Items.Count);
        foreach (var item in feed.Items)
        {
            sb.Append("\n- ").Append(item.Title).Append(" | ").Append(item.Id).Append(" | ").Append(item.PublishedDate?.ToString("O"))
              .Append(" | ").Append(item.Content?.Html ?? item.Content?.PlainText)
              .Append(" | enclosures=").Append(item.Enclosures.Count).Append(" | thumb=").Append(item.Media?.ThumbnailUrl);
        }

        return CfResponse.OkText(sb.ToString());
    }

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
