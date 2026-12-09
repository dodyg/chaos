using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Cloudflare.Sync;
using Chaos.Cloudflare.Web;
using Chaos.Server.Sync;
using Chaos.Sync;
using SharpFlare;

namespace Chaos.Cloudflare.Realtime;

/// <summary>
/// <c>/v1/sync/events</c>, <c>/v2/sync/events</c> and <c>/v1/web/events</c>: the Worker authenticates and validates, then hands the open
/// connection to the account's <see cref="AccountHubDurableObject"/>, which keeps writing to it (spike S4, CLOUDFLARE.md 3.5).
/// </summary>
internal static class EventEndpoints
{
    public static CfRouter Map(CfRouter router) => router
        .Get("/v1/sync/events", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) =>
            SyncReadEndpoints.Identified(c, caller, SyncProtocol.Version1, who => AccountHub.Open(c.Env, "v1", who.AccountId, who.DeviceId))))
        .Get("/v2/sync/events", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) =>
            SyncReadEndpoints.Identified(c, caller, SyncProtocol.Version2, who => StreamV2(c, who, db))));

    /// <summary>Ahead of the catch-all of <c>/v1/web</c>, so it is mapped with the web routes.</summary>
    public static CfRouter MapWeb(CfRouter router) => router.Get("/v1/web/events", Web);

    private static async Task<CfResponse> StreamV2(CfRouteContext ctx, SyncReadEndpoints.SyncCaller who, SharpFlare.Bindings.CfD1Database db)
    {
        if (Guid.TryParse(ctx.Request.Query.GetValueOrDefault("stream"), out var requested) && requested != who.AccountId)
        {
            var membership = await WebReadEndpoints.Memberships.GetAsync(new D1WebReadStore(db), who.AccountId, default);
            if (!membership.Roles.ContainsKey(requested))
            {
                return ProblemResults.Problem(403, "You are not a member of this space.", SyncRejection.NotMember);
            }
        }

        return await AccountHub.Open(ctx.Env, "v2", who.AccountId, who.DeviceId);
    }

    private static async Task<CfResponse> Web(CfRouteContext ctx)
    {
        var (caller, refusal) = await WebSessions.RequireAsync(ctx, TimeProvider.System, write: false);
        if (caller is null)
        {
            return refusal!;
        }

        // The page asks for its own device; another one means the session changed underneath it.
        return Guid.TryParse(ctx.Request.Query.GetValueOrDefault("device"), out var device) && device == caller.DeviceId
            ? await AccountHub.Open(ctx.Env, "web", caller.AccountId, caller.DeviceId)
            : ProblemResults.Problem(409, "Your web session changed. Refresh and try again.");
    }
}
