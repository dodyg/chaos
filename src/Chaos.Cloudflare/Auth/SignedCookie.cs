using System.Security.Cryptography;
using System.Text;

namespace Chaos.Cloudflare.Auth;

/// <summary>A cookie value that carries its own proof: <c>payload.hmac</c>, signed with the Worker's cookie key.</summary>
internal static class SignedCookie
{
    public static string Sign(string payload, string key) => payload + "." + Mac(payload, key);

    /// <summary>The payload, or null when the signature does not match.</summary>
    public static string? Verify(string? value, string key)
    {
        var dot = value?.LastIndexOf('.') ?? -1;
        if (value is null || dot <= 0)
        {
            return null;
        }

        var payload = value[..dot];
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Mac(payload, key)), Encoding.ASCII.GetBytes(value[(dot + 1)..])) ? payload : null;
    }

    private static string Mac(string payload, string key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes("cookie:" + payload)));
}
