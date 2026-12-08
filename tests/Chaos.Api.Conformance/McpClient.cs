using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>What an assistant does: the OAuth code flow as <c>chaos-mcp</c> (the owner picks an agent on the consent page), then stateless Streamable HTTP calls to <c>/mcp</c>.</summary>
internal sealed class McpClient : IDisposable
{
    public const string Redirect = "http://127.0.0.1:43111/callback";

    private readonly HttpClient _http = Pages.NewBrowser();
    private int _id;

    public required string AccessToken { get; init; }
    public required string RefreshToken { get; init; }

    public static async Task<McpClient> ConnectAsync(SeededAccount owner, Guid agentId)
    {
        using var browser = Pages.NewBrowser();
        var verifier = Pages.Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Pages.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Pages.Base64Url(RandomNumberGenerator.GetBytes(12));
        var authorize = "/connect/authorize?client_id=chaos-mcp&response_type=code&scope=offline_access%20mcp"
            + $"&redirect_uri={Uri.EscapeDataString(Redirect)}&state={state}&code_challenge={challenge}&code_challenge_method=S256";

        using var first = await browser.GetAsync(authorize);
        using var verified = await Pages.SignInWithEmailAsync(browser, first.Headers.Location!.OriginalString, owner.Email);
        using var consent = await browser.GetAsync(verified.Headers.Location!.OriginalString);
        var page = await consent.Content.ReadAsStringAsync();
        if (consent.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"The consent page answered {(int)consent.StatusCode}: {page}");
        }

        using var allowed = await browser.PostAsync("/connect/authorize",
            Pages.Form(page, ("agent_id", agentId.ToString("D")), ("consent", "1"), ("decision", "allow")));
        var location = allowed.Headers.Location?.OriginalString ?? throw new InvalidOperationException($"No redirect after consent: {(int)allowed.StatusCode}");
        var query = Pages.Query(location);
        if (!query.TryGetValue("code", out var code))
        {
            throw new InvalidOperationException("The redirect had no code: " + location);
        }

        using var token = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = "chaos-mcp", ["code"] = code,
            ["redirect_uri"] = Redirect, ["code_verifier"] = verifier,
        }));
        var tokens = DesktopClient.Parse(await token.Content.ReadAsStringAsync());
        return new McpClient { AccessToken = tokens.AccessToken, RefreshToken = tokens.RefreshToken };
    }

    /// <summary>One JSON-RPC request. The reply may be plain JSON or one server-sent event; both are read.</summary>
    public async Task<(HttpStatusCode Status, JsonElement Reply)> RpcAsync(string method, object? parameters = null, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++_id, method, @params = parameters ?? new { } }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? AccessToken);
        using var response = await _http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var json = text.TrimStart().StartsWith('{')
            ? text
            : text.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l["data:".Length..].Trim()).LastOrDefault() ?? "{}";
        return (response.StatusCode, JsonDocument.Parse(json).RootElement.Clone());
    }

    /// <summary>Calls a tool and returns its structured or text result as JSON.</summary>
    public async Task<(bool IsError, JsonElement Result)> CallToolAsync(string name, object arguments)
    {
        var (status, reply) = await RpcAsync("tools/call", new { name, arguments });
        if (status != HttpStatusCode.OK || !reply.TryGetProperty("result", out var result))
        {
            throw new InvalidOperationException($"tools/call {name} answered {(int)status}: {reply}");
        }

        var isError = result.TryGetProperty("isError", out var flag) && flag.GetBoolean();
        if (result.TryGetProperty("structuredContent", out var structured))
        {
            return (isError, structured.Clone());
        }

        var text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? "";
        try { return (isError, JsonDocument.Parse(text).RootElement.Clone()); }
        catch (JsonException) { return (isError, JsonDocument.Parse(JsonSerializer.Serialize(new { text })).RootElement.Clone()); }
    }

    public void Dispose() => _http.Dispose();
}
