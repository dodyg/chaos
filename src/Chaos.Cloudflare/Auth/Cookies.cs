namespace Chaos.Cloudflare.Auth;

/// <summary>Reading and writing cookies (CLOUDFLARE.md CF5 step 3).</summary>
internal static class Cookies
{
    public static Dictionary<string, string> Parse(string? header)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in (header ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = part.IndexOf('=');
            if (at > 0)
            {
                values[part[..at]] = part[(at + 1)..];
            }
        }

        return values;
    }

    /// <summary>A <c>Set-Cookie</c> value: HttpOnly, SameSite=Lax, Secure on https.</summary>
    public static string Write(string name, string value, bool secure, TimeSpan? maxAge = null, string path = "/", bool httpOnly = true) =>
        $"{name}={value}; Path={path}{(httpOnly ? "; HttpOnly" : "")}; SameSite=Lax" + (secure ? "; Secure" : "") + (maxAge is { } age ? $"; Max-Age={(long)age.TotalSeconds}" : "");
}
