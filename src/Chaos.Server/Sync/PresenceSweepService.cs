using Chaos.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Sync;

/// <summary>Expires presence reports that were not renewed, so a closed window or a lost connection clears within the lifetime.</summary>
public sealed class PresenceSweepService(PresenceService presence, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false)) presence.Sweep();
    }
}
