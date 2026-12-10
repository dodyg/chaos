using Chaos.Server.Web;

namespace Chaos.Server.Core.Tests;

/// <summary>The web reader's article list over Rocket.Syndication. The Worker runs the same code.</summary>
public sealed class WebFeedArticleReaderTests
{
    private const string Rss = """
        <?xml version="1.0" encoding="ISO-8859-1"?>
        <rss version="2.0" xmlns:media="http://search.yahoo.com/mrss/" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/">
          <channel>
            <title> Example Cast </title>
            <link>https://example.com/</link>
            <item>
              <title>Episode one</title><link>https://example.com/1</link><guid>ep-1</guid>
              <pubDate>Mon, 30 Nov 2026 08:00:00 EST</pubDate>
              <dc:creator>Ada</dc:creator>
              <description>&lt;p&gt;Notes &amp;amp; more&lt;/p&gt;</description>
              <content:encoded><![CDATA[<p>Full <b>text</b></p>]]></content:encoded>
              <enclosure url="https://example.com/ep1.mp3" length="1234" type="audio/mpeg"/>
              <media:thumbnail url="https://example.com/thumb.jpg"/>
            </item>
            <item><title>Article two</title><link>https://example.com/2</link><pubDate>Sun, 29 Nov 2026 08:00:00 GMT</pubDate><description>Plain text</description></item>
            <item><description>No title, no link</description></item>
          </channel>
        </rss>
        """;

    private const string Atom = """
        <?xml version="1.0" encoding="utf-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom">
          <title>An Atom Blog</title><id>urn:blog</id>
          <link rel="self" href="https://atom.example/feed"/><link href="https://atom.example/"/>
          <entry><title>Hello</title><id>urn:entry-1</id><link href="https://atom.example/hello"/>
            <updated>2026-11-30T08:00:00Z</updated><author><name>Ada</name></author>
            <content type="html">&lt;p&gt;Body&lt;/p&gt;</content></entry>
          <entry><title type="text">A &amp; B</title><id>urn:entry-2</id><summary type="xhtml"><div xmlns="http://www.w3.org/1999/xhtml"><p>Sum</p></div></summary>
            <link rel="enclosure" type="audio/mpeg" href="https://atom.example/a.mp3"/></entry>
        </feed>
        """;

    [Test]
    public async Task Rss_GivesNewestFirstWithAPlainExcerptAndOnlyFeedLinks()
    {
        var articles = WebFeedArticleReader.Read(Rss);

        await Assert.That(articles.Count).IsEqualTo(3);
        await Assert.That(articles[0].Id).IsEqualTo("ep-1");
        await Assert.That(articles[0].Title).IsEqualTo("Episode one");
        await Assert.That(articles[0].PublishedAt).IsEqualTo(new DateTimeOffset(2026, 11, 30, 13, 0, 0, TimeSpan.Zero));
        await Assert.That(articles[0].Excerpt).IsEqualTo("Full text");
        await Assert.That(articles[1].Id).IsEqualTo("https://example.com/2");
        await Assert.That(articles[1].Link).IsEqualTo("https://example.com/2");
        await Assert.That(articles[2].Title).IsEqualTo("");
        await Assert.That(articles[2].Id.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Atom_EntriesAreRead()
    {
        var articles = WebFeedArticleReader.Read(Atom);

        await Assert.That(articles.Count).IsEqualTo(2);
        var hello = articles.Single(article => article.Id == "urn:entry-1");
        await Assert.That(hello.Link).IsEqualTo("https://atom.example/hello");
        await Assert.That(hello.Excerpt).IsEqualTo("Body");
        await Assert.That(articles.Single(article => article.Id == "urn:entry-2").Title).IsEqualTo("A & B");
    }

    [Test]
    [Arguments("<html><body/></html>")]
    [Arguments("not xml at all")]
    [Arguments("<rss><channel><title>Cut off")]
    [Arguments("")]
    [Arguments("<!DOCTYPE rss [<!ENTITY x \"boom\">]><rss><channel><title>&x;</title></channel></rss>")]
    public async Task ATextThatIsNotAFeed_IsRefused(string text) =>
        await Assert.That(() => WebFeedArticleReader.Read(text)).Throws<WebFeedFormatException>();

    [Test]
    public async Task ADeeplyNestedDocument_IsRefused() =>
        await Assert.That(() => WebFeedArticleReader.Read("<rss><channel>" + string.Concat(Enumerable.Repeat("<a>", 200)) + string.Concat(Enumerable.Repeat("</a>", 200)) + "</channel></rss>"))
            .Throws<WebFeedFormatException>();
}
