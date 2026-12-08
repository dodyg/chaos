using System.Runtime.InteropServices.JavaScript;
using SharpFlare;
using SharpFlare.Bindings;

namespace S4Spike;

internal static partial class Js
{
    [JSImport("open", "chaos.stream")] internal static partial int Open();
    [JSImport("response", "chaos.stream")] internal static partial JSObject Response(int id, string contentType);
    [JSImport("write", "chaos.stream")] internal static partial bool Write(int id, string text);
    [JSImport("writeBytes", "chaos.stream")] internal static partial bool WriteBytes(int id, byte[] bytes);
    [JSImport("isClosed", "chaos.stream")] internal static partial bool IsClosed(int id);
    [JSImport("close", "chaos.stream")] internal static partial void Close(int id);
    [JSImport("r2Size", "chaos.stream")] internal static partial Task<double> R2Size(JSObject bucket, string key);
    [JSImport("r2Range", "chaos.stream")] internal static partial Task<byte[]> R2Range(JSObject bucket, string key, double offset, double length);
}

internal static class Sse
{
    public static CfResponse Start(out int id)
    {
        id = Js.Open();
        return new CfResponse(Js.Response(id, "text/event-stream"));
    }
}

/// <summary>S4.2 and S4.3: one hub per name. SSE streams and hibernatable WebSockets both receive every emit.</summary>
[DurableObject("HubDO")]
public sealed class HubDO : DurableObjectBase
{
    private readonly List<int> _streams = [];

    public override async Task<CfResponse> FetchAsync(CfRequest request)
    {
        if (request.Path.EndsWith("/events", StringComparison.Ordinal))
        {
            var response = Sse.Start(out var id);
            _streams.Add(id);
            Js.Write(id, ": connected\n\n");
            return response;
        }

        if (request.Path.EndsWith("/ws", StringComparison.Ordinal))
        {
            var pair = CfWebSocketPair.Create();
            State.AcceptWebSocket(pair.Server, "hub");
            return CfResponse.WebSocketUpgrade(pair.Client);
        }

        if (request.Path.EndsWith("/emit", StringComparison.Ordinal))
        {
            var body = await request.TextAsync();
            var live = 0;
            for (var i = _streams.Count - 1; i >= 0; i--)
            {
                if (Js.Write(_streams[i], "data: " + body + "\n\n")) live++;
                else _streams.RemoveAt(i);
            }
            var sockets = State.GetWebSockets("hub");
            foreach (var ws in sockets) ws.Send(body);
            return CfResponse.OkText("sse=" + live + " ws=" + sockets.Count);
        }

        return CfResponse.NotFound();
    }

    public override Task WebSocketMessageAsync(CfWebSocket ws, string? text, byte[]? bytes)
    {
        if (text is not null) ws.Send("echo:" + text);
        return Task.CompletedTask;
    }
}

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private const int Chunk = 1024 * 1024;

    private static readonly CfRouter Router = new CfRouter()
        // S4.1: same request.
        .Get("/s4/sse", ctx =>
        {
            var response = Sse.Start(out var id);
            ctx.ExecutionContext.WaitUntil(Pump(id));
            return response;
        })
        // S4.2 / S4.3: forwarded to the hub Durable Object.
        .Any("/s4/hub/:name/*action", ctx => ctx.Env.GetDurableObject("HUB").GetByName(ctx.GetRequiredParam("name")).FetchAsync(ctx.Request))
        // S4.4: stream an R2 object in 1 MiB ranges. Peak memory is about one chunk.
        .Get("/s4/r2/:key", ctx =>
        {
            var bucket = ctx.Env.GetRawBinding("BLOBS") ?? throw new InvalidOperationException("no BLOBS binding");
            var key = ctx.GetRequiredParam("key");
            var id = Js.Open();
            var response = new CfResponse(Js.Response(id, "application/octet-stream"));
            ctx.ExecutionContext.WaitUntil(CopyR2(id, bucket, key));
            return response;
        });

    private static async Task CopyR2(int id, JSObject bucket, string key)
    {
        var t0 = DateTime.UtcNow;
        long sent = 0;
        long peak = 0;
        try
        {
            var size = (long)await Js.R2Size(bucket, key);
            for (long offset = 0; offset < size && !Js.IsClosed(id); offset += Chunk)
            {
                var bytes = await Js.R2Range(bucket, key, offset, Math.Min(Chunk, size - offset));
                if (!Js.WriteBytes(id, bytes)) break;
                sent += bytes.Length;
                peak = Math.Max(peak, GC.GetTotalMemory(false));
            }
        }
        finally
        {
            Js.Close(id);
            Console.WriteLine("s4.4 sent=" + sent + " bytes in " + (DateTime.UtcNow - t0).TotalMilliseconds + " ms; peak GC heap " + peak + " bytes");
        }
    }

    private static async Task Pump(int id)
    {
        for (var i = 1; i <= 10 && !Js.IsClosed(id); i++)
        {
            await Task.Delay(1000);
            Js.Write(id, "data: " + i + "\n\n");
        }
        Js.Close(id);
    }

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
