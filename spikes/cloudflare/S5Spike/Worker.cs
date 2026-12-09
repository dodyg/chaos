using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using SharpFlare;
using SharpFlare.Bindings;

namespace S5Spike;

public sealed record TypedRow(string Id, long N, string? Nul, string? Big);
public sealed record StreamRow(string Id, long Seq);
public sealed record CountRow(long C);
public sealed record SeqRow(long Seq);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(TypedRow))]
[JsonSerializable(typeof(StreamRow))]
[JsonSerializable(typeof(CountRow))]
[JsonSerializable(typeof(SeqRow))]
internal partial class DbJson : JsonSerializerContext;

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static string Q(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ") + "\"";
    private static string Ok(string name, string detail) => Q(name) + ":{\"pass\":true,\"detail\":" + Q(detail) + "}";
    private static string Fail(string name, Exception e) => Q(name) + ":{\"pass\":false,\"error\":" + Q(e.GetType().Name + ": " + e.Message) + "}";

    private static async Task<string> Step(string name, Func<Task<string>> body)
    {
        try { return Ok(name, await body()); } catch (Exception e) { return Fail(name, e); }
    }

    private static async Task<long> Count(CfD1Database db, string table) =>
        (await db.Prepare("SELECT COUNT(*) AS C FROM " + table).FirstAsync(DbJson.Default.CountRow))!.C;

    // S5.3: typed values in and out.
    private static async Task<string> Typed(CfD1Database db)
    {
        await db.Prepare("DELETE FROM Typed").RunAsync();
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e").ToString("D");
        var big = new string('x', 200 * 1024);
        await db.Prepare("INSERT INTO Typed (Id, N, Nul, Big, Bin) VALUES (?1, ?2, ?3, ?4, ?5)")
            .Bind(id, 9_007_199_254_740_991L, null, big, new byte[] { 1, 2, 3, 250 }).RunAsync();
        var row = await db.Prepare("SELECT Id, N, Nul, Big FROM Typed WHERE Id = ?1").Bind(id).FirstAsync(DbJson.Default.TypedRow);
        var all = (await db.Prepare("SELECT Id, N, Nul, Big FROM Typed").AllAsync()).DeserializeResults(DbJson.Default.TypedRow);
        if (row is null) throw new InvalidOperationException("row not found");
        if (row.Id != id) throw new InvalidOperationException("guid text mismatch");
        if (row.N != 9_007_199_254_740_991L) throw new InvalidOperationException("long mismatch: " + row.N);
        if (row.Nul is not null) throw new InvalidOperationException("null came back as " + row.Nul);
        if (row.Big is null || row.Big.Length != 200 * 1024) throw new InvalidOperationException("200 KB text length " + row.Big?.Length);
        return "guid-as-text ok, long 2^53-1 ok, null ok, 200 KB text ok, rows=" + all.Count;
    }

    // Long beyond 2^53 (D1 returns JSON numbers).
    private static async Task<string> BigLong(CfD1Database db)
    {
        await db.Prepare("DELETE FROM Typed").RunAsync();
        const long v = 9_223_372_036_854_775_807L;
        await db.Prepare("INSERT INTO Typed (Id, N) VALUES (?1, ?2)").Bind("big", v).RunAsync();
        var row = await db.Prepare("SELECT Id, N, Nul, Big FROM Typed WHERE Id = 'big'").FirstAsync(DbJson.Default.TypedRow);
        return "stored long.MaxValue, read back " + row!.N.ToString(CultureInfo.InvariantCulture) + (row.N == v ? " (exact)" : " (LOSSY)");
    }

    private static async Task Reset(CfD1Database db)
    {
        await db.BatchAsync(
            db.Prepare("DELETE FROM SyncChanges"),
            db.Prepare("DELETE FROM SyncStreams"),
            db.Prepare("INSERT INTO SyncStreams (Id, Seq) VALUES ('s1', 10)"),
            db.Prepare("INSERT INTO SyncChanges (StreamId, Seq, Payload) VALUES ('s1', 10, 'seed')"));
    }

    private static CfD1PreparedStatement Guarded(CfD1Database db, long expected) =>
        db.Prepare("UPDATE SyncStreams SET Seq = Seq + 2 WHERE Id = ?1 AND Seq = ?2").Bind("s1", expected);

    private static CfD1PreparedStatement Change(CfD1Database db, long seq) =>
        db.Prepare("INSERT INTO SyncChanges (StreamId, Seq, Payload) VALUES (?1, ?2, ?3)").Bind("s1", seq, "p" + seq);

    private static async Task<string> Batch(CfD1Database db)
    {
        var report = new List<string>();

        // (a) happy path
        await Reset(db);
        var r = await db.BatchAsync(Guarded(db, 10), Change(db, 11), Change(db, 12));
        var seq = (await db.Prepare("SELECT Seq FROM SyncStreams WHERE Id = 's1'").FirstAsync(DbJson.Default.SeqRow))!.Seq;
        report.Add("happy path: results=" + r.Count + ", Seq=" + seq + ", changes=" + await Count(db, "SyncChanges")
            + ", UPDATE meta.rowsWritten=" + r[0].Meta.RowsWritten + ", INSERT meta.rowsWritten=" + r[1].Meta.RowsWritten + ", UPDATE meta.changedDb=" + r[0].Meta.ChangedDb);

        // (b) atomicity: the second INSERT violates the primary key, so the UPDATE must roll back
        await Reset(db);
        try
        {
            await db.BatchAsync(Guarded(db, 10), Change(db, 11), Change(db, 11));
            report.Add("atomicity: NO EXCEPTION (unexpected)");
        }
        catch (Exception e) { report.Add("atomicity: batch threw " + e.GetType().Name + ": " + Trim(e.Message)); }
        seq = (await db.Prepare("SELECT Seq FROM SyncStreams WHERE Id = 's1'").FirstAsync(DbJson.Default.SeqRow))!.Seq;
        report.Add("atomicity after failure: Seq=" + seq + " (10 means rolled back), changes=" + await Count(db, "SyncChanges") + " (1 means nothing inserted)");

        // (c) guard that matches 0 rows: plain UPDATE does not abort the batch
        await Reset(db);
        var g = await db.BatchAsync(Guarded(db, 999), Change(db, 11), Change(db, 12));
        seq = (await db.Prepare("SELECT Seq FROM SyncStreams WHERE Id = 's1'").FirstAsync(DbJson.Default.SeqRow))!.Seq;
        report.Add("stale guard, plain UPDATE: batch ok, UPDATE meta.rowsWritten=" + g[0].Meta.RowsWritten + " changedDb=" + g[0].Meta.ChangedDb
            + ", Seq=" + seq + ", changes=" + await Count(db, "SyncChanges") + " (3 means the INSERTs still ran)");

        // (d) detect through RETURNING
        await Reset(db);
        var ret = await db.Prepare("UPDATE SyncStreams SET Seq = Seq + 2 WHERE Id = ?1 AND Seq = ?2 RETURNING Seq").Bind("s1", 999L).AllAsync();
        var hit = await db.Prepare("UPDATE SyncStreams SET Seq = Seq + 2 WHERE Id = ?1 AND Seq = ?2 RETURNING Seq").Bind("s1", 10L).AllAsync();
        report.Add("RETURNING: stale guard rows=" + ret.DeserializeResults(DbJson.Default.SeqRow).Count + ", matching guard rows=" + hit.DeserializeResults(DbJson.Default.SeqRow).Count);

        // (e) make a stale guard abort the whole batch: Seq is NOT NULL, so a CASE that yields NULL violates the constraint
        await Reset(db);
        var abort = "UPDATE SyncStreams SET Seq = CASE WHEN Seq = ?2 THEN Seq + 2 ELSE NULL END WHERE Id = ?1";
        try
        {
            await db.BatchAsync(db.Prepare(abort).Bind("s1", 999L), Change(db, 11), Change(db, 12));
            report.Add("abort-on-stale-guard: NO EXCEPTION (unexpected)");
        }
        catch (Exception e) { report.Add("abort-on-stale-guard: batch threw " + e.GetType().Name + ": " + Trim(e.Message)); }
        seq = (await db.Prepare("SELECT Seq FROM SyncStreams WHERE Id = 's1'").FirstAsync(DbJson.Default.SeqRow))!.Seq;
        report.Add("abort-on-stale-guard after: Seq=" + seq + ", changes=" + await Count(db, "SyncChanges") + " (1 means rolled back)");
        await Reset(db);
        await db.BatchAsync(db.Prepare(abort).Bind("s1", 10L), Change(db, 11), Change(db, 12));
        seq = (await db.Prepare("SELECT Seq FROM SyncStreams WHERE Id = 's1'").FirstAsync(DbJson.Default.SeqRow))!.Seq;
        report.Add("abort pattern, matching guard: Seq=" + seq + ", changes=" + await Count(db, "SyncChanges") + " (3 expected)");
        return string.Join(" | ", report);
    }

    private static string Trim(string s) => s.Length > 220 ? s[..220] + "..." : s;

    // S5.5: experiments for the limits.
    private static async Task<string> Limits(CfD1Database db)
    {
        var report = new List<string>();
        foreach (var n in new[] { 10, 99, 100, 101, 250 })
        {
            try
            {
                var args = Enumerable.Range(0, n).Select(i => (object?)(long)i).ToArray();
                var sql = "SELECT " + string.Join(",", Enumerable.Range(1, n).Select(i => "?" + i)) + "";
                await db.Prepare(sql).Bind(args).RawJsonAsync();
                report.Add("params " + n + ": ok");
            }
            catch (Exception e) { report.Add("params " + n + ": " + Trim(e.Message)); }
        }
        foreach (var kb in new[] { 50, 90, 110, 200 })
        {
            try
            {
                var sql = "SELECT '" + new string('a', kb * 1024) + "' AS V";
                await db.Prepare(sql).RawJsonAsync();
                report.Add("statement " + kb + " KB: ok");
            }
            catch (Exception e) { report.Add("statement " + kb + " KB: " + Trim(e.Message)); }
        }
        foreach (var mb in new[] { 1, 2, 3 })
        {
            try
            {
                await db.Prepare("DELETE FROM Typed").RunAsync();
                await db.Prepare("INSERT INTO Typed (Id, N, Big) VALUES ('row', 1, ?1)").Bind(new string('r', mb * 1024 * 1024)).RunAsync();
                report.Add("row " + mb + " MB: ok");
            }
            catch (Exception e) { report.Add("row " + mb + " MB: " + Trim(e.Message)); }
        }
        await db.Prepare("DELETE FROM Typed").RunAsync();
        foreach (var n in new[] { 100, 500, 1000, 1500 })
        {
            try
            {
                var stmts = Enumerable.Range(0, n).Select(i => db.Prepare("INSERT INTO Typed (Id, N) VALUES (?1, ?2)").Bind("b" + n + "-" + i, (long)i)).ToArray();
                await db.BatchAsync(stmts);
                report.Add("batch " + n + " statements: ok");
            }
            catch (Exception e) { report.Add("batch " + n + " statements: " + Trim(e.Message)); }
        }
        await db.Prepare("DELETE FROM Typed").RunAsync();
        return string.Join(" | ", report);
    }

    private static async Task<CfResponse> Run(CfEnv env, Func<CfD1Database, Task<string>> step, string name)
    {
        var db = env.GetD1("DB");
        var json = "{" + await Step(name, () => step(db)) + "}";
        return CfResponse.Text(json).WithHeader("content-type", "application/json");
    }

    private static readonly CfRouter Router = new CfRouter()
        .Get("/s5/typed", ctx => Run(ctx.Env, Typed, "typed"))
        .Get("/s5/biglong", ctx => Run(ctx.Env, BigLong, "biglong"))
        .Get("/s5/batch", ctx => Run(ctx.Env, Batch, "batch"))
        .Get("/s5/limits", ctx => Run(ctx.Env, Limits, "limits"));

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
