using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Chaos.Application.Feeds;
using Chaos.Infrastructure.Bootstrap;
using Chaos.Infrastructure.Feeds;
using Chaos.Infrastructure.Migrations;
using Chaos.Infrastructure.Sqlite;
using Chaos.Infrastructure.Tests.Testing;

namespace Chaos.Infrastructure.Tests;

/// <summary>The RSS reader against real SQLite and the real Rocket.Syndication and Rocket.OPML parsers; only the network is faked.</summary>
public sealed class FeedReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private const string Rss = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0" xmlns:media="http://search.yahoo.com/mrss/" xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd">
          <channel>
            <title>Example Cast</title>
            <link>https://example.com/</link>
            <description>Things</description>
            <item>
              <title>Episode one</title>
              <link>https://example.com/1</link>
              <guid>ep-1</guid>
              <pubDate>Mon, 30 Nov 2026 08:00:00 GMT</pubDate>
              <description>&lt;p&gt;Notes &lt;img src="https://example.com/a.png"/&gt;&lt;/p&gt;</description>
              <enclosure url="https://example.com/ep1.mp3" length="1234" type="audio/mpeg"/>
              <media:thumbnail url="https://example.com/thumb.jpg"/>
            </item>
            <item>
              <title>Article two</title>
              <link>https://example.com/2</link>
              <guid>art-2</guid>
              <pubDate>Sun, 29 Nov 2026 08:00:00 GMT</pubDate>
              <description>Plain text</description>
            </item>
          </channel>
        </rss>
        """;

    private const string Atom = """
        <?xml version="1.0" encoding="utf-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom">
          <title>An Atom Blog</title>
          <id>urn:blog</id>
          <updated>2026-11-30T08:00:00Z</updated>
          <link href="https://atom.example/" />
          <entry>
            <title>Hello</title>
            <id>urn:entry-1</id>
            <link href="https://atom.example/hello" />
            <updated>2026-11-30T08:00:00Z</updated>
            <author><name>Ada</name></author>
            <content type="html">&lt;p&gt;Body&lt;/p&gt;</content>
          </entry>
        </feed>
        """;

    private const string Opml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <opml version="2.0">
          <head><title>Subscriptions</title></head>
          <body>
            <outline text="News">
              <outline type="rss" text="Alpha" xmlUrl="https://alpha.example/feed.xml" htmlUrl="https://alpha.example/"/>
              <outline type="rss" text="Beta" xmlUrl="https://beta.example/rss"/>
            </outline>
            <outline type="rss" text="Gamma" xmlUrl="https://gamma.example/atom"/>
            <outline type="rss" text="Alpha again" xmlUrl="https://alpha.example/feed.xml"/>
          </body>
        </opml>
        """;

    private sealed class Fetcher(Dictionary<string, string> bodies) : IFeedFetcher
    {
        public int Calls { get; private set; }

        public Task<FeedFetchResult> FetchAsync(Uri address, string? etag, string? lastModified, CancellationToken ct)
        {
            Calls++;
            return bodies.TryGetValue(address.AbsoluteUri, out var text)
                ? Task.FromResult(new FeedFetchResult(FeedFetchStatus.Content, text, "\"v1\"", null))
                : throw new FeedReaderException("The feed was not found at that address.");
        }
    }

    private sealed class Host : IDisposable
    {
        private readonly ChaosStorageHandle _storage;
        private readonly FeedSearchIndex _search;

        public Host(ChaosStorageHandle storage, Fetcher fetcher, TimeProvider clock)
        {
            _storage = storage;
            _search = new FeedSearchIndex(Path.Combine(storage.Options.DataRoot, "feed-index"));
            Commands = new FeedCommands(storage.Store, new RocketOpmlReader(), _search, new SequentialIdGenerator(), clock);
            Refresher = new FeedRefresher(storage.Store, fetcher, new RocketFeedParser(), _search, clock);
        }

        public FeedCommands Commands { get; }
        public FeedRefresher Refresher { get; }
        public IFeedSearch Search => _search;
        public ChaosStorageHandle Storage => _storage;

        public void Dispose()
        {
            _search.Dispose();
            _storage.Dispose();
        }
    }

    private static async Task<Host> StartAsync(params (string Url, string Body)[] feeds)
    {
        var clock = new FixedTimeProvider(Now);
        var storage = await StorageBootstrap.StartAsync(StorageOptions.FromDataRoot(TestPaths.NewDataRoot()), "0.1.0", new SequentialIdGenerator(), clock, CancellationToken.None);
        return new Host(storage, new Fetcher(feeds.ToDictionary(f => f.Url, f => f.Body)), clock);
    }

    [Test]
    public async Task Upgrade_QueuesSubscriptionsWithoutChangingCachedArticles()
    {
        using var db = new SqliteConnectionSource(Path.Combine(TestPaths.NewDataRoot(), "feeds.db")).Open();
        await SqliteMigrationRunner.MigrateAsync(db, CancellationToken.None, 55);
        using var sql = db.CreateCommand();
        sql.CommandText = """
            UPDATE SyncState SET Enabled = 1, AccountId = 'account' WHERE Id = 1;
            INSERT INTO SyncStreams (StreamId, Kind, Cursor, State) VALUES ('account', 'account', 25, 'active'), ('space', 'space', 10, 'active');
            INSERT INTO Feeds (Id, Url, Title, CreatedAtUtc, ETag) VALUES ('local', 'https://example.com/rss', 'My feed', '2026-11-30T00:00:00Z', 'local-etag');
            INSERT INTO FeedItems (FeedId, ExternalId, Title, PublishedUtc, FirstSeenUtc)
            VALUES ('local', 'cached', 'Desktop article', '2026-11-30T00:00:00Z', '2026-11-30T00:00:00Z');
            """;
        await sql.ExecuteNonQueryAsync();
        await SqliteMigrationRunner.MigrateAsync(db, CancellationToken.None);

        sql.CommandText = "SELECT Id FROM FeedSubscriptions WHERE Url = 'https://example.com/rss';";
        await Assert.That((string?)await sql.ExecuteScalarAsync()).IsEqualTo(Chaos.Domain.Feeds.FeedSubscription.Key("https://example.com/rss"));
        sql.CommandText = "SELECT Title FROM FeedItems WHERE FeedId = 'local' AND ExternalId = 'cached';";
        await Assert.That((string?)await sql.ExecuteScalarAsync()).IsEqualTo("Desktop article");
        sql.CommandText = "SELECT ETag FROM Feeds WHERE Id = 'local';";
        await Assert.That((string?)await sql.ExecuteScalarAsync()).IsEqualTo("local-etag");
        sql.CommandText = "SELECT BackfillPending FROM SyncState WHERE Id = 1;";
        await Assert.That((long?)await sql.ExecuteScalarAsync()).IsEqualTo(1L);
        sql.CommandText = "SELECT Cursor FROM SyncStreams WHERE StreamId = 'account';";
        await Assert.That((long?)await sql.ExecuteScalarAsync()).IsEqualTo(0L);
        sql.CommandText = "SELECT Cursor FROM SyncStreams WHERE StreamId = 'space';";
        await Assert.That((long?)await sql.ExecuteScalarAsync()).IsEqualTo(10L);
    }

    [Test]
    public async Task Rss_gives_the_podcast_audio_and_the_lead_image()
    {
        var parsed = new RocketFeedParser().Parse(Rss);

        await Assert.That(parsed.Title).IsEqualTo("Example Cast");
        var episode = parsed.Items.Single(item => item.ExternalId == "ep-1");
        await Assert.That(episode.EnclosureUrl).IsEqualTo("https://example.com/ep1.mp3");
        await Assert.That(episode.EnclosureType).IsEqualTo("audio/mpeg");
        await Assert.That(episode.ImageUrl).IsEqualTo("https://example.com/thumb.jpg");
        await Assert.That(episode.Html).Contains("a.png");
        await Assert.That(parsed.Items.Single(item => item.ExternalId == "art-2").EnclosureUrl).IsNull();
    }

    [Test]
    public async Task An_item_without_a_title_keeps_an_empty_title()
    {
        var parsed = new RocketFeedParser().Parse("""
            <?xml version="1.0"?>
            <rss version="2.0"><channel><title>Micro</title><link>https://m.example/</link><description>d</description>
              <item><link>https://m.example/1#a</link><description>Just a note</description></item>
            </channel></rss>
            """);

        var item = parsed.Items.Single();
        await Assert.That(item.Title).IsEqualTo(string.Empty);
        await Assert.That(item.ExternalId).IsEqualTo("https://m.example/1#a");
        await Assert.That(item.Html).Contains("Just a note");
    }

    [Test]
    public async Task Atom_entries_are_read()
    {
        var parsed = new RocketFeedParser().Parse(Atom);

        await Assert.That(parsed.Title).IsEqualTo("An Atom Blog");
        var entry = parsed.Items.Single();
        await Assert.That(entry.Title).IsEqualTo("Hello");
        await Assert.That(entry.Author).IsEqualTo("Ada");
        await Assert.That(entry.Html).Contains("Body");
    }

    [Test]
    public async Task Opml_preview_lists_each_feed_once_with_its_folder_and_marks_followed_ones()
    {
        using var host = await StartAsync();
        await host.Commands.ImportAsync([new ImportChoice("https://beta.example/rss", "Beta")], CancellationToken.None);

        var candidates = await host.Commands.PreviewOpmlAsync(Opml, CancellationToken.None);

        await Assert.That(candidates.Count).IsEqualTo(3);
        await Assert.That(candidates.Single(c => c.Title == "Alpha").Category).IsEqualTo("News");
        await Assert.That(candidates.Single(c => c.Title == "Gamma").Category).IsNull();
        await Assert.That(candidates.Single(c => c.Title == "Beta").AlreadySubscribed).IsTrue();
        await Assert.That(candidates.Count(c => c.AlreadySubscribed)).IsEqualTo(1);
    }

    [Test]
    public async Task Importing_subscribes_only_the_chosen_feeds()
    {
        using var host = await StartAsync();

        var result = await host.Commands.ImportAsync(
            [new ImportChoice("https://alpha.example/feed.xml", "Alpha"), new ImportChoice("not a url at all ::", null), new ImportChoice("https://alpha.example/feed.xml", "Alpha")],
            CancellationToken.None);

        await Assert.That(result.Added.Count).IsEqualTo(1);
        await Assert.That(result.Invalid).IsEqualTo(0 + 1);
        await Assert.That(result.Skipped).IsEqualTo(1);
        await Assert.That((await host.Commands.ListAsync(CancellationToken.None)).Single().Title).IsEqualTo("Alpha");
    }

    [Test]
    public async Task A_refresh_stores_articles_once()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss));
        var feed = await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);

        var first = await host.Refresher.RefreshAsync();
        await Assert.That(first.Single().Ok).IsTrue();
        await Assert.That(first.Single().NewItems).IsEqualTo(2);

        var items = await host.Commands.ItemsAsync(null, 50, CancellationToken.None);
        await Assert.That(items.Select(i => i.Item.ExternalId).ToArray()).IsEquivalentTo(new[] { "ep-1", "art-2" });
        await Assert.That(items[0].Item.ExternalId).IsEqualTo("ep-1");
        await Assert.That((await host.Commands.ListAsync(CancellationToken.None)).Single().Title).IsEqualTo("Example Cast");

        var second = await host.Refresher.RefreshAsync();
        await Assert.That(second.Single().NewItems).IsEqualTo(0);
        await Assert.That((await host.Commands.ItemsAsync(null, 50, CancellationToken.None)).Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_failing_feed_keeps_its_articles_and_records_the_error()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss));
        await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);
        await host.Refresher.RefreshAsync();
        await host.Commands.SubscribeAsync("https://gone.example/feed", CancellationToken.None);

        var outcomes = await host.Refresher.RefreshAsync();

        await Assert.That(outcomes.Count(o => !o.Ok)).IsEqualTo(1);
        var gone = (await host.Commands.ListAsync(CancellationToken.None)).Single(f => f.Url.Contains("gone.example"));
        await Assert.That(gone.LastError).IsEqualTo("The feed was not found at that address.");
        await Assert.That((await host.Commands.ItemsAsync(null, 50, CancellationToken.None)).Count).IsEqualTo(2);
    }

    [Test]
    public async Task The_interval_decides_which_feeds_are_due()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss));
        await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);
        await Assert.That(await host.Commands.GetSettingsAsync(CancellationToken.None)).IsEqualTo(FeedSettingsRecord.Default);

        await host.Refresher.RefreshAsync(onlyDue: true); // never fetched: due
        var again = await host.Refresher.RefreshAsync(onlyDue: true); // the clock has not moved: not due
        await Assert.That(again.Count).IsEqualTo(0);

        await host.Commands.SetSettingsAsync(FeedSettingsRecord.Default with { RefreshMinutes = 1 }, CancellationToken.None);
        await Assert.That((await host.Commands.GetSettingsAsync(CancellationToken.None)).RefreshMinutes).IsEqualTo(1);
        await Assert.That(async () => await host.Commands.SetSettingsAsync(FeedSettingsRecord.Default with { RefreshMinutes = 0 }, CancellationToken.None)).Throws<AppException>();
        await Assert.That(async () => await host.Commands.SetSettingsAsync(FeedSettingsRecord.Default with { MaxItemsPerFeed = 5 }, CancellationToken.None)).Throws<AppException>();
        await Assert.That(async () => await host.Commands.SetSettingsAsync(FeedSettingsRecord.Default with { ExpireDays = -1 }, CancellationToken.None)).Throws<AppException>();
    }

    [Test]
    public async Task Unsubscribing_removes_the_feed_and_its_articles()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss));
        var feed = await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);
        await host.Refresher.RefreshAsync();

        await host.Commands.UnsubscribeAsync(feed.Id, CancellationToken.None);

        await Assert.That((await host.Commands.ListAsync(CancellationToken.None)).Count).IsEqualTo(0);
        await Assert.That((await host.Commands.ItemsAsync(null, 50, CancellationToken.None)).Count).IsEqualTo(0);
    }

    private static string ManyItems(int count)
    {
        var items = string.Join("", Enumerable.Range(0, count).Select(i =>
            $"<item><title>Post {i:00}</title><link>https://big.example/{i}</link><guid>g{i}</guid><pubDate>{Now.AddHours(-i).ToString("R", System.Globalization.CultureInfo.InvariantCulture)}</pubDate><description>Body {i}</description></item>"));
        return $"<?xml version=\"1.0\"?><rss version=\"2.0\"><channel><title>Big</title><link>https://big.example/</link><description>d</description>{items}</channel></rss>";
    }

    [Test]
    public async Task Each_feed_keeps_only_the_newest_articles_the_settings_allow()
    {
        using var host = await StartAsync(("https://big.example/feed", ManyItems(30)));
        await host.Commands.SubscribeAsync("https://big.example/feed", CancellationToken.None);
        await host.Refresher.RefreshAsync();
        await Assert.That((await host.Commands.ItemsAsync(null, 500, CancellationToken.None)).Count).IsEqualTo(30);

        await host.Commands.SetSettingsAsync(FeedSettingsRecord.Default with { MaxItemsPerFeed = 10 }, CancellationToken.None); // applied at once

        var kept = await host.Commands.ItemsAsync(null, 500, CancellationToken.None);
        await Assert.That(kept.Count).IsEqualTo(10);
        await Assert.That(kept[0].Item.Title).IsEqualTo("Post 00");
        await Assert.That(kept[^1].Item.Title).IsEqualTo("Post 09");
        await host.Refresher.RefreshAsync(); // the next fetch does not bring the dropped ones back
        await Assert.That((await host.Commands.ItemsAsync(null, 500, CancellationToken.None)).Count).IsEqualTo(10);

        await host.Refresher.EnsureSearchIndexAsync(); // the index follows the database
        await Assert.That(await host.Search.CountAsync(CancellationToken.None)).IsEqualTo(10);
        await Assert.That((await host.Commands.ItemsAsync("Post 25", 10, CancellationToken.None)).Count).IsEqualTo(0);
    }

    [Test]
    public async Task Articles_older_than_the_expiry_are_deleted_and_not_stored_again()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss)); // Episode one: 1 hour old, Article two: 25 hours old
        await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);
        await host.Refresher.RefreshAsync();
        await Assert.That((await host.Commands.ItemsAsync(null, 50, CancellationToken.None)).Count).IsEqualTo(2);

        await host.Commands.SetSettingsAsync(FeedSettingsRecord.Default with { ExpireDays = 1 }, CancellationToken.None);

        var left = await host.Commands.ItemsAsync(null, 50, CancellationToken.None);
        await Assert.That(left.Select(r => r.Item.Title).ToArray()).IsEquivalentTo(new[] { "Episode one" });
        var again = await host.Refresher.RefreshAsync();
        await Assert.That(again.Single().NewItems).IsEqualTo(0); // the expired article is not re-added on every fetch
        await Assert.That((await host.Commands.ItemsAsync(null, 50, CancellationToken.None)).Count).IsEqualTo(1);

        await host.Commands.SetSettingsAsync(FeedSettingsRecord.Default, CancellationToken.None); // never expire: nothing more is deleted
        await host.Refresher.ApplyRetentionAsync();
        await Assert.That((await host.Commands.ItemsAsync(null, 50, CancellationToken.None)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task The_scheduled_retention_pass_expires_articles_without_a_fetch()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss));
        await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);
        await host.Refresher.RefreshAsync();
        await host.Storage.Store.ExecuteAsync(async (session, ct) =>
        {
            await session.Feeds.SetSettingsAsync(FeedSettingsRecord.Default with { ExpireDays = 1 }, ct); // set behind the commands' back
            return 0;
        });

        await host.Refresher.ApplyRetentionAsync();

        await Assert.That((await host.Commands.ItemsAsync(null, 50, CancellationToken.None)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task Many_feeds_can_be_unfollowed_at_once()
    {
        using var host = await StartAsync();
        var result = await host.Commands.ImportAsync(
            [new ImportChoice("https://a.example/f", "A"), new ImportChoice("https://b.example/f", "B"), new ImportChoice("https://c.example/f", "C")], CancellationToken.None);

        var removed = await host.Commands.UnsubscribeManyAsync([result.Added[0].Id, result.Added[2].Id, result.Added[2].Id, "missing"], CancellationToken.None);

        await Assert.That(removed).IsEqualTo(2);
        await Assert.That((await host.Commands.ListAsync(CancellationToken.None)).Single().Title).IsEqualTo("B");
    }

    [Test]
    public async Task Search_finds_articles_by_title_and_text_with_every_word_required()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss));
        await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);
        await host.Refresher.RefreshAsync();

        string[] Titles(IReadOnlyList<Chaos.Application.Contracts.FeedItemWithFeed> rows) => [.. rows.Select(r => r.Item.Title)];

        await Assert.That(Titles(await host.Commands.ItemsAsync("episode", 50, CancellationToken.None))).IsEquivalentTo(new[] { "Episode one" });
        await Assert.That(Titles(await host.Commands.ItemsAsync("plain text", 50, CancellationToken.None))).IsEquivalentTo(new[] { "Article two" });
        await Assert.That(Titles(await host.Commands.ItemsAsync("plain episode", 50, CancellationToken.None)).Length).IsEqualTo(0);
        await Assert.That(Titles(await host.Commands.ItemsAsync("Example Cast", 50, CancellationToken.None)).Length).IsEqualTo(2); // the feed name is searchable
        await Assert.That(Titles(await host.Commands.ItemsAsync("notes", 50, CancellationToken.None))).IsEquivalentTo(new[] { "Episode one" }); // article text, markup stripped
        await Assert.That(Titles(await host.Commands.ItemsAsync("\"plain text\" OR episode", 50, CancellationToken.None)).Length).IsEqualTo(2);
        await Assert.That(Titles(await host.Commands.ItemsAsync("ep*", 50, CancellationToken.None))).IsEquivalentTo(new[] { "Episode one" });
        await Assert.That(Titles(await host.Commands.ItemsAsync("\"unterminated", 50, CancellationToken.None)).Length).IsEqualTo(0); // bad syntax does not throw
        await Assert.That((await host.Commands.ItemsAsync("   ", 50, CancellationToken.None)).Count).IsEqualTo(2); // blank means the river
    }

    [Test]
    public async Task Unfollowing_removes_the_feeds_articles_from_search()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss));
        var feed = await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);
        await host.Refresher.RefreshAsync();
        await Assert.That(await host.Search.CountAsync(CancellationToken.None)).IsEqualTo(2);

        await host.Commands.UnsubscribeAsync(feed.Id, CancellationToken.None);

        await Assert.That(await host.Search.CountAsync(CancellationToken.None)).IsEqualTo(0);
        await Assert.That((await host.Search.SearchAsync("episode", 10, CancellationToken.None)).Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_missing_or_stale_index_is_rebuilt_from_the_database()
    {
        using var host = await StartAsync(("https://example.com/feed", Rss));
        var feed = await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None);
        await host.Refresher.RefreshAsync();
        await host.Search.RemoveFeedsAsync([feed.Id], CancellationToken.None); // the index lost everything the database still has
        await host.Search.RebuildAsync([new FeedSearchDocument("gone", "x", "Ghost", "Gone", null, null)], CancellationToken.None); // and holds something it should not

        await host.Refresher.EnsureSearchIndexAsync();

        await Assert.That(await host.Search.CountAsync(CancellationToken.None)).IsEqualTo(2);
        await Assert.That((await host.Commands.ItemsAsync("ghost", 10, CancellationToken.None)).Count).IsEqualTo(0);
        await Assert.That((await host.Commands.ItemsAsync("episode", 10, CancellationToken.None)).Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_second_subscription_to_the_same_address_is_refused()
    {
        using var host = await StartAsync();
        await host.Commands.SubscribeAsync("example.com/feed", CancellationToken.None);

        await Assert.That(async () => await host.Commands.SubscribeAsync("https://example.com/feed", CancellationToken.None)).Throws<AppException>();
        await Assert.That(async () => await host.Commands.SubscribeAsync("ftp://example.com/feed", CancellationToken.None)).Throws<AppException>();
    }
}
