using System.Net;
using System.Text;
using System.Text.Json;
using Chaos.Cloudflare.Data;
using Chaos.Server.Auth;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Auth;

/// <summary>
/// What an MCP assistant needs to connect (the same as <c>McpOAuth</c> in Chaos.Server): the discovery documents, dynamic client
/// registration for public clients, the consent page where the owner picks the agent the token acts for, and the front door of
/// <c>/mcp</c> (no cross-origin use, a challenge that names the resource metadata).
/// </summary>
internal static class McpAuthEndpoints
{
    public const string Scope = "mcp";
    public const string Path = "/mcp";
    private static readonly HashSet<string> OwnFields = new(StringComparer.Ordinal) { "agent_id", "decision", "consent", Csrf.FieldName };

    public static CfRouter Map(CfRouter router) => router
        .Get("/.well-known/oauth-protected-resource", ctx => Task.FromResult(ProtectedResource(ctx)))
        .Get("/.well-known/oauth-protected-resource" + Path, ctx => Task.FromResult(ProtectedResource(ctx)))
        .Get("/.well-known/oauth-authorization-server", ctx => Task.FromResult(AuthorizationServer(ctx)))
        .Get("/.well-known/openid-configuration", ctx => Task.FromResult(AuthorizationServer(ctx)))
        .Post("/connect/register", Register)
        .Post(Path, Front)
        .Any(Path, ctx => Task.FromResult(ProblemOrBody(ctx.Request.Headers["origin"] is not null ? 403 : 405, ctx.Request.Headers["origin"] is not null ? "cross-origin-refused" : "method-not-allowed")));

    /// <summary>The service's public address: the configured one, else the one this request arrived on.</summary>
    public static string BaseUrl(CfRouteContext ctx)
    {
        if (ctx.Env.TryGetVar("CHAOS_PUBLIC_BASE_URL") is { Length: > 0 } configured)
        {
            return configured.TrimEnd('/');
        }

        var uri = new Uri(ctx.Request.Url);
        return uri.GetLeftPart(UriPartial.Authority);
    }

    private static CfResponse ProblemOrBody(int status, string error) => CfResponse.Json(new CodeErrorWire(error), WorkerJsonContext.Default.CodeErrorWire, status);

    private static CfResponse ProtectedResource(CfRouteContext ctx) =>
        CfResponse.Json(new ProtectedResourceWire(BaseUrl(ctx) + Path, [BaseUrl(ctx)], [Scope], ["header"]), WorkerJsonContext.Default.ProtectedResourceWire);

    private static CfResponse AuthorizationServer(CfRouteContext ctx)
    {
        var b = BaseUrl(ctx);
        return CfResponse.Json(new AuthorizationServerWire(b, b + "/connect/authorize", b + "/connect/token", b + "/connect/revocation", b + "/connect/register",
            ["code"], ["authorization_code", "refresh_token"], ["S256"], ["none"], ["chaos", Scope, "offline_access"]), WorkerJsonContext.Default.AuthorizationServerWire);
    }

    /// <summary>
    /// RFC 7591 for public clients: nothing is stored. The answer is the one shared client, and only when every redirect address is
    /// one the client already accepts (a loopback address on any port, or the hosted assistant's callback).
    /// </summary>
    private static async Task<CfResponse> Register(CfRouteContext ctx)
    {
        var text = await ctx.Request.TextAsync();
        if (text.Length > 16 * 1024)
        {
            return RegistrationError("invalid_client_metadata");
        }

        string[] redirects;
        string? name = null;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("redirect_uris", out var list) || list.ValueKind != JsonValueKind.Array
                || list.GetArrayLength() is 0 or > 10 || list.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            {
                return RegistrationError("invalid_redirect_uri");
            }

            redirects = [.. list.EnumerateArray().Select(item => item.GetString()!)];
            if (root.TryGetProperty("client_name", out var title) && title.ValueKind == JsonValueKind.String)
            {
                name = title.GetString() is { Length: <= 100 } value ? value : null;
            }
        }
        catch (JsonException)
        {
            return RegistrationError("invalid_client_metadata");
        }

        var store = new D1OAuthStore(ctx.Env.GetD1("DB"));
        await store.EnsureDesktopClientAsync(TimeProvider.System, default);
        var client = await store.FindClientAsync(D1OAuthStore.McpClientId, default);
        if (client is null)
        {
            return RegistrationError("server_error", 503);
        }

        if (redirects.Any(redirect => !OAuthService.RedirectAllowed(client, redirect)))
        {
            return RegistrationError("invalid_redirect_uri");
        }

