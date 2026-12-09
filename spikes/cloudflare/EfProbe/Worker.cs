using Microsoft.EntityFrameworkCore;
using SharpFlare;
using System.Linq;

namespace EfProbe;

public sealed class Note { public int Id { get; set; } public string Title { get; set; } = ""; }

public sealed class ProbeContext : DbContext
{
    public DbSet<Note> Notes => Set<Note>();
    protected override void OnConfiguring(DbContextOptionsBuilder o) => o.UseSqlite("Data Source=:memory:");
}

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static CfResponse Steps() => CfResponse.Text(CompiledProbe.Run());

    private static readonly CfRouter Router = new CfRouter()
        .Get("/model", ctx =>
        {
            try { using var c = new ProbeContext(); return CfResponse.Text(c.Model.ToDebugString()); }
            catch (Exception e) { return CfResponse.Text(e.GetType().FullName + ": " + e.Message, 500); }
        })
        .Get("/compiled", ctx => Steps())
        .Get("/create", ctx =>
        {
            try { using var c = new ProbeContext(); c.Database.OpenConnection(); var ok = c.Database.EnsureCreated(); return CfResponse.Text("created=" + ok); }
            catch (Exception e) { return CfResponse.Text(e.GetType().FullName + ": " + e.Message, 500); }
        });

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}

public static class CompiledProbe
{
    public static string Run()
    {
        var sb = new System.Text.StringBuilder();
        void Step(string name, Func<string> f)
        {
            try { sb.AppendLine(name + ": ok " + f()); }
            catch (Exception e) { sb.AppendLine(name + ": " + e.GetType().FullName + ": " + e.Message); }
        }
        SchemaProbe.D1Context? ctx = null;
        Step("create context", () => { ctx = new SchemaProbe.D1Context(":memory:"); return ""; });
        Step("compiled model entity count", () => ctx!.Model.GetEntityTypes().Count().ToString());
        Step("LINQ ToQueryString", () => ctx!.SyncChanges.Where(c => c.Seq > 1).OrderBy(c => c.Seq).Take(3).ToQueryString().Replace("\n", " "));
        Step("open connection", () => { ctx!.Database.OpenConnection(); return ""; });
        return sb.ToString();
    }
}
