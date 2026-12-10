using Chaos.Cloudflare.Auth;
using SharpFlare;

namespace Chaos.Cloudflare;

/// <summary>
/// The Worker's entry point. Cloudflare serves the PWA (<c>/app/*</c>) from static assets without running this code; every
/// other path in <c>cloudflare.config.ts</c> <c>assets.runWorkerFirst</c> lands here.
/// </summary>
[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static readonly CfRouter Router = Sync.AgentEndpoints.Map(Blobs.BlobEndpoints.Map(Sync.SpaceEndpoints.Map(Realtime.EventEndpoints.Map(Sync.SyncExtrasEndpoints.Map(Sync.SyncPushEndpoints.Map(Sync.SyncReadEndpoints.Map(McpAuthEndpoints.Map(ApiEndpoints.Map(WebEndpoints.Map(SignInEndpoints.Map(ConnectEndpoints.Map(new CfRouter()))))))))))))
        .Get("/health/live", _ => Health())
        .Get("/health/ready", _ => Health())
        // Last: what no route matched answers as Chaos.Server does, an empty 404 (routes added later go above this one).
        .Any("/*", _ => Task.FromResult(CfResponse.Text("", 404)));

    public override async Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
    {
        var response = await Router.RunAsync(request, env, ctx);
        // An event stream comes from its Durable Object with its headers set and cannot be changed here.
        return request.Path.EndsWith("/events", StringComparison.Ordinal) && response.Status == 200 ? response : SecurityHeaders.Apply(response, request.Path);
    }

    /// <summary>Cron triggers (<c>cloudflare.config.ts</c> <c>triggers</c>): the background work of Chaos.Server.</summary>
    public override Task ScheduledAsync(CfScheduledEvent controller, CfEnv env, CfExecutionContext ctx) => Jobs.CronJobs.RunAsync(controller.Cron, env);

    /// <summary>Same body and caching as ASP.NET Core's health checks (the headers come from <see cref="SecurityHeaders"/>).</summary>
    private static CfResponse Health() =>
        CfResponse.Text("Healthy")
            .WithHeader("content-type", "text/plain")
            .WithHeader("cache-control", "no-store, no-cache")
            .WithHeader("expires", "Thu, 01 Jan 1970 00:00:00 GMT")
            .WithHeader("pragma", "no-cache");
}
