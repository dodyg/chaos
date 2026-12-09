using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using SharpFlare;
using SharpFlare.Bindings;

namespace S7Spike;

internal static partial class Js
{
    [JSImport("open", "chaos.stream")] internal static partial int Open();
    [JSImport("response", "chaos.stream")] internal static partial JSObject Response(int id, string contentType);
    [JSImport("write", "chaos.stream")] internal static partial bool Write(int id, string text);
}

/// <summary>S7.2: one instance per stream. Allocates seqs, writes through one D1 batch with a stale guard.</summary>
[DurableObject("StreamDO")]
public sealed class StreamDO : DurableObjectBase
{
    private int _pushes;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private async Task<CfResponse> Push(CfD1Database db, string id, string payload)
    {
        await db.Prepare("INSERT OR IGNORE INTO SyncStreams (Id, Seq) VALUES (?1, 0)").Bind(id).RunAsync();
        var cur = await db.Prepare("SELECT Seq FROM SyncStreams WHERE Id = ?1").Bind(id).FirstAsync(JsonCtx.Default.SeqRow);
        var next = cur!.Seq + 1;
        await db.BatchAsync(
        [
            db.Prepare("UPDATE SyncStreams SET Seq = CASE WHEN Seq = ?2 THEN Seq + 1 ELSE NULL END WHERE Id = ?1").Bind(id, cur.Seq),
            db.Prepare("INSERT INTO SyncChanges (StreamId, Seq, Payload) VALUES (?1, ?2, ?3)").Bind(id, next, payload),
        ]);
        _pushes++;
        var hub = Env.GetDurableObject("HUB").GetByName("acct");
        var notify = await hub.FetchAsync("https://do/s7/hub/acct/emit/" + id + "-" + next);
        return CfResponse.OkText(next + " hub=" + await notify.TextAsync());
    }

    public override async Task<CfResponse> FetchAsync(CfRequest request)
    {
        var id = request.Path.Split('/')[3]; // /s7/stream/:id/<action>
        var action = request.Path.Split('/')[^1];
        var db = Env.GetD1("DB");

        if (action == "pushlock")
        {
            var p = await request.TextAsync();
            await _gate.WaitAsync();
            try { return await Push(db, id, p); } finally { _gate.Release(); }
        }

        if (action == "push")
        {
            var payload = await request.TextAsync();
            await db.Prepare("INSERT OR IGNORE INTO SyncStreams (Id, Seq) VALUES (?1, 0)").Bind(id).RunAsync();
            var cur = await db.Prepare("SELECT Seq FROM SyncStreams WHERE Id = ?1").Bind(id).FirstAsync(JsonCtx.Default.SeqRow);
            var next = cur!.Seq + 1;
            // stale guard: aborts the whole batch when Seq moved
            await db.BatchAsync(
            [
                db.Prepare("UPDATE SyncStreams SET Seq = CASE WHEN Seq = ?2 THEN Seq + 1 ELSE NULL END WHERE Id = ?1").Bind(id, cur.Seq),
                db.Prepare("INSERT INTO SyncChanges (StreamId, Seq, Payload) VALUES (?1, ?2, ?3)").Bind(id, next, payload),
            ]);
            _pushes++;
            // S7.4: notify the account hub after commit
            var hub = Env.GetDurableObject("HUB").GetByName("acct");
            var notify = await hub.FetchAsync("https://do/s7/hub/acct/emit/" + id + "-" + next);
            return CfResponse.OkText(next + " hub=" + await notify.TextAsync());
        }

        if (action == "state")
        {
            var alarm = await State.Storage.GetAlarmAsync();
            return CfResponse.OkText("pushes=" + _pushes + " alarm=" + alarm);
        }

        if (action == "lease") // S7.3
        {
            await State.Storage.SetAlarmAfterAsync(TimeSpan.FromSeconds(3));
            return CfResponse.OkText("alarm set");
        }

        return CfResponse.NotFound();
    }

    public override async Task AlarmAsync()
    {
        // S7.3: lease expiry fired; record it in D1 so the test can read it
        var db = Env.GetD1("DB");
        await db.Prepare("INSERT OR REPLACE INTO SyncChanges (StreamId, Seq, Payload) VALUES ('alarm', 1, ?1)").Bind(DateTime.UtcNow.ToString("O")).RunAsync();
        Console.WriteLine("s7.3 alarm fired");
    }
}

[DurableObject("AccountHubDO")]
public sealed class AccountHubDO : DurableObjectBase
{
    private readonly List<int> _streams = [];

    public override async Task<CfResponse> FetchAsync(CfRequest request)
    {
        if (request.Path.EndsWith("/events", StringComparison.Ordinal))
        {
            var id = Js.Open();
            var response = new CfResponse(Js.Response(id, "text/event-stream"));
            _streams.Add(id);
            Js.Write(id, ": connected\n\n");
            return response;
        }
        if (request.Path.Contains("/emit/", StringComparison.Ordinal))
        {
            var body = request.Path[(request.Path.IndexOf("/emit/", StringComparison.Ordinal) + 6)..];
            var live = 0;
            for (var i = _streams.Count - 1; i >= 0; i--)
            {
                if (Js.Write(_streams[i], "data: " + body + "\n\n")) live++; else _streams.RemoveAt(i);
            }
            return CfResponse.OkText("sse=" + live);
        }
        return CfResponse.NotFound();
    }
}

internal sealed record SeqRow(long Seq);
internal sealed record CountRow(long N, long MinSeq, long MaxSeq);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(SeqRow))]
[System.Text.Json.Serialization.JsonSerializable(typeof(CountRow))]
internal sealed partial class JsonCtx : System.Text.Json.Serialization.JsonSerializerContext { }

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static readonly CfRouter Router = new CfRouter()
        .Any("/s7/stream/:id/*action", ctx => ctx.Env.GetDurableObject("STREAM").GetByName(ctx.GetRequiredParam("id")).FetchAsync(ctx.Request))
        .Any("/s7/hub/:name/*action", ctx => ctx.Env.GetDurableObject("HUB").GetByName(ctx.GetRequiredParam("name")).FetchAsync(ctx.Request))
        .Get("/s7/check/:id", async ctx =>
        {
            var db = ctx.Env.GetD1("DB");
            var id = ctx.GetRequiredParam("id");
            var r = await db.Prepare("SELECT COUNT(*) AS N, MIN(Seq) AS MinSeq, MAX(Seq) AS MaxSeq FROM SyncChanges WHERE StreamId = ?1").Bind(id).FirstAsync(JsonCtx.Default.CountRow);
            return CfResponse.OkText($"n={r!.N} min={r.MinSeq} max={r.MaxSeq}");
        })
        .Get("/s7/alarm", async ctx =>
        {
            var db = ctx.Env.GetD1("DB");
            var r = await db.Prepare("SELECT COUNT(*) AS N, 0 AS MinSeq, 0 AS MaxSeq FROM SyncChanges WHERE StreamId = 'alarm'").FirstAsync(JsonCtx.Default.CountRow);
            return CfResponse.OkText("alarm rows=" + r!.N);
        });

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
