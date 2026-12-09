using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Cloudflare.Web;
using Chaos.Server;
using Chaos.Server.Sync;
using Chaos.Sync;
using SharpFlare;

namespace Chaos.Cloudflare.Sync;

/// <summary><c>POST /v1/sync/calendar-cache</c> and the checks of <c>/v2/presence</c>.</summary>
internal static class SyncExtrasEndpoints
{
    public static CfRouter Map(CfRouter router) => router
        .Post("/v1/sync/calendar-cache", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => SyncReadEndpoints.Identified(c, caller, SyncProtocol.Version1, who => CalendarCache(c, who, db))))
        .Post("/v2/presence", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => SyncReadEndpoints.Identified(c, caller, SyncProtocol.Version2, who => Presence(c, who, db, report: true))))
        .Delete("/v2/presence", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => SyncReadEndpoints.Identified(c, caller, SyncProtocol.Version2, who => Presence(c, who, db, report: false))));

    private static async Task<CfResponse> CalendarCache(CfRouteContext ctx, SyncReadEndpoints.SyncCaller who, SharpFlare.Bindings.CfD1Database db)
    {
        CalendarCacheSnapshot? cache;
        try
        {
            cache = JsonSerializer.Deserialize(await ctx.Request.TextAsync(), ServerJsonContext.Default.CalendarCacheSnapshot);
        }
        catch (JsonException)
        {
            cache = null;
        }

        if (cache is null)
        {
            return ProblemResults.Problem(400, "The calendar cache is not valid.", "invalid-calendar-cache");
        }

        return await new CalendarCacheService(new D1CalendarCacheStore(db), TimeProvider.System).StoreAsync(who.AccountId, cache, default) switch
        {
            CalendarCacheOutcome.Stored => CfResponse.Text("", 200),
            CalendarCacheOutcome.Invalid => ProblemResults.Problem(400, "The calendar cache is not valid.", "invalid-calendar-cache"),
            CalendarCacheOutcome.AccountGone => CfResponse.Text("", 401),
            CalendarCacheOutcome.SourceGone => CfResponse.Text("", 404),
            _ => CfResponse.Text("", 413),
        };
    }

    /// <summary>"I have this open" (or closed): the same checks as Chaos.Server (state, kind, entity, membership), then the presence object records it.</summary>
    private static async Task<CfResponse> Presence(CfRouteContext ctx, SyncReadEndpoints.SyncCaller who, SharpFlare.Bindings.CfD1Database db, bool report)
    {
        PresenceRequest? request;
        if (report)
        {
            try
            {
                request = JsonSerializer.Deserialize(await ctx.Request.TextAsync(), ServerJsonContext.Default.PresenceRequest);
            }
            catch (JsonException)
            {
                request = null;
            }

            if (request is null)
            {
                return ProblemResults.Problem(400, "The request body is not valid.");
            }

            if (request.State is null || !PresenceService.States.Contains(request.State))
            {
                return ProblemResults.Problem(400, "The presence state must be viewing or editing.", "invalid-presence");
            }
        }
        else
        {
            var q = ctx.Request.Query;
            request = Guid.TryParse(q.GetValueOrDefault("spaceId"), out var space)
                ? new PresenceRequest(space, q.GetValueOrDefault("entityKind") ?? "", q.GetValueOrDefault("entityId") ?? "", null) : null;
            if (request is null)
            {
                return ProblemResults.Problem(400, "The request is not valid.");
            }
        }

        if (!PresenceService.Kinds.Contains(request.EntityKind) || string.IsNullOrWhiteSpace(request.EntityId) || request.EntityId.Length > 100)
        {
            return ProblemResults.Problem(400, "The presence report names no valid entity.", "invalid-presence");
        }

        if (request.SpaceId == who.AccountId)
        {
            return CfResponse.Text("", 204);
        }

        var env = ctx.Env;
        var membership = await WebReadEndpoints.Memberships.GetAsync(new D1WebReadStore(db), who.AccountId, default);
        if (!membership.Roles.ContainsKey(request.SpaceId))
        {
            return ProblemResults.Problem(403, "You are not a member of this space.", SyncRejection.NotMember);
        }

        await (report ? Realtime.PresenceDurableObject.Report(env, who.AccountId, request.SpaceId, request.EntityKind, request.State!, request.EntityId)
            : Realtime.PresenceDurableObject.Leave(env, who.AccountId, request.SpaceId, request.EntityKind, request.EntityId));
        return CfResponse.Text("", 204);
    }
}
