using Chaos.Cloudflare.Auth;
using SharpFlare;

namespace Chaos.Cloudflare;

/// <summary>
/// The Worker's entry point. Cloudflare serves the PWA (<c>/app/*</c>) from static assets without running this code; every
/// other path in <c>wrangler.jsonc</c> <c>run_worker_first</c> lands here.
/// </summary>
[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static readonly CfRouter Router = Sync.SyncExtrasEndpoints.Map(Sync.SyncPushEndpoints.Map(Sync.SyncReadEndpoints.Map(McpAuthEndpoints.Map(ApiEndpoints.Map(WebEndpoints.Map(SignInEndpoints.Map(ConnectEndpoints.Map(new CfRouter()))))))))
        .Get("/health/live", _ => Health())
        .Get("/health/ready", _ => Health())
        // Last: what no route matched answers as Chaos.Server does, an empty 404 (routes added later go above this one).
        .Any("/*", _ => Task.FromResult(CfResponse.Text("", 404)));

    public override async Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
    {
        var response = await Router.RunAsync(request, env, ctx);
        return SecurityHeaders.Apply(response, request.Path);
    }

    /// <summary>Same body and caching as ASP.NET Core's health checks (the headers come from <see cref="SecurityHeaders"/>).</summary>
    private static CfResponse Health() =>
        CfResponse.Text("Healthy")
            .WithHeader("content-type", "text/plain")
            .WithHeader("cache-control", "no-store, no-cache")
            .WithHeader("expires", "Thu, 01 Jan 1970 00:00:00 GMT")
            .WithHeader("pragma", "no-cache");
}
