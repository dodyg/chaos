using System.Security.Cryptography;
using SharpFlare;

namespace ReproSpike;

/// <summary>Minimal repro for the S10 instability. Every route is tiny; each isolates one suspect.</summary>
[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static int _count;

    private static readonly CfRouter Router = new CfRouter()
        // sync, no work
        .Get("/sync", ctx => CfResponse.OkText("ok " + Interlocked.Increment(ref _count)))
        // sync CPU: n rounds of SHA-256 over 1 KiB
        .Get("/cpu/:n", ctx =>
        {
            var n = int.Parse(ctx.GetRequiredParam("n"));
            var data = new byte[1024];
            for (var i = 0; i < n; i++) data = SHA256.HashData(data).Concat(new byte[992]).ToArray();
            return CfResponse.OkText("cpu " + n + " " + data[0]);
        })
        // async that yields, no CPU
        .Get("/async", async ctx =>
        {
            await Task.Yield();
            return CfResponse.OkText("async ok");
        })
        // async with a real awaited timer (needs I/O)
        .Get("/delay", async ctx =>
        {
            await Task.Delay(20);
            return CfResponse.OkText("delay ok");
        })
        .Get("/delay/:ms", async ctx => { await Task.Delay(int.Parse(ctx.GetRequiredParam("ms"))); return CfResponse.OkText("d"); })
        // RSA key generation: the heaviest call in the S3 route (hundreds of ms CPU)
        .Get("/rsa", ctx =>
        {
            using var rsa = RSA.Create(2048);
            return CfResponse.OkText("rsa " + rsa.KeySize);
        })
        // allocation pressure: n MiB held at once
        .Get("/alloc/:mb", ctx =>
        {
            var mb = int.Parse(ctx.GetRequiredParam("mb"));
            var keep = new List<byte[]>();
            for (var i = 0; i < mb; i++) keep.Add(new byte[1024 * 1024]);
            return CfResponse.OkText("alloc " + keep.Count);
        })
        // throws on purpose: does an exception poison later requests?
        .Get("/throw", ctx => { if (ctx is not null) throw new InvalidOperationException("boom"); return CfResponse.OkText("x"); });

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
