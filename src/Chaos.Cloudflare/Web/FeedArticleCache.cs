using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chaos.Server.Web;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Web;

/// <summary>What the cache keeps of a feed: its newest articles and when the publisher was last asked.</summary>
internal sealed record CachedFeedArticles(DateTimeOffset FetchedAt, IReadOnlyList<WebFeedArticle> Articles);

/// <summary>
/// The Feeds page reads articles from Workers KV instead of asking the publisher each time it opens. The key is the feed address, so every
/// account following the same feed shares one entry (feeds are public). An entry is served as it is; the publisher is asked again only when
/// the person presses Refresh, when nothing is cached yet, or in the background once an entry is older than <see cref="StaleAfter"/>.
/// KV is a cache here: if it cannot be read or written, the feed is simply fetched as before.
/// </summary>
internal static class FeedArticleCache
{
    private static readonly TimeSpan StaleAfter = TimeSpan.FromHours(1);
    private static readonly TimeProvider Clock = TimeProvider.System;

    /// <summary>KV drops an entry nobody has refreshed for this long, so unfollowed feeds do not pile up.</summary>
    private const int KeepSeconds = 14 * 24 * 60 * 60;

    public static async Task<IReadOnlyList<WebFeedArticle>> GetAsync(CfRouteContext ctx, Uri url, bool refresh)
    {
        var kv = ctx.Env.GetKv("FEEDS");
        var key = Key(url);
        var cached = await ReadAsync(kv, key);

        if (!refresh && cached is not null)
        {
            if (Clock.GetUtcNow() - cached.FetchedAt > StaleAfter)
            {
                // Stamp it first so the opens that follow do not each start a refresh; a failed refresh is retried after another hour.
                await WriteAsync(kv, key, cached with { FetchedAt = Clock.GetUtcNow() });
                ctx.ExecutionContext.WaitUntil(RefreshQuietlyAsync(kv, key, url));
            }

            return cached.Articles;
        }

        try
        {
            return await FetchAndStoreAsync(kv, key, url);
        }
        catch (Exception error) when (cached is not null && (error is FeedProblemException || error is WebFeedFormatException))
        {
            // Pressing Refresh while the publisher is unreachable still shows what was read last.
            return cached.Articles;
        }
    }

    private static async Task<IReadOnlyList<WebFeedArticle>> FetchAndStoreAsync(CfKvNamespace kv, string key, Uri url)
    {
        var articles = WebFeedArticleReader.Read(await CloudflareFeedFetcher.FetchAsync(url));
        await WriteAsync(kv, key, new CachedFeedArticles(Clock.GetUtcNow(), articles));
        return articles;
    }

    private static async Task RefreshQuietlyAsync(CfKvNamespace kv, string key, Uri url)
    {
        try
        {
            await FetchAndStoreAsync(kv, key, url);
        }
        catch (Exception error) when (error is FeedProblemException || error is WebFeedFormatException)
        {
            // The entry stays as it was; the next open after the stamp's hour tries again.
        }
    }

    private static string Key(Uri url) => "feed:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri)));

    private static async Task<CachedFeedArticles?> ReadAsync(CfKvNamespace kv, string key)
    {
        try
        {
            return await kv.GetTextAsync(key) is { Length: > 0 } json
                ? JsonSerializer.Deserialize(json, WebReadJsonContext.Default.CachedFeedArticles)
                : null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task WriteAsync(CfKvNamespace kv, string key, CachedFeedArticles value)
    {
        try
        {
            await kv.PutAsync(key, JsonSerializer.Serialize(value, WebReadJsonContext.Default.CachedFeedArticles), new CfKvPutOptions { ExpirationTtl = KeepSeconds });
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A cache that cannot be written is not worth failing the read for.
        }
    }
}
