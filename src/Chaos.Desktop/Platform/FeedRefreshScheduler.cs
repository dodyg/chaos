using Chaos.Application.Activity;
using Chaos.Application.Feeds;

namespace Chaos.Desktop.Platform;

/// <summary>
/// Looks for feeds that are due every 30 seconds while the app runs. How often a feed is actually fetched is the person's
/// setting (default 10 minutes), applied by the refresher. With no feed a tick makes no request; one failing feed never stops the timer.
/// </summary>
public sealed class FeedRefreshScheduler(FeedRefresher refresher, TimeProvider clock, IJobRuns? jobRuns = null) : IDisposable
{
    private ITimer? _timer;
    private int _running;

    public void Start() => _timer ??= clock.CreateTimer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30));

    public async Task TickAsync()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        try
        {
            await JobPass.RunAsync(jobRuns, ActivitySources.Schedule, ActivityActions.FeedRefresh, async ct =>
            {
                await refresher.ApplyRetentionAsync(ct);
                await refresher.EnsureSearchIndexAsync(ct);
                if (await refresher.HasFeedsAsync(ct))
                {
                    await refresher.RefreshAsync(ct: ct, onlyDue: true);
                }
            }, CancellationToken.None);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning("Feed refresh failed: " + error.GetType().Name);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    public void Dispose() => _timer?.Dispose();
}
