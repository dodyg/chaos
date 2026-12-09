using SharpFlare;

namespace Chaos.Cloudflare;

/// <summary>
/// The headers <c>Chaos.Server.Web.SecurityHeaders.UseSecurityHeaders</c> adds, with the same values. Static files under
/// <c>/app</c> get them from <c>public/_headers</c>, which must be kept equal to <see cref="AppPolicy"/>.
/// </summary>
internal static class SecurityHeaders
{
    public const string AppPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; worker-src 'self'; manifest-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; form-action 'self'";
    public const string ApiPolicy = "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'";

    public static CfResponse Apply(CfResponse response, string path)
    {
        var isApp = path == "/app" || path.StartsWith("/app/", StringComparison.Ordinal);
        response = response
            .WithHeader("x-content-type-options", "nosniff")
            .WithHeader("referrer-policy", "no-referrer")
            .WithHeader("content-security-policy", isApp ? AppPolicy : ApiPolicy);
        // Health checks keep the cache headers ASP.NET Core gives them; everything else is never cached.
        return path.StartsWith("/health", StringComparison.Ordinal) ? response : response.WithHeader("cache-control", "no-store");
    }
}
