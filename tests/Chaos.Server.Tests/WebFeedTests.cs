using System.Net;
using System.Net.Http.Json;
using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Chaos.Server.Tests.Sharing;
using Chaos.Server.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Chaos.Server.Tests;

[ClassDataSource<PostgresServer>(Shared = SharedType.PerTestSession)]
public sealed class WebFeedTests(PostgresServer postgres)
{
    [Test]
    public async Task OnlySubscriptionsSync_AndThePwaReadsFreshPublisherArticles()
    {
        var fetcher = new Publisher();
        await using var world = new SharingWorld { Server = await TestServer.StartAsync(postgres, configure: services =>
        {
            services.RemoveAll<IFeedFetcher>();
            services.AddSingleton<IFeedFetcher>(fetcher);
        }) };
        var account = await world.AddPersonAsync("rss-owner@example.com", "Ada", devices: 2);
        var outsider = await world.AddPersonAsync("rss-outsider@example.com", "Bo");
        var desktop = account.Desktop;
        var now = desktop.Clock.Now;
        var local = new FeedRecord(Guid.NewGuid().ToString("D"), "https://publisher.example/rss", "Publisher", null, now, now, now, null, "desktop-etag", null);
        await desktop.Store.ExecuteAsync(async (data, ct) =>
        {
            await data.Feeds.AddFeedAsync(local, ct);
            return await data.Feeds.UpsertItemsAsync(local.Id,
                [new(local.Id, "cached", "Desktop-only article", null, null, now, "Desktop-only body", null, null, null, now)], ct);
        });
        await world.SettleAsync();

        var (otherFeeds, otherArticles) = await account.Devices[1].Store.QueryAsync(async (data, ct) =>
            (await data.Feeds.ListFeedsAsync(ct), await data.Feeds.CountItemsAsync(ct)));
        await Assert.That(otherFeeds.Single().Url).IsEqualTo(local.Url);
        await Assert.That(otherFeeds.Single().ETag).IsNull();
        await Assert.That(otherArticles).IsEqualTo(0);
        await using var database = ServerDatabase.Open(world.Server.ConnectionString);
        await Assert.That(await database.SyncChanges.AnyAsync(row => row.Kind == "feed" || row.Kind == "feed_item")).IsFalse();

        using var phone = world.Server.NewBrowser();
        using var login = await WebFlow.SignInAsync(world.Server, phone, account.Email);
        var subscriptions = (await phone.GetFromJsonAsync<WebFeed[]>("/v1/web/feeds"))!;
        var feed = subscriptions.Single();
        await Assert.That(feed.Title).IsEqualTo(local.Title);
        await Assert.That(fetcher.Calls).IsEqualTo(0);
        var path = $"/v1/web/feeds/{feed.Id:D}/articles";
        using var reader = await phone.GetAsync(path);
        var result = (await reader.Content.ReadFromJsonAsync<WebFeedArticles>())!;
        await Assert.That(result.Articles.Single().Title).IsEqualTo("Fresh publisher article");
        await Assert.That(result.Articles.Single().Excerpt).IsEqualTo("Publisher excerpt");
        await Assert.That(reader.Headers.CacheControl!.NoStore).IsTrue();
        await Assert.That(fetcher.Calls).IsEqualTo(1);

        using var otherPhone = world.Server.NewBrowser();
        using var otherLogin = await WebFlow.SignInAsync(world.Server, otherPhone, outsider.Email);
        using var forbidden = await otherPhone.GetAsync(path);
        await Assert.That(forbidden.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await desktop.Store.ExecuteAsync(async (data, ct) => { await data.Feeds.DeleteFeedAsync(local.Id, ct); return 0; });
        await world.SettleAsync();
        using var removed = await phone.GetAsync(path);
        await Assert.That(removed.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(fetcher.Calls).IsEqualTo(1);
    }

    [Test]
    public async Task WebSubscriptionsSyncToDesktopAndCanBeFollowedAgain()
    {
        await using var world = new SharingWorld { Server = await TestServer.StartAsync(postgres) };
        var account = await world.AddPersonAsync("web-feed-owner@example.com", "Ada");
        var outsider = await world.AddPersonAsync("web-feed-outsider@example.com", "Bo");
        using var phone = world.Server.NewBrowser();
        using var login = await WebFlow.SignInAsync(world.Server, phone, account.Email);
        var session = await WebFlow.SessionAsync(phone);
        const string feeds = "/v1/web/feeds";
        var follow = new WebFollowFeed("publisher.example/rss");

        using var withoutToken = await phone.PostAsJsonAsync(feeds + "/follow", follow);
        await Assert.That(withoutToken.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        using var invalid = await WebFlow.PostAsync(phone, session, feeds + "/follow", new WebFollowFeed("file:///feed"));
        await Assert.That(invalid.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var followed = await WebFlow.PostAsync(phone, session, feeds + "/follow", follow);
            await Assert.That(followed.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        }

        var subscription = (await phone.GetFromJsonAsync<WebFeed[]>(feeds))!.Single();
        await Assert.That(subscription.Url).IsEqualTo("https://publisher.example/rss");
        await world.SettleAsync();
        await Assert.That((await account.Desktop.Store.QueryAsync((data, ct) => data.Feeds.ListFeedsAsync(ct))).Single().Url)
            .IsEqualTo(subscription.Url);

        var unfollow = $"{feeds}/{subscription.Id:D}/unfollow";
        using var otherPhone = world.Server.NewBrowser();
        using var otherLogin = await WebFlow.SignInAsync(world.Server, otherPhone, outsider.Email);
        using var forbidden = await WebFlow.PostAsync(otherPhone, await WebFlow.SessionAsync(otherPhone), unfollow);
        await Assert.That(forbidden.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        using var removed = await WebFlow.PostAsync(phone, session, unfollow);
        await Assert.That(removed.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await world.SettleAsync();
        await Assert.That((await account.Desktop.Store.QueryAsync((data, ct) => data.Feeds.ListFeedsAsync(ct))).Count).IsEqualTo(0);
        await Assert.That((await phone.GetFromJsonAsync<WebFeed[]>(feeds))!.Length).IsEqualTo(0);

        using var restored = await WebFlow.PostAsync(phone, session, feeds + "/follow", follow);
        await Assert.That(restored.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That((await phone.GetFromJsonAsync<WebFeed[]>(feeds))!.Single()).IsEqualTo(subscription);
        await world.SettleAsync();
        await Assert.That((await account.Desktop.Store.QueryAsync((data, ct) => data.Feeds.ListFeedsAsync(ct))).Single().Url)
            .IsEqualTo(subscription.Url);
    }

    [Test]
    [Arguments("127.0.0.1", false)]
    [Arguments("10.0.0.1", false)]
    [Arguments("169.254.169.254", false)]
    [Arguments("::ffff:127.0.0.1", false)]
    [Arguments("::1", false)]
    [Arguments("fc00::1", false)]
    [Arguments("8.8.8.8", true)]
    [Arguments("2606:4700::1111", true)]
    public async Task PublisherTransport_AllowsOnlyPublicAddresses(string address, bool expected) =>
        await Assert.That(WebFeedSource.IsPublicAddress(IPAddress.Parse(address))).IsEqualTo(expected);

    private sealed class Publisher : IFeedFetcher
    {
        public int Calls { get; private set; }

        public Task<FeedFetchResult> FetchAsync(Uri address, string? etag, string? lastModified, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new FeedFetchResult(FeedFetchStatus.Content, """
                <rss version="2.0"><channel><title>Publisher</title><link>https://publisher.example/</link><description>Publisher stories</description>
                <item><guid>fresh</guid><title>Fresh publisher article</title><link>https://publisher.example/fresh</link>
                <description>&lt;p&gt;Publisher excerpt&lt;/p&gt;</description></item></channel></rss>
                """, null, null));
        }
    }
}
