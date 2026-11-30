using System.Net;
using System.Text;
using Chaos.Application.Abstractions;

namespace Chaos.Infrastructure.Feeds;

/// <summary>
/// Downloads an RSS or Atom feed: http or https, a conditional GET with ETag and If-Modified-Since, a 10 MiB cap,
/// a 30 s timeout and at most 5 redirects (each hop checked here).
/// </summary>
public sealed class HttpFeedFetcher : IFeedFetcher, IDisposable
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MaxRedirects = 5;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;

    public HttpFeedFetcher()
        : this(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan })
    {
    }

    /// <summary>Tests pass a client over a fake handler; it must not follow redirects itself.</summary>
    public HttpFeedFetcher(HttpClient http) => _http = http;

    public async Task<FeedFetchResult> FetchAsync(Uri address, string? etag, string? lastModified, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var current = address;
        try
        {
            for (var hop = 0; ; hop++)
            {
                if (current.Scheme is not ("http" or "https"))
                {
                    throw new FeedReaderException("Feeds must use an http:// or https:// address.");
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                request.Headers.UserAgent.ParseAdd("Chaos-FeedReader/1.0");
                request.Headers.Accept.ParseAdd("application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.8, */*;q=0.5");
                if (!string.IsNullOrEmpty(etag))
                {
                    request.Headers.TryAddWithoutValidation("If-None-Match", etag);
                }

                if (!string.IsNullOrEmpty(lastModified))
                {
                    request.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);
                }

                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode == HttpStatusCode.NotModified)
                {
                    return new FeedFetchResult(FeedFetchStatus.NotModified, null, etag, lastModified);
                }

                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (hop >= MaxRedirects || response.Headers.Location is not { } location)
                    {
                        throw new FeedReaderException("The feed address redirects too many times.");
                    }

                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new FeedReaderException(response.StatusCode switch
                    {
                        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The feed refused access.",
                        HttpStatusCode.NotFound or HttpStatusCode.Gone => "The feed was not found at that address.",
                        _ => $"The feed server answered {(int)response.StatusCode}.",
                    });
                }

                if (response.Content.Headers.ContentLength is { } length && length > MaxBytes)
                {
                    throw new FeedReaderException("The feed is larger than 10 MB, which is more than Chaos will download.");
                }

                var text = await ReadCappedAsync(response.Content, timeout.Token);
                return new FeedFetchResult(FeedFetchStatus.Content, text, response.Headers.ETag?.ToString(),
                    response.Content.Headers.LastModified?.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FeedReaderException("The feed did not answer within 30 seconds.");
        }
        catch (HttpRequestException)
        {
            throw new FeedReaderException("Chaos could not reach the feed. Check the address and the connection.");
        }
    }

    private static async Task<string> ReadCappedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxBytes)
            {
                throw new FeedReaderException("The feed is larger than 10 MB, which is more than Chaos will download.");
            }
        }

        var encoding = Encoding.UTF8;
        if (content.Headers.ContentType?.CharSet is { } charset)
        {
            try
            {
                encoding = Encoding.GetEncoding(charset.Trim('"'));
            }
            catch (ArgumentException)
            {
                // An unknown charset name: UTF-8 is what nearly every feed uses.
            }
        }

        return encoding.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    public void Dispose() => _http.Dispose();
}
