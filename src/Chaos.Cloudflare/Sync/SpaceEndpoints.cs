using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Cloudflare.Realtime;
using Chaos.Cloudflare.Web;
using Chaos.Server;
using Chaos.Server.Api;
using Chaos.Server.Auth;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Sync;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(SpaceDto))]
[JsonSerializable(typeof(MemberDto))]
[JsonSerializable(typeof(IReadOnlyList<MemberDto>))]
[JsonSerializable(typeof(IReadOnlyList<InviteDto>))]
[JsonSerializable(typeof(CreatedInviteDto))]
[JsonSerializable(typeof(MoveDto))]
[JsonSerializable(typeof(bool))]
internal partial class SpaceJsonContext : JsonSerializerContext;

/// <summary>
/// Spaces, members, invites and moves under <c>/v2</c> (CF11), over Core's <c>SpaceService</c> and the D1 unit of work. A space operation reads
/// committed rows, commits one guarded batch and retries when another change got there first; the hubs are told after the commit.
/// </summary>
internal static class SpaceEndpoints
{
    private static readonly TimeProvider Clock = TimeProvider.System;

    public static CfRouter Map(CfRouter router) => router
        .Post("/v2/spaces", ctx => Run<CreateSpaceRequest, SpaceDto>(ctx, ServerJsonContext.Default.CreateSpaceRequest, SpaceJsonContext.Default.SpaceDto,
            (service, who, body) => service.CreateAsync(who.AccountId, body, who.DeviceId, default)))
        .Delete("/v2/spaces/:spaceId", ctx => Run(ctx, SpaceJsonContext.Default.Boolean, (service, who) => service.DeleteAsync(who.AccountId, who.DeviceId, Space(ctx), default)))
        .Post("/v2/spaces/:spaceId/restore", ctx => Run(ctx, SpaceJsonContext.Default.Boolean, (service, who) => service.RestoreAsync(who.AccountId, who.DeviceId, Space(ctx), default)))
        .Get("/v2/spaces/:spaceId/members", ctx => Run(ctx, SpaceJsonContext.Default.IReadOnlyListMemberDto, (service, who) => service.ListMembersAsync(who.AccountId, Space(ctx), default)))
        .Any("/v2/spaces/:spaceId/members/:memberId", Member)
        .Post("/v2/spaces/:spaceId/leave", ctx => Run(ctx, SpaceJsonContext.Default.MemberDto, (service, who) => service.RemoveCurrentAsync(who.AccountId, who.DeviceId, Space(ctx), default)))
        .Post("/v2/spaces/:spaceId/invites", CreateInvite)
        .Get("/v2/spaces/:spaceId/invites", ctx => Run(ctx, SpaceJsonContext.Default.IReadOnlyListInviteDto, (service, who) => service.ListInvitesAsync(who.AccountId, Space(ctx), default)))
        .Delete("/v2/spaces/:spaceId/invites/:inviteId", ctx => Run(ctx, SpaceJsonContext.Default.Boolean,
            (service, who) => service.RevokeInviteAsync(who.AccountId, who.DeviceId, Space(ctx), Guid.Parse(ctx.GetRequiredParam("inviteId")), default)))
        .Post("/v2/invites/accept", Accept)
        .Post("/v2/spaces/:spaceId/moves", ctx => Run<MoveRequest, MoveDto>(ctx, ServerJsonContext.Default.MoveRequest, SpaceJsonContext.Default.MoveDto,
            (service, who, body) => service.MoveAsync(who.AccountId, who.DeviceId, Space(ctx), body, default)))
        // The sign-in page of an invitation link. Joining needs a sign-in cookie for the whole site, which the Worker does not have yet.
        .Get("/invite/:token", _ => Task.FromResult(SignInPages.MessagePage("A Chaos invitation", "Sign in to Chaos, then open this link again to join the space.")));

    private static Guid Space(CfRouteContext ctx) => Guid.TryParse(ctx.GetRequiredParam("spaceId"), out var id) ? id : Guid.Empty;

    private static SpaceService Service(CfEnv env, CfD1Database db, string? baseUrl = null)
    {
        var unit = new D1SpaceUnit(db);
        var notifier = new HubNotifier(env, db);
        var dev = env.TryGetVar("CHAOS_DEV_OUTBOX") == "1";
        var changes = new ServerChangeWriter(unit, Clock, SyncPushEndpoints.Kinds);
        return new SpaceService(new D1SpaceStore(unit), Clock, changes, WebReadEndpoints.Memberships, notifier, notifier,
            new DevOutboxEmailSender(db, dev, Clock), new SharingOptions { PublicBaseUrl = env.TryGetVar("CHAOS_PUBLIC_BASE_URL") ?? baseUrl }, new NullLog(), AgentEndpoints.Service(env, db, unit, changes, notifier));
    }

    /// <summary>Authenticate (401), then the v2 protocol header (400), as the v2 group does in Chaos.Server.</summary>
    internal static Task<CfResponse> V2(CfRouteContext ctx, Func<ApiEndpoints.Caller, CfD1Database, Task<CfResponse>> handler) =>
        ApiEndpoints.Guard(ctx, (c, caller, db) => int.TryParse(c.Request.Headers[SyncProtocol.ProtocolHeader], out var protocol) && protocol == SyncProtocol.Version2
            ? Guard(handler(caller, db))
            : Task.FromResult(ProblemResults.Problem(400, "This version of Chaos speaks a sync protocol the service does not.", "protocol-unsupported")));

    private static async Task<CfResponse> Guard(Task<CfResponse> work)
    {
        try
        {
            return await work;
        }
        catch (PushBusyException)
        {
            return ProblemResults.Problem(503, "The space is busy. Try again.", "busy");
        }
    }

