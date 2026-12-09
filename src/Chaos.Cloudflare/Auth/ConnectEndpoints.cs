using Chaos.Cloudflare.Data;
using Chaos.Server.Auth;
using SharpFlare;

namespace Chaos.Cloudflare.Auth;

/// <summary><c>/connect/token</c> and <c>/connect/revocation</c> over <see cref="OAuthService"/>. (Authorize needs the sign-in pages.)</summary>
internal static class ConnectEndpoints
{
    /// <summary>The words in a refused token or request that tell the desktop why, so it can go offline-only (the same as <c>DesktopClient</c> in Chaos.Server).</summary>
    public const string DeviceRevokedCode = "device-revoked";
    public const string AccountDeletedCode = "account-deleted";

    public static CfRouter Map(CfRouter router) => router
        .Get("/connect/authorize", Authorize)
        .Post("/connect/authorize", Authorize)
        .Post("/connect/token", Token)
        .Post("/connect/revocation", Revoke);

    private static async Task<(OAuthService Service, Dictionary<string, string> Form)> OpenAsync(CfRouteContext ctx)
    {
        var store = new D1OAuthStore(ctx.Env.GetD1("DB"));
        await store.EnsureDesktopClientAsync(TimeProvider.System, default);
        return (new OAuthService(store, TimeProvider.System), Form.Parse(await ctx.Request.TextAsync()));
    }

    private static CfResponse Redirect(string location) => NoStore(CfResponse.Text("", 302).WithHeader("location", location));

    /// <summary>Sends an error back to the client's redirect address (RFC 6749 4.1.2.1).</summary>
    private static CfResponse RedirectError(string redirectUri, string? state, string error, string description) =>
        Redirect(redirectUri + (redirectUri.Contains('?') ? "&" : "?") + "error=" + error + "&error_description=" + Uri.EscapeDataString(description)
            + (state is null ? "" : "&state=" + Uri.EscapeDataString(state)));

    private static async Task<CfResponse> Authorize(CfRouteContext ctx)
    {
        var parameters = ctx.Request.Method == "POST" ? Form.Parse(await ctx.Request.TextAsync()) : new Dictionary<string, string>(ctx.Request.Query);
        string? P(string name) => parameters.GetValueOrDefault(name);
        var db = ctx.Env.GetD1("DB");
        var store = new D1OAuthStore(db);
        await store.EnsureDesktopClientAsync(TimeProvider.System, default);
        var service = new OAuthService(store, TimeProvider.System);

        var (client, error) = await service.ValidateAuthorizeAsync(P("client_id"), P("redirect_uri"), P("code_challenge"), P("code_challenge_method"), P("scope"), default);
        if (client is null)
        {
            return NoStore(CfResponse.Text("invalid_request: The client or the redirect address is not known.", 400));
        }

        var redirectUri = P("redirect_uri")!;
        var state = P("state");
        if (error is not null)
        {
            return RedirectError(redirectUri, state, error.Error, error.Description);
        }

        if (P("response_type") != "code")
        {
            return RedirectError(redirectUri, state, "unsupported_response_type", "The specified 'response_type' is not supported.");
        }

        // No sign-in yet (or a new proof of identity was asked for): sign in, then come back here without the prompt.
        var key = ctx.Env.GetSecret("CHAOS_COOKIE_KEY");
        var signedIn = SignedCookie.Verify(Cookies.Parse(ctx.Request.Headers["cookie"]).GetValueOrDefault(SignInEndpoints.SignInCookie), key)?.Split('|')[0];
        var forceLogin = (P("prompt") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("login");
        if (forceLogin || !Guid.TryParse(signedIn, out var accountId))
        {
            var remaining = string.Join(' ', (P("prompt") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(v => v != "login"));
            var pairs = parameters.Where(p => p.Key != "prompt").Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)).ToList();
            if (remaining.Length > 0)
            {
                pairs.Add("prompt=" + Uri.EscapeDataString(remaining));
            }

            return Redirect("/signin?ReturnUrl=" + Uri.EscapeDataString("/connect/authorize?" + string.Join('&', pairs)));
        }

        if (client.ClientId == D1OAuthStore.McpClientId)
        {
            // An AI assistant: no device; the account's owner picks the agent it acts as.
            return await McpAuthEndpoints.AuthorizeAsync(ctx, db, service, client, accountId, parameters,
                (uri, st, err, description) => RedirectError(uri, st, err, description), (code, st) => GrantRedirect(redirectUri, code, st));
        }

        if (!Guid.TryParse(P("device_id"), out var deviceId))
        {
            return RedirectError(redirectUri, state, "invalid_request", "The device_id parameter is required.");
        }

        if (await new D1AccountStore(db).FindLiveAsync(accountId, default) is null)
        {
            return RedirectError(redirectUri, state, "access_denied", "The account is no longer available.");
        }

        if (await DeviceRefusedAsync(db, accountId, deviceId))
        {
            return RedirectError(redirectUri, state, "access_denied", "This device was removed from the account.");
        }

        var code = await service.IssueCodeAsync(client, accountId, deviceId, null, P("scope") ?? "", redirectUri, P("code_challenge")!, default);
        return GrantRedirect(redirectUri, code, state);
    }

