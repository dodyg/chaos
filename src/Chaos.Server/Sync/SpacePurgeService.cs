using Chaos.Server.Data;
using Chaos.Server.Blobs;

namespace Chaos.Server.Sync;

/// <summary>Hard-deletes streams whose 30-day restore window has ended.</summary>
public sealed class SpacePurgeService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<SpacePurgeService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await PurgeDueAsync(scope.ServiceProvider.GetRequiredService<ChaosDbContext>(), clock.GetUtcNow(),
                        stoppingToken, scope.ServiceProvider.GetRequiredService<BlobService>());
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogWarning(error, "Purging expired spaces failed; it will run again");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            log.LogDebug("Space purge service stopped.");
        }
    }

    public static Task<int> PurgeDueAsync(ChaosDbContext db, DateTimeOffset now, CancellationToken ct, BlobService? blobs = null) =>
        new SpacePurger(new EfSpacePurgeStore(db), blobs).PurgeDueAsync(now, ct);
}
