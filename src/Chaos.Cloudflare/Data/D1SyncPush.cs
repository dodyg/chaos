using Chaos.Cloudflare.Realtime;
using Chaos.Cloudflare.Web;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

/// <summary>The web writes' entry into the merge path: Core's push engine over D1, with the hubs told after the commit.</summary>
internal sealed class D1SyncPush(CfEnv env, CfD1Database db) : ISyncPush
{
    public Task<(PushOutcome? Outcome, string? Refusal)> PushPreparedAsync(Guid accountId, Guid deviceId, int clientSchema, int protocolVersion,
        Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct) =>
        new SyncPushEngine(new D1SyncPushStore(db), new HubNotifier(env, db), TimeProvider.System, Sync.SyncPushEndpoints.Options, Sync.SyncPushEndpoints.Kinds, WebReadEndpoints.Memberships)
            .PushCoreAsync(accountId, deviceId, clientSchema, protocolVersion, null, prepare, ct);
}
