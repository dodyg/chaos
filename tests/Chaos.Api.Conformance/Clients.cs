using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chaos.Api.Conformance;

internal sealed record Tokens(string AccessToken, string RefreshToken, int ExpiresIn);

internal sealed record WebSessionInfo(Guid DeviceId, string AntiforgeryHeader, string AntiforgeryToken);

/// <summary>Helpers shared by the flows: the sign-in pages are server-rendered forms, driven the way a browser drives them.</summary>
internal static partial class Pages
{
    public static string Unique(string prefix = "conf") => $"{prefix}-{Guid.NewGuid():N}@example.com";

    /// <summary>A client that keeps cookies and never follows a redirect, so a test sees every hop.</summary>
    public static HttpClient NewBrowser()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true, CookieContainer = new CookieContainer() };
        return new HttpClient(handler) { BaseAddress = Target.Uri("/") };
    }

    public static FormUrlEncodedContent Form(string page, params (string Key, string Value)[] fields)
    {
        var values = fields.ToDictionary(f => f.Key, f => f.Value);
        foreach (Match match in HiddenInput().Matches(page))
        {
            var name = match.Groups[1].Value;
            if (name is not ("returnUrl" or "email"))
            {
                values[name] = WebUtility.HtmlDecode(match.Groups[2].Value);
            }
        }

        return new FormUrlEncodedContent(values);
    }

    public static string? Hidden(string page, string name)
    {
        var match = Regex.Match(page, $"<input type=\"hidden\" name=\"{name}\" value=\"([^\"]*)\">");
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value) : null;
    }

    public static Dictionary<string, string> Query(string url)
    {
        var at = url.IndexOf('?', StringComparison.Ordinal);
        var result = new Dictionary<string, string>();
        foreach (var pair in (at < 0 ? string.Empty : url[(at + 1)..]).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            result[Uri.UnescapeDataString(parts[0])] = Uri.UnescapeDataString(parts.ElementAtOrDefault(1) ?? string.Empty);
        }

        return result;
    }

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Email sign-in on the pages: form, email, code from the mailbox, verify. Returns the verify response (a redirect on success).</summary>
    public static async Task<HttpResponseMessage> SignInWithEmailAsync(HttpClient browser, string signInUrl, string email)
    {
        var page = await browser.GetStringAsync(signInUrl);
        var returnUrl = Hidden(page, "returnUrl") ?? throw new InvalidOperationException("The sign-in page has no returnUrl field.");
        using var codePage = await browser.PostAsync("/signin/email", Form(page, ("email", email), ("returnUrl", returnUrl)));
        var codeHtml = await codePage.Content.ReadAsStringAsync();
        var mail = await Target.Mailbox.WaitForAsync(email);
        return await browser.PostAsync("/signin/verify", Form(codeHtml, ("email", email), ("code", mail.Code), ("returnUrl", returnUrl)));
    }

    [GeneratedRegex("<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]*)\">")]
    private static partial Regex HiddenInput();
}

/// <summary>What the PWA does: cookie session on the sign-in pages, then <c>/v1/web</c> with the antiforgery token for writes.</summary>
internal sealed class WebClient : IDisposable
{
    public required HttpClient Browser { get; init; }
    public required string Email { get; init; }
    public required WebSessionInfo Session { get; init; }

    public static async Task<WebClient> SignInAsync(string? email = null)
    {
        email ??= Pages.Unique("web");
        var browser = Pages.NewBrowser();
        using var verified = await Pages.SignInWithEmailAsync(browser, "/signin?ReturnUrl=%2Fapp", email);
        if (verified.StatusCode != HttpStatusCode.Redirect)
        {
            throw new InvalidOperationException($"Web sign-in did not redirect: {(int)verified.StatusCode}");
        }

        var session = await browser.GetFromJsonAsync<WebSessionInfo>("/v1/web/session", Json) ?? throw new InvalidOperationException("No web session.");
        return new WebClient { Browser = browser, Email = email, Session = session };
    }

