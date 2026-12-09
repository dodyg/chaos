namespace Chaos.Cloudflare.Auth;

/// <summary>An <c>application/x-www-form-urlencoded</c> body, as the OAuth endpoints receive it.</summary>
internal static class Form
{
    public static Dictionary<string, string> Parse(string body)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=');
            var name = Decode(at < 0 ? pair : pair[..at]);
            values[name] = at < 0 ? "" : Decode(pair[(at + 1)..]);
        }

        return values;
    }

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));
}
