using System.Security.Cryptography;
using System.Text;

namespace Chaos.Cloudflare.Auth;

/// <summary>
/// Antiforgery for the sign-in forms without Data Protection: a random token in a cookie, and in the form the HMAC of that
/// token under the Worker's cookie key. A form is accepted only when its field is the HMAC of the cookie's token, which
/// another site can neither read nor forge.
/// </summary>
internal static class Csrf
{
    public const string CookieName = "chaos.csrf";
    public const string FieldName = "__RequestVerificationToken";

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string FieldFor(string cookieToken, string key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes("csrf:" + cookieToken)));

    public static bool Valid(string? cookieToken, string? field, string key) =>
        !string.IsNullOrEmpty(cookieToken) && !string.IsNullOrEmpty(field)
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(FieldFor(cookieToken, key)), Encoding.ASCII.GetBytes(field));
}
