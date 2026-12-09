using System.Diagnostics;
using System.Runtime.InteropServices.JavaScript;
using System.Security.Cryptography;
using System.Text;
using SharpFlare;
using SharpFlare.Bindings;

namespace S8Spike;

internal static partial class Js
{
    [JSImport("r2Size", "chaos.stream")] internal static partial Task<double> R2Size(JSObject bucket, string key);
    [JSImport("r2Range", "chaos.stream")] internal static partial Task<byte[]> R2Range(JSObject bucket, string key, double offset, double length);
    [JSImport("mpCreate", "chaos.stream")] internal static partial Task<string> MpCreate(JSObject bucket, string key);
    [JSImport("mpPart", "chaos.stream")] internal static partial Task<string> MpPart(JSObject bucket, string key, string uploadId, int n, byte[] bytes);
    [JSImport("mpComplete", "chaos.stream")] internal static partial Task<double> MpComplete(JSObject bucket, string key, string uploadId, string partsJson);
    [JSImport("mpAbort", "chaos.stream")] internal static partial Task MpAbort(JSObject bucket, string key, string uploadId);
}

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static byte[] Data(int n, int seed)
    {
        var b = new byte[n];
        new Random(seed).NextBytes(b);
        return b;
    }

    private static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    private static readonly CfRouter Router = new CfRouter()
        // S8.1: typed API round trip of a 1 MiB part
        .Get("/s8/basic", async ctx =>
        {
            var bucket = ctx.Env.GetBucket("BLOBS");
            var sb = new StringBuilder();
            var data = Data(1024 * 1024, 1);
            var key = "blobs/test/part-00001";
            var sw = Stopwatch.StartNew();
            await bucket.PutAsync(key, data);
            sb.AppendLine($"put {sw.ElapsedMilliseconds} ms");
            var head = await bucket.HeadAsync(key);
            sb.AppendLine("head size=" + head?.Size);
            var obj = await bucket.GetAsync(key);
            var back = obj is null ? [] : await obj.BytesAsync();
            sb.AppendLine("get len=" + back.Length + " equal=" + (Hash(back) == Hash(data)));
            await bucket.DeleteAsync(key);
            sb.AppendLine("after delete head=" + (await bucket.HeadAsync(key) is null ? "null" : "present"));
            sb.AppendLine("missing get=" + (await bucket.GetAsync("blobs/none") is null ? "null" : "present"));
            return CfResponse.OkText(sb.ToString());
        })
        // S8.3: ranges through the raw binding (the typed API has no range option)
        .Get("/s8/range", async ctx =>
        {
            var bucket = ctx.Env.GetBucket("BLOBS");
            var raw = ctx.Env.GetRawBinding("BLOBS")!;
            var data = Data(3 * 1024 * 1024 + 123, 2);
            await bucket.PutAsync("blobs/range", data);
            var sb = new StringBuilder();
            foreach (var (off, len) in new[] { (0L, 100L), (1048576L, 1048576L), (3145728L, 123L), (5L, 1L) })
            {
                var r = await Js.R2Range(raw, "blobs/range", off, len);
                sb.AppendLine($"range {off}+{len}: got {r.Length} ok={r.AsSpan().SequenceEqual(data.AsSpan((int)off, (int)len))}");
            }
            sb.AppendLine("size=" + await Js.R2Size(raw, "blobs/range"));
            await bucket.DeleteAsync("blobs/range");
            return CfResponse.OkText(sb.ToString());
        })
        // S8.2: multipart; /s8/multipart?part=MiB&n=count&last=bytes
        .Get("/s8/multipart/:part/:n/:last", async ctx =>
        {
            var raw = ctx.Env.GetRawBinding("BLOBS")!;
            var bucket = ctx.Env.GetBucket("BLOBS");
            var partMib = int.Parse(ctx.GetRequiredParam("part"));
            var count = int.Parse(ctx.GetRequiredParam("n"));
            var lastBytes = int.Parse(ctx.GetRequiredParam("last"));
            var sb = new StringBuilder();
            var key = "blobs/multi-" + partMib;
            try
            {
                var sw = Stopwatch.StartNew();
                var uploadId = await Js.MpCreate(raw, key);
                sb.AppendLine("created uploadId len=" + uploadId.Length);
                var all = new List<byte>();
                var parts = new List<string>();
                for (var i = 1; i <= count; i++)
                {
                    var d = Data(i == count ? lastBytes : partMib * 1024 * 1024, 10 + i);
                    all.AddRange(d);
                    parts.Add(await Js.MpPart(raw, key, uploadId, i, d));
                }
                sb.AppendLine("parts uploaded " + sw.ElapsedMilliseconds + " ms, part json=" + parts[0]);
                var size = await Js.MpComplete(raw, key, uploadId, "[" + string.Join(",", parts) + "]");
                sb.AppendLine("complete size=" + size + " expected=" + all.Count);
                var obj = await bucket.GetAsync(key);
                var back = await obj!.BytesAsync();
                sb.AppendLine("read back equal=" + (Hash(back) == Hash(all.ToArray())));
                await bucket.DeleteAsync(key);
            }
            catch (Exception e) { sb.AppendLine("ERROR " + e.GetType().Name + ": " + e.Message); }
            return CfResponse.OkText(sb.ToString());
        })
        // peak memory: 100 sequential 1 MiB part objects, then list/delete
        .Get("/s8/many", async ctx =>
        {
            var bucket = ctx.Env.GetBucket("BLOBS");
            var sw = Stopwatch.StartNew();
            var d = Data(1024 * 1024, 3);
            for (var i = 0; i < 20; i++) await bucket.PutAsync($"blobs/many/{i:D5}", d);
            var put = sw.ElapsedMilliseconds;
            sw.Restart();
            for (var i = 0; i < 20; i++) await bucket.DeleteAsync($"blobs/many/{i:D5}");
            return CfResponse.OkText($"20 x 1 MiB put {put} ms, delete {sw.ElapsedMilliseconds} ms");
        });

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
