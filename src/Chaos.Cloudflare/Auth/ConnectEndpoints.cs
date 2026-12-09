using Chaos.Server.Auth;
using SharpFlare;

namespace Chaos.Cloudflare.Auth;

/// <summary><c>/connect/token</c> and <c>/connect/revocation</c> over <see cref="OAuthService"/>. (Authorize needs the sign-in pages.)</summary>
internal static class ConnectEndpoints
{
    public static CfRouter Map(CfRouter router) => router
        .Post("/connect/token", Token)
        .Post("/connect/revocation", Revoke);

    private static async Task<(OAuthService Service, Dictionary<string, string> Form)> OpenAsync(CfRouteContext ctx)
    {
        var store = new D1OAuthStore(ctx.Env.GetD1("DB"));
        await store.EnsureDesktopClientAsync(TimeProvider.System, default);
        return (new OAuthService(store, TimeProvider.System), Form.Parse(await ctx.Request.TextAsync()));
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
