using Chaos.Cloudflare.Data;
using Chaos.Server.Auth;
using SharpFlare.Bindings;
using SharpFlare;

namespace Chaos.Cloudflare.Auth;

/// <summary>
/// Bearer authentication for the <c>/v1</c>, <c>/v2</c> and <c>/mcp</c> routes (CLOUDFLARE.md CF5 step 3, CF6 step 4):
/// a handler calls <see cref="RequireAsync"/> first and returns the response when there is no valid token.
/// </summary>
internal static class Bearer
{
    public static Task<(OAuthPrincipal? Principal, CfResponse? Refusal)> RequireAsync(CfRouteContext ctx) => RequireAsync(ctx.Request, ctx.Env);

    public static async Task<(OAuthPrincipal? Principal, CfResponse? Refusal)> RequireAsync(CfRequest request, CfEnv env)
    {
        var header = request.Headers["authorization"];
        var token = header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
        var principal = await new OAuthService(new D1OAuthStore(env.GetD1("DB")), TimeProvider.System).AuthenticateAsync(token, default);
        if (principal is not null)
        {
            return (principal, null);
        }

        // A token of an account that was deleted: say so, as the .NET server does (its tokens outlive the account), so the device drops its data.
        if (token is not null && (await D1Queries.DeletionTokenRememberedStatement(env.GetD1("DB"), OAuthService.Hash(token), TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds()).AllAsync())
            .DeserializeResults(D1JsonContext.Default.ValueRow) is { Count: > 0 } known && known[0].Value != 0)
        {
            return (null, ProblemResults.Problem(401, "This account was deleted.", ConnectEndpoints.AccountDeletedCode).WithHeader("www-authenticate", "Bearer"));
        }

        return (null, CfResponse.Text("", 401).WithHeader("www-authenticate", "Bearer"));
    }
}
