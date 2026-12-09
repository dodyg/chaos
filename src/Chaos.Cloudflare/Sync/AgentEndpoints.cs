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
[JsonSerializable(typeof(AgentDto))]
[JsonSerializable(typeof(IReadOnlyList<AgentDto>))]
[JsonSerializable(typeof(IReadOnlyList<SpaceAgentDto>))]
[JsonSerializable(typeof(RevertAgentDto))]
[JsonSerializable(typeof(ClaimDto))]
internal partial class AgentJsonContext : JsonSerializerContext;

/// <summary>
/// <c>/v2/agents…</c>, Members → Add agent, and the claim endpoints people use from the UI (CF13, PLAN3 12.3, 12.4). An agent itself never calls
/// these: it reaches the service through its tools. Over Core's <c>AgentService</c> and the D1 unit of work shared with the space service.
/// </summary>
internal static class AgentEndpoints
{
    private static readonly TimeProvider Clock = TimeProvider.System;

    public static CfRouter Map(CfRouter router) => router
        .Post("/v2/agents", ctx => Run<CreateAgentRequest, AgentDto>(ctx, ServerJsonContext.Default.CreateAgentRequest, AgentJsonContext.Default.AgentDto,
            (service, who, body) => service.CreateAsync(who.AccountId, who.DeviceId, body, default)))
        .Get("/v2/agents", ctx => Run(ctx, AgentJsonContext.Default.IReadOnlyListAgentDto, (service, who) => service.ListAsync(who.AccountId, default)))
        .Any("/v2/agents/:agentId", Agent)
        .Post("/v2/agents/:agentId/revert", ctx => Run<RevertAgentRequest, RevertAgentDto>(ctx, ServerJsonContext.Default.RevertAgentRequest, AgentJsonContext.Default.RevertAgentDto,
            (service, who, body) => service.RevertAsync(who.AccountId, who.DeviceId, Id(ctx, "agentId"), body, default)))
        .Get("/v2/spaces/:spaceId/agents", ctx => Run(ctx, AgentJsonContext.Default.IReadOnlyListSpaceAgentDto, (service, who) => service.SpaceAgentsAsync(who.AccountId, Id(ctx, "spaceId"), default)))
        .Post("/v2/spaces/:spaceId/agents", ctx => Run<AddAgentRequest, MemberDto>(ctx, ServerJsonContext.Default.AddAgentRequest, SpaceJsonContext.Default.MemberDto,
            (service, who, body) => service.AddToSpaceAsync(who.AccountId, who.DeviceId, Id(ctx, "spaceId"), body, default)))
        .Post("/v2/spaces/:spaceId/agents/:agentId/pause", ctx => Run<PauseAgentRequest, AgentDto>(ctx, ServerJsonContext.Default.PauseAgentRequest, AgentJsonContext.Default.AgentDto,
            (service, who, body) => service.SetPausedAsync(who.AccountId, who.DeviceId, Id(ctx, "agentId"), body.Paused, Id(ctx, "spaceId"), default)))
        .Post("/v2/tasks/:taskId/claim", ctx => Claim(ctx, ClaimAction.Claim))
        .Post("/v2/tasks/:taskId/release", ctx => Claim(ctx, ClaimAction.Release))
        .Post("/v2/tasks/:taskId/takeover", ctx => Claim(ctx, ClaimAction.TakeOver))
        .Post("/v2/tasks/:taskId/heartbeat", ctx => Claim(ctx, ClaimAction.Heartbeat));

    /// <summary>The service over a unit of work of its own. The tools and the space service build theirs and share the unit.</summary>
    public static AgentService Service(CfEnv env, CfD1Database db) => Service(env, db, new D1SpaceUnit(db), null, new HubNotifier(env, db));

    public static AgentService Service(CfEnv env, CfD1Database db, D1SpaceUnit unit, ServerChangeWriter? changes, HubNotifier notifier) =>
        new(new D1AgentStore(unit), Clock, changes ?? new ServerChangeWriter(unit, Clock, SyncPushEndpoints.Kinds), WebReadEndpoints.Memberships, notifier,
            new SharingOptions { PublicBaseUrl = env.TryGetVar("CHAOS_PUBLIC_BASE_URL") });

    private static Guid Id(CfRouteContext ctx, string name) => Guid.TryParse(ctx.GetRequiredParam(name), out var id) ? id : Guid.Empty;

    private static Task<CfResponse> Run<T>(CfRouteContext ctx, JsonTypeInfo<T> type, Func<AgentService, ApiEndpoints.Caller, Task<SpaceOperation<T>>> call) =>
        SpaceEndpoints.V2(ctx, async (who, db) => Respond(await call(Service(ctx.Env, db), who), type));

    private static Task<CfResponse> Run<TBody, T>(CfRouteContext ctx, JsonTypeInfo<TBody> bodyType, JsonTypeInfo<T> type, Func<AgentService, ApiEndpoints.Caller, TBody, Task<SpaceOperation<T>>> call)
        where TBody : class =>
        SpaceEndpoints.V2(ctx, async (who, db) =>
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

    private static Task<CfResponse> Agent(CfRouteContext ctx) => ctx.Request.Method switch
    {
        "PATCH" => Run<UpdateAgentRequest, AgentDto>(ctx, ServerJsonContext.Default.UpdateAgentRequest, AgentJsonContext.Default.AgentDto,
            (service, who, body) => service.UpdateAsync(who.AccountId, who.DeviceId, Id(ctx, "agentId"), body, default)),
        "DELETE" => Run(ctx, SpaceJsonContext.Default.Boolean, (service, who) => service.RemoveAsync(who.AccountId, who.DeviceId, Id(ctx, "agentId"), default)),
        _ => Task.FromResult(CfResponse.Text("", 405)),
    };

    private static Task<CfResponse> Claim(CfRouteContext ctx, ClaimAction action) =>
        Run(ctx, AgentJsonContext.Default.ClaimDto, (service, who) => service.PersonClaimAsync(who.AccountId, Id(ctx, "taskId").ToString("D"), action, default));

    private static CfResponse Respond<T>(SpaceOperation<T> operation, JsonTypeInfo<T> type) =>
        operation.Succeeded ? CfResponse.Json(operation.Value!, type)
            : ProblemResults.Problem(StatusFor(operation.Error!), operation.Detail ?? "The request was refused.", operation.Error);

    private static int StatusFor(string code) => code switch
    {
        SyncRejection.NotMember or SyncRejection.Forbidden or AgentToolStatus.Forbidden or AgentToolStatus.Paused or "agents-disabled" or AgentToolStatus.NotClaimant => 403,
        SyncRejection.RateLimited or AgentToolStatus.RateLimited => 429,
        AgentToolStatus.AlreadyClaimed or SyncRejection.Invalid or "agent-limit" or "agent-already-member" => 409,
        "agent-not-found" or "container-not-found" or AgentToolStatus.NotFound or "task-not-found" or "space-unavailable" => 404,
        _ => 400,
    };
}
