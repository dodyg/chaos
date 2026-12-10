using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Blobs;
using Chaos.Cloudflare.Data;
using Chaos.Server;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Jobs;

/// <summary>
/// The scheduled jobs (CF15): what Chaos.Server runs as background services. Each job runs on its own, so one that fails does not stop the others,
/// and only its name and a count are logged.
/// </summary>
internal static class CronJobs
{
    /// <summary>Every minute: claims whose time ran out (<c>ClaimExpiryService</c>).</summary>
    public const string Minute = "* * * * *";

    /// <summary>Every quarter hour: everything else.</summary>
    public const string QuarterHour = "*/15 * * * *";

    public static async Task RunAsync(string cron, CfEnv env)
    {
        var db = env.GetD1("DB");
        var now = TimeProvider.System.GetUtcNow();
        if (cron == Minute)
        {
            await Job("claim-expiry", async () =>
            {
                var unit = new D1SpaceUnit(db);
                var changes = new ServerChangeWriter(unit, TimeProvider.System, Sync.SyncPushEndpoints.Kinds);
                return await Sync.AgentEndpoints.Service(env, db, unit, changes, new Realtime.HubNotifier(env, db)).ExpireDueAsync(default);
            });
            return;
        }

        await Job("blob-sweep", async () =>
        {
            var (blobs, uploads) = await Blobs.BlobEndpoints.Service(env, db).SweepAsync(default);
            return blobs + uploads;
        });
        await Job("space-purge", async () => await new SpacePurger(new D1SpacePurgeStore(db), Blobs.BlobEndpoints.Service(env, db)).PurgeDueAsync(now, default));
        await Job("change-log-prune", async () => (int)await new D1SyncReadStore(db).PruneChangesAsync(now - SyncProtocol.ChangeLogHorizon, default));
        await Job("expired-rows", async () =>
        {
            var at = D1Convert.Ms(now);
            var removed = 0;
            foreach (var statement in new[]
            {
                D1Queries.CronDeleteEmailCodesStatement(db, at), D1Queries.CronDeleteOAuthTokensStatement(db, at), D1Queries.CronDeleteUnusedGrantsStatement(db, at),
                D1Queries.CronDeleteDeletedTokensStatement(db, at), D1Queries.CronDeleteWebSessionsStatement(db, at), D1Queries.CronDeletePendingLinksStatement(db, at),
                D1Queries.CronDeleteStreamLeasesStatement(db, at), D1Queries.CronDeleteRateCountersStatement(db, at - 7_200_000),
            })
            {
                removed += (int)(await statement.RunAsync()).Meta.Changes;
            }

            return removed;
        });
    }

    private static async Task Job(string name, Func<Task<int>> work)
    {
        try
        {
            Console.WriteLine($"cron: {name} done, {await work()} changed");
        }
        catch (Exception error)
        {
            Console.WriteLine($"cron: {name} failed: {error.GetType().Name}");
        }
    }
}

/// <summary><see cref="ISpacePurgeStore"/> on D1.</summary>
internal sealed class D1SpacePurgeStore(CfD1Database db) : ISpacePurgeStore
{
    private static string Json(Guid[] ids) => JsonSerializer.Serialize(ids.Select(id => id.ToString("D")).ToArray(), WorkerJsonContext.Default.StringArray);

    public async Task<List<Guid>> DueSpacesAsync(DateTimeOffset now, CancellationToken ct) =>
        [.. (await D1Queries.CronDueSpacesStatement(db, D1Convert.Ms(now)).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];

    public async Task<List<Guid>> ObjectsOfAsync(Guid[] streams, CancellationToken ct) =>
        [.. (await D1Queries.CronObjectsOfStatement(db, Json(streams)).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];

    public async Task<List<PurgedUpload>> UploadsOfAsync(Guid[] streams, CancellationToken ct) =>
        [.. (await D1Queries.CronUploadsOfStatement(db, Json(streams)).AllAsync()).DeserializeResults(D1JsonContext.Default.StaleUploadRow)
            .Select(row => new PurgedUpload(Guid.Parse(row.AccountId), Guid.Parse(row.StreamId), row.Sha256))];

    public async Task<int> DeleteStreamsAsync(Guid[] streams, CancellationToken ct)
    {
        await D1Queries.CronDeleteStreamsStatement(db, Json(streams)).RunAsync();
        return streams.Length;
    }
}
