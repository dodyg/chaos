using System.Text.Json.Serialization;
using S1;
using SharpFlare;

namespace ChaosSpike;

public sealed record HelloPayload(string Message, string Method, string Path, string? Environment);

[JsonSerializable(typeof(HelloPayload))]
internal partial class AppJsonContext : JsonSerializerContext;

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    // Runs a shared spike case and returns its JSON. A failure is reported as a 500 with the exception type and message,
    // so a failing capability is recorded exactly rather than hidden.
    private static CfResponse Run(Func<string> f)
    {
        try { return CfResponse.Text(f()).WithHeader("content-type", "application/json"); }
        catch (Exception e) { return CfResponse.Text(e.GetType().FullName + ": " + e.Message, 500); }
    }

    private static async Task<CfResponse> RunAsync(Func<Task<string>> f)
    {
        try { return CfResponse.Text(await f()).WithHeader("content-type", "application/json"); }
        catch (Exception e) { return CfResponse.Text(e.GetType().FullName + ": " + e.Message, 500); }
    }

    private static readonly CfRouter Router = new CfRouter()
        .Get("/", ctx =>
        {
            var envName = ctx.Env.TryGetVar("ENVIRONMENT") ?? "development";
            var payload = new HelloPayload("Hello from SharpFlare!", ctx.Request.Method, ctx.Request.Path, envName);
            return CfResponse.Json(payload, AppJsonContext.Default.HelloPayload);
        })
        .Get("/hello/:name", ctx =>
        {
            var name = ctx.GetRequiredParam("name");
            return CfResponse.OkText($"Hello, {name}!");
        })
        .Get("/s1/quickadd", ctx => Run(() => S1Cases.QuickAdd(
            ctx.Request.Query.GetValueOrDefault("text") ?? "", ctx.Request.Query.GetValueOrDefault("zone") ?? "UTC")))
        .Get("/s1/recurrence", ctx => Run(S1Cases.Recurrence))
        .Get("/s1/routing", ctx => Run(S1Cases.Routing))
        .Get("/s1/merge", ctx => Run(S1Cases.MergeCases))
        .Get("/s2/tz", ctx => Run(() => S2Cases.Tz(TimeZoneInfo.FindSystemTimeZoneById)))
        .Get("/s2/custom", ctx => Run(() => S2Custom.Probe(TimeZoneInfo.FindSystemTimeZoneById)))
        .Get("/s3/crypto", ctx => RunAsync(S3Cases.Run))
        .Get("/s3/blob", async ctx => CfResponse.Bytes(await S3Cases.Blob(1048576 + 7)))
        .Get("/s6/seed", ctx => RunAsync(() => S6Routes.Seed(ctx.Env)))
        .Get("/s6/queries", async ctx => { try { return CfResponse.Text(await S6Routes.Queries(ctx.Env)); } catch (Exception e) { return CfResponse.Text(e.GetType().FullName + ": " + e.Message, 500); } });

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