        return CfResponse.Json(new RegistrationWire(D1OAuthStore.McpClientId, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), name, redirects, "none",
            ["authorization_code", "refresh_token"], ["code"], Scope + " offline_access"), WorkerJsonContext.Default.RegistrationWire, 201);
    }

    private static CfResponse RegistrationError(string error, int status = 400) => CfResponse.Json(new CodeErrorWire(error), WorkerJsonContext.Default.CodeErrorWire, status);

    /// <summary>
    /// Before authentication on <c>/mcp</c>: no cross-origin use (an assistant is not a web page; any <c>Origin</c> header is refused),
    /// then a challenge that tells the assistant where to sign in. The tools come later.
    /// </summary>
    private static async Task<CfResponse> Front(CfRouteContext ctx)
    {
        if (ctx.Request.Headers["origin"] is not null)
        {
            return ProblemOrBody(403, "cross-origin-refused");
        }

        var (principal, _) = await Bearer.RequireAsync(ctx);
        if (principal?.AgentId is null)
        {
            return CfResponse.Text("", 401).WithHeader("www-authenticate", $"Bearer resource_metadata=\"{BaseUrl(ctx)}/.well-known/oauth-protected-resource{Path}\"");
        }

        // The tool endpoint is not built yet.
        return CfResponse.Text("", 404);
    }

    // ---- The authorize step: pick the agent ---------------------------------------------------------

    /// <summary>
    /// The authorize request of an assistant, after sign-in: a page where the account's owner picks which of their agents the
    /// token acts for, then the authorization code for it. Only an agent the signed-in account owns, and has not removed, can be picked.
    /// </summary>
    public static async Task<CfResponse> AuthorizeAsync(CfRouteContext ctx, CfD1Database db, OAuthService service, OAuthClient client, Guid accountId,
        Dictionary<string, string> parameters, Func<string, string?, string, string, CfResponse> error, Func<string, string?, CfResponse> grant)
    {
        var redirectUri = parameters["redirect_uri"];
        var state = parameters.GetValueOrDefault("state");
        if (await new D1AccountStore(db).FindLiveAsync(accountId, default) is null)
        {
            return error(redirectUri, state, "access_denied", "The account is no longer available.");
        }

        var agents = (await D1Queries.LiveAgentsOfOwnerStatement(db, accountId).AllAsync()).DeserializeResults(D1JsonContext.Default.AgentRowD1);
        var key = ctx.Env.GetSecret("CHAOS_COOKIE_KEY");
        var cookieToken = Cookies.Parse(ctx.Request.Headers["cookie"]).GetValueOrDefault(Csrf.CookieName);
        var fresh = string.IsNullOrEmpty(cookieToken);
        var token = fresh ? Csrf.NewToken() : cookieToken!;
        var setCookie = fresh ? Cookies.Write(Csrf.CookieName, token, ctx.Request.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase)) : null;
        CfResponse Page(string? message, int status)
        {
            var response = ConsentPage(new CsrfField(Csrf.FieldName, Csrf.FieldFor(token, key)), parameters, agents, message, status);
            return setCookie is null ? response : response.WithHeader("set-cookie", setCookie);
        }

        if (ctx.Request.Method != "POST" || !parameters.ContainsKey("consent"))
        {
            return Page(null, 200);
        }

        if (!Csrf.Valid(cookieToken, parameters.GetValueOrDefault(Csrf.FieldName), key))
        {
            return Page("That page expired. Choose again.", 400);
        }

        if (parameters.GetValueOrDefault("decision") == "deny")
        {
            return error(redirectUri, state, "access_denied", "The owner declined.");
        }

        if (!Guid.TryParse(parameters.GetValueOrDefault("agent_id"), out var agentId) || agents.FirstOrDefault(a => Guid.Parse(a.Id) == agentId) is null)
        {
            return Page("Choose one of your agents.", 400);
        }

        var scope = string.Join(' ', (parameters.GetValueOrDefault("scope") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(s => s is Scope or "offline_access"));
        var code = await service.IssueCodeAsync(client, accountId, null, agentId, scope, redirectUri, parameters["code_challenge"], default);
        return grant(code, state);
    }

    private static CfResponse ConsentPage(CsrfField csrf, Dictionary<string, string> parameters, IReadOnlyList<AgentRowD1> agents, string? error, int status)
    {
        var body = new StringBuilder();
        body.Append("<h1>Connect an AI assistant</h1>");
        body.Append("<p>An assistant is asking to work in your shared spaces. Choose the agent it acts as. It can then do only what that agent is allowed to do: "
            + "the spaces and lists the agent was added to, and no more.</p>");
        if (error is not null)
        {
            body.Append($"<p class=\"alert\" role=\"alert\">{Encode(error)}</p>");
        }

        if (agents.Count == 0)
        {
            body.Append("<p>You have no agents yet. Add one in Chaos under Settings → Agents, add it to a shared space, then connect the assistant again.</p>");
            return SignInPages.MessageBody("Connect an assistant", body.ToString(), status);
        }

        body.Append("<form method=\"post\" action=\"/connect/authorize\">");
        body.Append($"<input type=\"hidden\" name=\"{Encode(csrf.Name)}\" value=\"{Encode(csrf.Value)}\">");
        body.Append("<input type=\"hidden\" name=\"consent\" value=\"1\">");
        foreach (var (name, value) in parameters.Where(pair => !OwnFields.Contains(pair.Key)))
        {
            body.Append($"<input type=\"hidden\" name=\"{Encode(name)}\" value=\"{Encode(value)}\">");
        }

        body.Append("<fieldset><legend>Agent</legend>");
        for (var index = 0; index < agents.Count; index++)
        {
            body.Append($"<label class=\"choice\"><input type=\"radio\" name=\"agent_id\" value=\"{Encode(agents[index].Id)}\" {(index == 0 ? "checked" : string.Empty)}> {Encode(agents[index].Name)}"
                + (agents[index].PausedAt is null ? string.Empty : " (paused)") + "</label>");
        }

        body.Append("</fieldset><button class=\"primary\" type=\"submit\" name=\"decision\" value=\"allow\">Allow</button>");
        body.Append("<button type=\"submit\" name=\"decision\" value=\"deny\" formnovalidate>Cancel</button></form>");
        return SignInPages.MessageBody("Connect an assistant", body.ToString(), status);
    }

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
