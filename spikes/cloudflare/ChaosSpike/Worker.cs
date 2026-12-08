using System.Text.Json.Serialization;
using SharpFlare;

namespace ChaosSpike;

public sealed record HelloPayload(string Message, string Method, string Path, string? Environment);

[JsonSerializable(typeof(HelloPayload))]
internal partial class AppJsonContext : JsonSerializerContext;

[Worker]
public sealed class Worker : WorkerEntrypoint
{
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
        });

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}