    private static Task<CfResponse> Run<T>(CfRouteContext ctx, JsonTypeInfo<T> type, Func<SpaceService, ApiEndpoints.Caller, Task<SpaceOperation<T>>> call) =>
        V2(ctx, async (who, db) => Respond(await call(Service(ctx.Env, db), who), type));

    private static Task<CfResponse> Run<TBody, T>(CfRouteContext ctx, JsonTypeInfo<TBody> bodyType, JsonTypeInfo<T> type, Func<SpaceService, ApiEndpoints.Caller, TBody, Task<SpaceOperation<T>>> call)
        where TBody : class =>
        V2(ctx, async (who, db) =>
        {
            TBody? body;
            try
            {
                body = JsonSerializer.Deserialize(await ctx.Request.TextAsync(), bodyType);
            }
            catch (JsonException)
            {
                body = null;
            }

            return body is null ? ProblemResults.Problem(400, "The request body is not valid.") : Respond(await call(Service(ctx.Env, db), who, body), type);
        });

    private static Task<CfResponse> Member(CfRouteContext ctx) => ctx.Request.Method switch
    {
        "PATCH" when ctx.GetRequiredParam("memberId") == "me" => Run<MemberProfileRequest, MemberDto>(ctx, ServerJsonContext.Default.MemberProfileRequest, SpaceJsonContext.Default.MemberDto,
            (service, who, body) => service.UpdateProfileAsync(who.AccountId, Space(ctx), body, default)),
        "PATCH" when Guid.TryParse(ctx.GetRequiredParam("memberId"), out var member) => Run<MemberRoleRequest, MemberDto>(ctx, ServerJsonContext.Default.MemberRoleRequest, SpaceJsonContext.Default.MemberDto,
            (service, who, body) => service.ChangeRoleAsync(who.AccountId, who.DeviceId, Space(ctx), member, body.Role, default)),
        "DELETE" when Guid.TryParse(ctx.GetRequiredParam("memberId"), out var member) => Run(ctx, SpaceJsonContext.Default.MemberDto,
            (service, who) => service.RemoveAsync(who.AccountId, who.DeviceId, Space(ctx), member, default)),
        _ => Task.FromResult(CfResponse.Text("", 405)),
    };

    private static Task<CfResponse> CreateInvite(CfRouteContext ctx) =>
        V2(ctx, async (who, db) =>
        {
            CreateInviteRequest? body;
            try
            {
                body = JsonSerializer.Deserialize(await ctx.Request.TextAsync(), ServerJsonContext.Default.CreateInviteRequest);
            }
            catch (JsonException)
            {
                body = null;
            }

            // The configured address; only a development host, which has none, falls back to the request, because the Host header is the caller's.
            var configured = ctx.Env.TryGetVar("CHAOS_PUBLIC_BASE_URL") is { Length: > 0 } url ? url
                : ctx.Env.TryGetVar("CHAOS_DEV_OUTBOX") == "1" ? new Uri(ctx.Request.Url).GetLeftPart(UriPartial.Authority) : null;
            if (configured is null)
            {
                return ProblemResults.Problem(503, "This service has no public address for invite links.", "invite-unavailable");
            }

            return body is null ? ProblemResults.Problem(400, "The request body is not valid.")
                : Respond(await Service(ctx.Env, db, configured).CreateInviteAsync(who.AccountId, who.DeviceId, Space(ctx), body, configured, default), ServerJsonContext.Default.CreatedInviteDto);
        });

    private static Task<CfResponse> Accept(CfRouteContext ctx) =>
        V2(ctx, async (who, db) =>
        {
            if (!await RateLimits.TryAcquireAsync(ctx.Env, "invite-account:" + who.AccountId.ToString("N"), RateLimits.InviteAccount)
                | !await RateLimits.TryAcquireAsync(ctx.Env, "invite-ip:" + RateLimits.Address(ctx.Request), RateLimits.InviteIp))
            {
                return ProblemResults.Problem(429, "Too many invite attempts. Try again in an hour.", SyncRejection.RateLimited);
            }

            AcceptInviteRequest? body;
            try
            {
                body = JsonSerializer.Deserialize(await ctx.Request.TextAsync(), ServerJsonContext.Default.AcceptInviteRequest);
            }
            catch (JsonException)
            {
                body = null;
            }

            var token = body?.Token?.Trim();
            return string.IsNullOrEmpty(token) || token.Length > 200
                ? ProblemResults.Problem(400, "That invitation is not valid.", "invite-invalid")
                : Respond(await Service(ctx.Env, db).AcceptAsync(who.AccountId, who.DeviceId, token, default), SpaceJsonContext.Default.SpaceDto);
        });

    private static CfResponse Respond<T>(SpaceOperation<T> operation, JsonTypeInfo<T> type) =>
        operation.Succeeded ? CfResponse.Json(operation.Value!, type)
            : ProblemResults.Problem(StatusFor(operation.Error!), operation.Detail ?? "The request was refused.", operation.Error);

    private static int StatusFor(string code) => code switch
    {
        SyncRejection.NotMember or SyncRejection.Forbidden => 403,
        SyncRejection.RateLimited => 429,
        "space-unavailable" or "member-not-found" or "container-not-found" or "invite-not-found" => 404,
        "invite-expired" or "invite-used" or "invite-revoked" or "invite-invalid" or "invite-email-mismatch"
            or "invalid-space" or "invalid-role" or "invalid-invite" or "invalid-email" or "invalid-member" => 400,
        "email-unavailable" => 503,
        _ => 409,
    };
}
