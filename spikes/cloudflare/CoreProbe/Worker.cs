using Chaos.Server;
using SharpFlare;

namespace CoreProbe;

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static readonly CfRouter Router = new CfRouter()
        .Get("/", _ => CfResponse.Text(typeof(ServerJsonContext).FullName ?? "core"));

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx) => Router.RunAsync(request, env, ctx);
}
