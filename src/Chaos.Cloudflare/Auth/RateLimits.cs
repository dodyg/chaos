using Chaos.Cloudflare.Data;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Auth;

/// <summary>
/// Fixed one-hour windows shared by every Worker instance, kept in D1 (<c>RateCounters</c>): sign-in form posts per address
/// (<c>SignInThrottle</c> in Chaos.Server) and invite accepts per address and per account (<c>InviteAcceptanceLimiter</c>).
/// A limit can be changed with a variable (<c>CHAOS_SIGNIN_IP_PER_HOUR</c>, <c>CHAOS_INVITE_IP_PER_HOUR</c>,
/// <c>CHAOS_INVITE_ACCOUNT_PER_HOUR</c>); the conformance suite raises them, as it does for Chaos.Server.
/// </summary>
internal static class RateLimits
{
    public const string SignInIp = "CHAOS_SIGNIN_IP_PER_HOUR";
    public const string InviteIp = "CHAOS_INVITE_IP_PER_HOUR";
    public const string InviteAccount = "CHAOS_INVITE_ACCOUNT_PER_HOUR";
    private const long WindowMilliseconds = 3_600_000;

    /// <summary>The address the request came from, as Cloudflare saw it.</summary>
    public static string Address(CfRequest request) => request.Headers["cf-connecting-ip"] is { Length: > 0 } ip ? ip : "unknown";

    /// <summary>Counts one hit and says whether it is within the limit (default 20 an hour).</summary>
    public static async Task<bool> TryAcquireAsync(CfEnv env, string key, string variable)
    {
        var limit = int.TryParse(env.TryGetVar(variable), out var configured) && configured > 0 ? configured : 20;
        var now = TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds();
        var rows = (await D1Queries.RateHitStatement(env.GetD1("DB"), key, now, WindowMilliseconds).AllAsync()).DeserializeResults(D1JsonContext.Default.ValueRow);
        return rows.Count == 0 || rows[0].Value <= limit;
    }
}
