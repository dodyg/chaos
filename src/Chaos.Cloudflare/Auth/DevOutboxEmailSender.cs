using Chaos.Cloudflare.Data;
using Chaos.Server.Auth;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Auth;

/// <summary>Writes outgoing mail to the <c>DevOutbox</c> table instead of sending it. Local development only (<c>CHAOS_DEV_OUTBOX=1</c>); a real provider comes with D-CF2.</summary>
internal sealed class DevOutboxEmailSender(CfD1Database db, bool enabled, TimeProvider clock) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        if (!enabled)
        {
            throw new InvalidOperationException("No mail provider is configured (CHAOS_DEV_OUTBOX is not set).");
        }

        await D1Queries.InsertDevOutboxRowStatement(db, new DevOutboxRow { ToAddress = to, Subject = subject, Body = body, CreatedAt = clock.GetUtcNow() }).RunAsync();
    }
}

internal sealed class NullLog : Chaos.Server.Ports.IChaosLog
{
    public void Warning(Exception? error, string message)
    {
    }
}