    /// <summary>A web session on an account whose desktop already registered, bound and synced its Inbox.</summary>
    public static async Task<WebClient> SeededAsync()
    {
        var account = await SeededAccount.CreateAsync();
        return await SignInAsync(account.Email);
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<HttpResponseMessage> GetAsync(string path) => Browser.GetAsync("/v1/web" + path);

    public async Task<JsonElement> GetJsonAsync(string path) => await Browser.GetFromJsonAsync<JsonElement>("/v1/web" + path, Json);

    public async Task<HttpResponseMessage> PostAsync(string path, object? body = null, bool antiforgery = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/web" + path);
        request.Headers.Add("Chaos-Web-Device", Session.DeviceId.ToString("D"));
        if (antiforgery)
        {
            request.Headers.Add(Session.AntiforgeryHeader, Session.AntiforgeryToken);
        }

        request.Content = body switch { null => null, HttpContent raw => raw, _ => JsonContent.Create(body, options: Json) };
        return await Browser.SendAsync(request);
    }

    public void Dispose() => Browser.Dispose();
}

/// <summary>What the desktop does: PKCE authorization code through the loopback redirect, then bearer calls.</summary>
internal sealed class DesktopClient
{
    public const string Redirect = "http://127.0.0.1:53211/callback";

    public Guid DeviceId { get; } = Guid.NewGuid();
    public string Verifier { get; } = Pages.Base64Url(RandomNumberGenerator.GetBytes(32));
    public string State { get; } = Pages.Base64Url(RandomNumberGenerator.GetBytes(12));
    public string Challenge => Pages.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    public string AuthorizeUrl(bool pkce = true) =>
        "/connect/authorize?client_id=chaos-desktop&response_type=code&scope=offline_access%20chaos"
        + $"&redirect_uri={Uri.EscapeDataString(Redirect)}&state={State}&device_id={DeviceId}"
        + (pkce ? $"&code_challenge={Challenge}&code_challenge_method=S256" : string.Empty);

    /// <summary>Signs in with an email code and returns the authorization code the loopback would receive.</summary>
    public async Task<string> SignInForCodeAsync(HttpClient browser, string email)
    {
        using var authorize = await browser.GetAsync(AuthorizeUrl());
        var signIn = authorize.Headers.Location!.OriginalString;
        using var verified = await Pages.SignInWithEmailAsync(browser, signIn, email);
        if (verified.StatusCode != HttpStatusCode.Redirect)
        {
            throw new InvalidOperationException($"Sign-in did not redirect: {(int)verified.StatusCode}");
        }

        using var back = await browser.GetAsync(verified.Headers.Location!.OriginalString);
        var query = Pages.Query(back.Headers.Location!.OriginalString);
        if (query.GetValueOrDefault("state") != State || !query.TryGetValue("code", out var code))
        {
            throw new InvalidOperationException("The redirect had no code: " + back.Headers.Location!.OriginalString);
        }

        return code;
    }

    public async Task<Tokens> SignInAsync(string? email = null)
    {
        using var browser = Pages.NewBrowser();
        var code = await SignInForCodeAsync(browser, email ?? Pages.Unique("desktop"));
        using var response = await ExchangeCodeAsync(browser, code);
        return Parse(await response.Content.ReadAsStringAsync());
    }

    public Task<HttpResponseMessage> ExchangeCodeAsync(HttpClient http, string code, string? verifier = null) =>
        http.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "chaos-desktop", ["code"] = code,
            ["redirect_uri"] = Redirect, ["code_verifier"] = verifier ?? Verifier,
        }));

    public static Task<HttpResponseMessage> RefreshAsync(HttpClient http, string refreshToken) =>
        http.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = "chaos-desktop", ["refresh_token"] = refreshToken,
        }));

    public static Tokens Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new Tokens(root.GetProperty("access_token").GetString()!, root.GetProperty("refresh_token").GetString()!,
            root.TryGetProperty("expires_in", out var expires) ? expires.GetInt32() : 0);
    }

    public HttpRequestMessage Api(HttpMethod method, string path, string accessToken, object? body = null, bool protocol = false)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (protocol)
        {
            request.Headers.TryAddWithoutValidation("Chaos-Protocol", path.StartsWith("/v2/", StringComparison.Ordinal) ? "2" : "1");
            request.Headers.TryAddWithoutValidation("Chaos-Device", DeviceId.ToString("D"));
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: WebClient.Json);
        }

        return request;
    }
}
