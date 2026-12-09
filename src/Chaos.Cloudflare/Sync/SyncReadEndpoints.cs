using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Cloudflare.Web;
using Chaos.Server;
using Chaos.Server.Sync;
using Chaos.Sync;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Sync;

/// <summary>
/// The read side of sync: <c>/v1/sync/pull|snapshot</c> (the account stream, protocol 1) and <c>/v2/streams</c>,
/// <c>/v2/sync/pull|snapshot</c> (any stream the account may read, protocol 2). They read D1 directly through Core's
/// <c>SyncReadService</c>; only writes go through the stream's Durable Object.
/// </summary>
internal static class SyncReadEndpoints
{
    private static readonly SyncKindCatalog Kinds = new();
    private static readonly SyncOptions Options = new();

    public sealed record SyncCaller(Guid AccountId, Guid DeviceId, int Schema);

    public static CfRouter Map(CfRouter router) => router
        .Get("/v1/sync/pull", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => V1(c, caller, SyncProtocol.Version1, Pull(c, db))))
        .Get("/v1/sync/snapshot", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => V1(c, caller, SyncProtocol.Version1, Snapshot(c, db))))
        .Get("/v2/streams", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => Identified(c, caller, SyncProtocol.Version2, async who => await Streams(who, db))))
        .Get("/v2/sync/pull", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => Identified(c, caller, SyncProtocol.Version2, who => PullV2(c, who, db))))
        .Get("/v2/sync/snapshot", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => Identified(c, caller, SyncProtocol.Version2, who => SnapshotV2(c, who, db))));

    private static SyncReadService Service(CfD1Database db) =>
        new(new D1SyncReadStore(db), TimeProvider.System, Options, Kinds, WebReadEndpoints.Memberships);

    /// <summary>Checks the three protocol headers (and that the device header is the token's device); a failure is the answer to send.</summary>
    public static async Task<CfResponse> Identified(CfRouteContext ctx, ApiEndpoints.Caller caller, int protocolVersion, Func<SyncCaller, Task<CfResponse>> handler)
    {
        if (Identify(ctx, caller, protocolVersion, out var who) is { } refusal)
        {
            return refusal;
        }

        return await handler(who);
    }

    private static Task<CfResponse> V1(CfRouteContext ctx, ApiEndpoints.Caller caller, int version, Func<SyncCaller, Task<CfResponse>> handler) => Identified(ctx, caller, version, handler);

    public static CfResponse? Identify(CfRouteContext ctx, ApiEndpoints.Caller caller, int protocolVersion, out SyncCaller who) => Identify(ctx.Request, caller, protocolVersion, out who);

    public static CfResponse? Identify(CfRequest request, ApiEndpoints.Caller caller, int protocolVersion, out SyncCaller who)
    {
        who = new SyncCaller(caller.AccountId, caller.DeviceId, 0);
        if (!int.TryParse(request.Headers[SyncProtocol.ProtocolHeader], out var protocol) || protocol != protocolVersion)
        {
            return ProblemResults.Problem(400, "This version of Chaos speaks a sync protocol the service does not.", "protocol-unsupported");
        }

        if (!int.TryParse(request.Headers[SyncProtocol.SchemaHeader], out var schema) || schema < 0)
        {
            return ProblemResults.Problem(400, $"The {SyncProtocol.SchemaHeader} header is missing or not a number.", "invalid-header");
        }

        if (!Guid.TryParse(request.Headers[SyncProtocol.DeviceHeader], out var device) || device != caller.DeviceId)
        {
            return ProblemResults.Problem(403, $"The {SyncProtocol.DeviceHeader} header does not match the device this sign-in was made for.", "device-mismatch");
        }

        who = new SyncCaller(caller.AccountId, caller.DeviceId, schema);
        return null;
    }

    private static long After(CfRouteContext ctx) => long.TryParse(ctx.Request.Query.GetValueOrDefault("after"), out var after) ? Math.Max(after, 0) : 0;

    private static int Limit(CfRouteContext ctx) => int.TryParse(ctx.Request.Query.GetValueOrDefault("limit"), out var limit) ? limit : SyncProtocol.MaxPullChanges;

    private static CfResponse Page(PullPage page) => CfResponse.Text(page.Json).WithHeader("content-type", "application/json; charset=utf-8");

    private static CfResponse UnknownKind() => ProblemResults.Problem(400, "The snapshot needs a known kind.", "unknown-kind");

    private static CfResponse NotMember() => ProblemResults.Problem(403, "You are not a member of this space.", SyncRejection.NotMember);

    private static Func<SyncCaller, Task<CfResponse>> Pull(CfRouteContext ctx, CfD1Database db) =>
        async who => Page(await Service(db).PullAsync(who.AccountId, who.Schema, After(ctx), Limit(ctx), default));

    private static Func<SyncCaller, Task<CfResponse>> Snapshot(CfRouteContext ctx, CfD1Database db) =>
        async who => ctx.Request.Query.GetValueOrDefault("kind") is { } kind
            && await Service(db).SnapshotAsync(who.AccountId, who.Schema, kind, ctx.Request.Query.GetValueOrDefault("after"), Limit(ctx), default) is { } page
            ? Page(page) : UnknownKind();

    private static async Task<CfResponse> Streams(SyncCaller who, CfD1Database db)
    {
        var version = (await new D1AccountStore(db).FindLiveAsync(who.AccountId, default))?.MembershipVersion ?? 0;
        var rows = await Service(db).StreamsAsync(who.AccountId, default);
        WebReadEndpoints.Memberships.Invalidate(who.AccountId);
        return CfResponse.Json(new SyncStreamsResponse(version, [.. rows]), ServerJsonContext.Default.SyncStreamsResponse);
    }

    private static async Task<CfResponse> PullV2(CfRouteContext ctx, SyncCaller who, CfD1Database db)
    {
        if (!Guid.TryParse(ctx.Request.Query.GetValueOrDefault("stream"), out var stream))
        {
            return ProblemResults.Problem(400, "The stream is required.", "invalid-stream");
        }

        try
        {
            return Page(await Service(db).PullAsync(who.AccountId, stream, who.Schema, After(ctx), Limit(ctx), default));
        }
        catch (UnauthorizedAccessException)
        {
            return NotMember();
        }
    }

    private static async Task<CfResponse> SnapshotV2(CfRouteContext ctx, SyncCaller who, CfD1Database db)
    {
        if (!Guid.TryParse(ctx.Request.Query.GetValueOrDefault("stream"), out var stream))
        {
            return ProblemResults.Problem(400, "The stream is required.", "invalid-stream");
        }

        try
        {
            return ctx.Request.Query.GetValueOrDefault("kind") is { } kind
                && await Service(db).SnapshotAsync(who.AccountId, stream, who.Schema, kind, ctx.Request.Query.GetValueOrDefault("after"), Limit(ctx), default) is { } page
                ? Page(page) : UnknownKind();
        }
        catch (UnauthorizedAccessException)
        {
            return NotMember();
        }
    }
}
