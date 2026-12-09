using Chaos.Server.Auth;
using SharpFlare;

namespace Chaos.Cloudflare.Auth;

/// <summary>
/// Bearer authentication for the <c>/v1</c>, <c>/v2</c> and <c>/mcp</c> routes (CLOUDFLARE.md CF5 step 3, CF6 step 4):
/// a handler calls <see cref="RequireAsync"/> first and returns the response when there is no valid token.
/// </summary>
internal static class Bearer
{
    public static async Task<(OAuthPrincipal? Principal, CfResponse? Refusal)> RequireAsync(CfRouteContext ctx)
    {
        var header = ctx.Request.Headers["authorization"];
        var token = header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
        var principal = await new OAuthService(new D1OAuthStore(ctx.Env.GetD1("DB")), TimeProvider.System).AuthenticateAsync(token, default);
        if (principal is not null)
        {
            return (principal, null);
        }

        return (null, CfResponse.Text("", 401).WithHeader("www-authenticate", "Bearer"));
    }
}
