using System.Security.Cryptography;
using System.Text;
using Chaos.Cloudflare.Data;
using Chaos.Server;
using Chaos.Server.Auth;
using Chaos.Server.Data;
using Chaos.Server.Web;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Auth;

/// <summary>The signed-in PWA browser a request came from.</summary>
internal sealed record WebCaller(Guid AccountId, Guid DeviceId, string CookieToken, DateTimeOffset ExpiresAt, string? RefreshedCookie);

/// <summary>
/// The PWA cookie session (CLOUDFLARE.md 3.6): cookie <c>chaos.web</c> (Path /v1/web, HttpOnly, Lax, Secure, 30 days sliding) holding a
/// random token whose SHA-256 is the <c>WebSessions</c> row's key. The antiforgery token is the HMAC of the cookie token under the
/// cookie key, sent back in the <c>RequestVerificationToken</c> header on every write; the row keeps its SHA-256.
/// </summary>
internal static class WebSessions
{
    public const string CookieName = "chaos.web";
    public const string ApiPath = "/v1/web";
    public const string DeviceHeader = "Chaos-Web-Device";
    public const string AntiforgeryHeader = "RequestVerificationToken";
    public const string OfflineMarker = "chaos.web-offline";
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    private static string Antiforgery(string cookieToken, string key) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes("web-antiforgery:" + cookieToken)));

    /// <summary>Registers a "Mobile web" device and a session for it; returns the <c>Set-Cookie</c> values to send.</summary>
    public static async Task<string[]> SignInAsync(CfD1Database db, Guid accountId, string key, bool secure, TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        var deviceId = Guid.NewGuid();
        var token = OAuthService.NewSecret();
        await db.BatchAsync(
        [
            D1Queries.InsertDeviceStatement(db, new Device
            {
                Id = deviceId, AccountId = accountId, Name = "Mobile web", Platform = WebClient.Platform, ClientVersion = "1",
                ClientSchema = WebClient.ClientSchema, CreatedAt = now, LastSeenAt = now,
            }),
            D1Queries.InsertAuditEventStatement(db, new AuditEvent { AccountId = accountId, DeviceId = deviceId, Kind = AuditKinds.DeviceAdded, At = now }),
            D1Queries.InsertWebSessionRowStatement(db, new WebSessionRow
            {
                TokenHash = OAuthService.Hash(token), AccountId = accountId, DeviceId = deviceId,
                AntiforgeryHash = OAuthService.Hash(Antiforgery(token, key)), CreatedAt = now, LastSeenAt = now, ExpiresAt = now + Lifetime,
            }),
        ]);
        return Cookies(token, deviceId, secure);
    }

    private static string[] Cookies(string token, Guid deviceId, bool secure) =>
    [
        Auth.Cookies.Write(CookieName, token, secure, Lifetime, ApiPath),
        // A device ID, never a credential: the shell uses it to hide a previous account's cached views.
        Auth.Cookies.Write(OfflineMarker, deviceId.ToString("D"), secure, Lifetime, "/app", httpOnly: false),
    ];

    public static Task<WebCaller?> AuthenticateAsync(CfRouteContext ctx, TimeProvider clock) => AuthenticateAsync(ctx.Request, ctx.Env, clock);

    public static Task<(WebCaller? Caller, CfResponse? Refusal)> RequireAsync(CfRouteContext ctx, TimeProvider clock, bool write) => RequireAsync(ctx.Request, ctx.Env, clock, write);

    /// <summary>The caller, or null when there is no session, it expired, its device was revoked or its account deleted.</summary>
    public static async Task<WebCaller?> AuthenticateAsync(CfRequest request, CfEnv env, TimeProvider clock)
    {
        var token = Auth.Cookies.Parse(request.Headers["cookie"]).GetValueOrDefault(CookieName);
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        var db = env.GetD1("DB");
        var hash = OAuthService.Hash(token);
        var rows = (await D1Queries.FindWebSessionStatement(db, hash).AllAsync()).DeserializeResults(D1JsonContext.Default.WebSessionRowD1);
        var now = clock.GetUtcNow();
        if (rows.Count == 0 || D1Convert.At(rows[0].ExpiresAt) <= now)
        {
            return null;
        }

        var accountId = Guid.Parse(rows[0].AccountId);
        var deviceId = Guid.Parse(rows[0].DeviceId);
        var device = (await D1Queries.FindDeviceStatement(db, deviceId).AllAsync()).DeserializeResults(D1JsonContext.Default.DeviceD1);
        if (device.Count == 0 || Guid.Parse(device[0].AccountId) != accountId || device[0].Platform != WebClient.Platform || device[0].RevokedAt is not null
            || await new D1AccountStore(db).FindLiveAsync(accountId, default) is null)
        {
            await D1Queries.DeleteWebSessionByHashStatement(db, hash).RunAsync();
            return null;
        }

        var expires = D1Convert.At(rows[0].ExpiresAt);
        string? refreshed = null;
        if (D1Convert.At(rows[0].LastSeenAt) < now.AddMinutes(-5))
        {
            // Sliding expiry: another 30 days from now, and the browser gets the cookie again with the new life.
            expires = now + Lifetime;
            await db.BatchAsync(
            [
                D1Queries.SlideWebSessionStatement(db, D1Convert.Ms(now), D1Convert.Ms(expires), hash),
                D1Queries.TouchDeviceStatement(db, D1Convert.Ms(now), deviceId, D1Convert.Ms(now.AddMinutes(-5))),
            ]);
            refreshed = Auth.Cookies.Write(CookieName, token, request.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase), Lifetime, ApiPath);
        }

        return new WebCaller(accountId, deviceId, token, expires, refreshed);
    }

    /// <summary>The checks every <c>/v1/web</c> request passes: a session (401), the expected device when the browser names one (409), and the antiforgery header on writes (400).</summary>
    public static async Task<(WebCaller? Caller, CfResponse? Refusal)> RequireAsync(CfRequest request, CfEnv env, TimeProvider clock, bool write)
    {
        if (await AuthenticateAsync(request, env, clock) is not { } caller)
        {
            return (null, CfResponse.Text("", 401));
        }

        var expected = request.Headers[DeviceHeader];
        if (expected is not null && (!Guid.TryParse(expected, out var id) || id != caller.DeviceId))
        {
            return (null, ProblemResults.Problem(409, "Your web session changed. Refresh and try again."));
        }

        if (write)
        {
            var sent = request.Headers[AntiforgeryHeader];
            var expectedToken = Antiforgery(caller.CookieToken, env.GetSecret("CHAOS_COOKIE_KEY"));
            if (string.IsNullOrEmpty(sent) || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(sent), Encoding.ASCII.GetBytes(expectedToken)))
            {
                return (null, ProblemResults.Problem(400, "Refresh the app and try again."));
            }
        }

        return (caller, null);
    }

    public static CfResponse Session(CfRouteContext ctx, WebCaller caller)
    {
        var token = Antiforgery(caller.CookieToken, ctx.Env.GetSecret("CHAOS_COOKIE_KEY"));
        return Finish(CfResponse.Json(new SessionInfoResponse(caller.DeviceId, caller.ExpiresAt, token, AntiforgeryHeader), ServerJsonContext.Default.SessionInfoResponse), caller);
    }

    public static async Task<CfResponse> SignOutAsync(CfRouteContext ctx, WebCaller caller, TimeProvider clock)
    {
        var db = ctx.Env.GetD1("DB");
        var now = clock.GetUtcNow();
        var removed = (await D1Queries.RevokeDeviceStatement(db, D1Convert.Ms(now), caller.DeviceId, caller.AccountId).RunAsync()).Meta.Changes;
        if (removed > 0)
        {
            await D1Queries.InsertAuditEventStatement(db, new AuditEvent { AccountId = caller.AccountId, DeviceId = caller.DeviceId, Kind = AuditKinds.DeviceRevoked, At = now }).RunAsync();
        }

        await D1Queries.DeleteWebSessionByHashStatement(db, OAuthService.Hash(caller.CookieToken)).RunAsync();
        var secure = ctx.Request.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase);
        var response = CfResponse.Text("", 204);
        response.Headers.Append("set-cookie", Auth.Cookies.Write(CookieName, "", secure, TimeSpan.Zero, ApiPath));
        response.Headers.Append("set-cookie", Auth.Cookies.Write(OfflineMarker, "", secure, TimeSpan.Zero, "/app", httpOnly: false));
        return response;
    }

    /// <summary>Adds the renewed cookies (sliding expiry) and the offline marker to a response.</summary>
    public static CfResponse Finish(CfResponse response, WebCaller caller)
    {
        if (caller.RefreshedCookie is { } cookie)
        {
            response.Headers.Append("set-cookie", cookie);
        }

        return response;
    }

    /// <summary>Adds the cookies of a new sign-in to a response.</summary>
    public static CfResponse WithCookies(CfResponse response, string[] cookies)
    {
        foreach (var cookie in cookies)
        {
            response.Headers.Append("set-cookie", cookie);
        }

        return response;
    }
}
