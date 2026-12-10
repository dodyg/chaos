using Chaos.Server.Web;
using SharpFlare;

namespace Chaos.Cloudflare.Web;

/// <summary>A feed address the Worker could not read; the message is for the person.</summary>
internal sealed class FeedProblemException(string message) : Exception(message);

/// <summary>
/// Downloads a feed with the Workers <c>fetch</c> (HttpClient cannot load on NetWasm, CLOUDFLARE.md S9). The address rules are Core's
/// <see cref="WebFeedAddress"/>; Workers cannot reach private networks, so the connect-time address filter of Chaos.Server has no counterpart here.
/// </summary>
internal static class CloudflareFeedFetcher
{
    private const int MaxBytes = 5 * 1024 * 1024;

    public static async Task<string> FetchAsync(Uri url)
    {
        if (!WebFeedAddress.IsFeedAddress(url))
        {
            throw new FeedProblemException("That feed address is not available from the web reader.");
        }

        CfResponse response;
        try
        {
            response = await CfFetch.FetchAsync(url.AbsoluteUri, new CfFetchInit
            {
                Headers = new CfHeaders { ["accept"] = "application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.8, */*;q=0.5", ["user-agent"] = "Chaos feed reader" },
            });
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            throw new FeedProblemException("That feed could not be reached.");
        }

        if (response.Status is < 200 or >= 300)
        {
            throw new FeedProblemException($"That feed answered {response.Status}.");
        }

        var text = await response.TextAsync();
        // Characters, not bytes: close enough for a cap that exists to bound memory and CPU, and a feed over it is not a feed worth showing.
        return text.Length > MaxBytes ? throw new FeedProblemException("That feed is too large.") : text;
    }
}