    private static CfResponse GrantRedirect(string redirectUri, string code, string? state) =>
        Redirect(redirectUri + (redirectUri.Contains('?') ? "&" : "?") + "code=" + code + (state is null ? "" : "&state=" + Uri.EscapeDataString(state)));

    /// <summary>True when the device was revoked, or belongs to another account. A device not registered yet is fine.</summary>
    internal static async Task<bool> DeviceRefusedAsync(SharpFlare.Bindings.CfD1Database db, Guid accountId, Guid deviceId)
    {
        var rows = (await D1Queries.FindDeviceStatement(db, deviceId).AllAsync()).DeserializeResults(D1JsonContext.Default.DeviceD1);
        return rows.Count > 0 && (Guid.Parse(rows[0].AccountId) != accountId || rows[0].RevokedAt is not null);
    }

    private static async Task<CfResponse> Token(CfRouteContext ctx)
    {
        var (service, form) = await OpenAsync(ctx);
        var (tokens, error) = form.GetValueOrDefault("grant_type") switch
        {
            "authorization_code" => await service.ExchangeCodeAsync(form.GetValueOrDefault("client_id"), form.GetValueOrDefault("code"), form.GetValueOrDefault("code_verifier"), form.GetValueOrDefault("redirect_uri"), default),
            "refresh_token" => await service.RefreshAsync(form.GetValueOrDefault("client_id"), form.GetValueOrDefault("refresh_token"), default),
            _ => (null, new OAuthError("unsupported_grant_type", "The specified 'grant_type' is not supported.")),
        };

        if (tokens is not null && form.GetValueOrDefault("grant_type") == "refresh_token")
        {
            // A deleted account or a revoked device stops at the next refresh (access tokens last 15 minutes at most).
            var db = ctx.Env.GetD1("DB");
            var who = await service.AuthenticateAsync(tokens.AccessToken, default);
            if (who?.AgentId is { } agent)
            {
                // An assistant's refresh: the account must be live and the agent still its own and not removed (a paused agent keeps its token).
                var owned = (await D1Queries.LiveAgentsOfOwnerStatement(db, who.AccountId).AllAsync()).DeserializeResults(D1JsonContext.Default.AgentRowD1).Any(a => Guid.Parse(a.Id) == agent);
                if (!owned || await new D1AccountStore(db).FindLiveAsync(who.AccountId, default) is null)
                {
                    await service.RevokeAsync(who.ClientId, tokens.AccessToken, default);
                    (tokens, error) = (null, new OAuthError("invalid_grant", "The token is no longer valid."));
                }
            }
            else if (who is not null)
            {
                var refusal = await new D1AccountStore(db).FindLiveAsync(who.AccountId, default) is null ? AccountDeletedCode
                    : who.DeviceId is { } device && await DeviceRefusedAsync(db, who.AccountId, device) ? DeviceRevokedCode
                    : null;
                if (refusal is not null)
                {
                    await service.RevokeAsync(who.ClientId, tokens.AccessToken, default);
                    (tokens, error) = (null, new OAuthError("invalid_grant", $"The token is no longer valid ({refusal})."));
                }
            }
        }

        if (tokens is null)
        {
            return NoStore(CfResponse.Json(new ErrorWire(error!.Error, error.Description), WorkerJsonContext.Default.ErrorWire, 400));
        }

        return NoStore(CfResponse.Json(new TokenWire(tokens.AccessToken, "Bearer", tokens.ExpiresIn, tokens.Scope, tokens.RefreshToken), WorkerJsonContext.Default.TokenWire));
    }

    private static async Task<CfResponse> Revoke(CfRouteContext ctx)
    {
        var (service, form) = await OpenAsync(ctx);
        await service.RevokeAsync(form.GetValueOrDefault("client_id"), form.GetValueOrDefault("token"), default);
        return NoStore(CfResponse.Text("", 200));
    }

    private static CfResponse NoStore(CfResponse response) => response.WithHeader("cache-control", "no-store").WithHeader("pragma", "no-cache");
}
