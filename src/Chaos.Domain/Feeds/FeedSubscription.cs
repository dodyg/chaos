using System.Security.Cryptography;
using System.Text;

namespace Chaos.Domain.Feeds;

public static class FeedSubscription
{
    // A URL maps to the same subscription on each device. The local reader keeps its own feed and article keys.
    public static string Key(string url) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(url)).AsSpan(0, 16)).ToString("D");
}
