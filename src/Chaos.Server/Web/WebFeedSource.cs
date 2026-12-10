using System.Net;
using System.Net.Sockets;
using Chaos.Application.Abstractions;
using Chaos.Feeds;
using Chaos.Infrastructure.Feeds;

namespace Chaos.Server.Web;


/// <summary>Reads publisher data on demand. The transport can connect only to public addresses.</summary>
internal sealed class WebFeedSource(IFeedFetcher fetcher)
{
    internal static HttpFeedFetcher CreateFetcher() => new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
        UseProxy = false,
        ConnectCallback = ConnectAsync,
    }), IsFeedAddress, maxBytes: 5 * 1024 * 1024, timeout: TimeSpan.FromSeconds(6));

    public async Task<IReadOnlyList<WebFeedArticle>> ReadAsync(Uri url, CancellationToken ct)
    {
        if (!IsFeedAddress(url))
            throw new FeedReaderException("That feed address is not available from the web reader.");
        var result = await fetcher.FetchAsync(url, null, null, ct);
        try
        {
            return WebFeedArticleReader.Read(result.Text ?? "");
        }
        catch (FeedFormatException error)
        {
            throw new FeedReaderException(error.Message, error);
        }
    }

    internal static bool IsFeedAddress(Uri uri) => WebFeedAddress.IsFeedAddress(uri);

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        // Resolve and connect the selected IP directly. A later DNS answer cannot change the destination.
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        SocketException? last = null;
        foreach (var address in addresses.Where(IsPublicAddress))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException error)
            {
                last = error;
                socket.Dispose();
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
        throw new HttpRequestException("No public feed address could be reached.", last);
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 4)
        {
            return (bytes[0], bytes[1], bytes[2]) is not
                (0 or 10 or 127 or >= 224, _, _) and not (100, >= 64 and <= 127, _) and not (169, 254, _)
                and not (172, >= 16 and <= 31, _) and not (192, 0, 0 or 2) and not (192, 88, 99) and not (192, 168, _)
                and not (198, 18 or 19, _) and not (198, 51, 100) and not (203, 0, 113);
        }
        // Global unicast only, excluding special-purpose, transition, and documentation prefixes.
        return (bytes[0] & 0xe0) == 0x20 && (bytes[0], bytes[1], bytes[2], bytes[3]) is not
            (0x20, 0x01, < 2, _) and not (0x20, 0x01, 0x0d, 0xb8) and not (0x20, 0x02, _, _) and not (0x3f, 0xff, < 16, _);
    }
}
