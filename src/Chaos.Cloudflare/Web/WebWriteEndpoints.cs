using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Server;
using Chaos.Server.Sync;
using Chaos.Server.Web;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Web;

/// <summary>
/// The PWA's POST routes of <c>/v1/web</c> The Worker checks the session and the antiforgery header,
/// then hands the request to the account's <c>PushDO</c>, so a web write is one of the account's pushes (one at a time, CLOUDFLARE.md 3.4). The object
/// authenticates again, because a stub carries only the original request, and runs Core's <c>WebTaskWrites</c> over the D1 stores.
/// </summary>
internal static class WebWriteEndpoints
{
    private static readonly TimeProvider Clock = TimeProvider.System;

    public static CfRouter Map(CfRouter router) => router
        .Post("/v1/web/tasks", Forward)
        .Post("/v1/web/tasks/:id/edit", Forward)
        .Post("/v1/web/tasks/:id/pin", Forward)
        .Post("/v1/web/today/move", Forward)
        .Post("/v1/web/today/carry", Forward)
        .Post("/v1/web/tasks/:id/reply", Forward)
        .Post("/v1/web/tasks/:id/subtasks", Forward)
        .Post("/v1/web/subtasks/:id/edit", Forward)
        .Post("/v1/web/subtasks/:id/complete", Forward)
        .Post("/v1/web/subtasks/:id/reopen", Forward)
        .Post("/v1/web/tasks/:id/delegations/:delegation/respond", Forward)
        .Post("/v1/web/pad", Forward)
        .Post("/v1/web/pad/media", Forward)
        .Post("/v1/web/pad/:id/edit", Forward)
        .Post("/v1/web/pad/:id/delete", Forward)
        .Post("/v1/web/pad/:id/share", Forward)
        .Post("/v1/web/pages/:id/share", Forward)
        .Post("/v1/web/pages", Forward)
        .Post("/v1/web/pages/:id/move", Forward)
        .Post("/v1/web/pages/:id/delete", Forward)
        .Post("/v1/web/pages/:id/edit", Forward)
        .Post("/v1/web/pages/daily/append", Forward)
        .Post("/v1/web/tasks/:id/complete", Forward)
        .Post("/v1/web/tasks/:id/reopen", Forward)
        .Post("/v1/web/tasks/:id/plan-today", Forward)
        .Post("/v1/web/tasks/:id/add-to-my-day", Forward)
        .Post("/v1/web/tasks/:id/remove-from-my-day", Forward)
        .Post("/v1/web/feeds/follow", Forward)
        .Post("/v1/web/feeds/:id/unfollow", Forward);

    private static async Task<CfResponse> Forward(CfRouteContext ctx)
    {
        var (caller, refusal) = await WebSessions.RequireAsync(ctx, Clock, write: true);
        if (caller is null)
        {
            return refusal!;
        }

        // The answer of a stub has immutable headers, and the session cookie may need renewing, so the answer is copied.
        var inner = await ctx.Env.GetDurableObject("PUSH").GetByName(caller.AccountId.ToString("D")).FetchAsync(ctx.Request);
        var copy = CfResponse.Text(await inner.TextAsync(), inner.Status);
        if (inner.Headers["content-type"] is { } type)
        {
            copy = copy.WithHeader("content-type", type);
        }

        return WebSessions.Finish(copy, caller);
    }

    /// <summary>Inside the account's Durable Object: authenticate, find the write by its path, run it.</summary>
    public static async Task<CfResponse> RunInDurableObjectAsync(CfRequest request, CfEnv env)
    {
        var (caller, refusal) = await WebSessions.RequireAsync(request, env, Clock, write: true);
        if (caller is null)
        {
            return refusal!;
        }

        var db = env.GetD1("DB");
        var store = new D1WebWriteStore(db);
        var hlc = new D1HlcSource(db, Clock);
        var read = new WebReadModel(store, WebReadEndpoints.Memberships, Clock);
        var writes = new WebTaskWrites(store, read, new D1SyncPush(env, db), hlc, Clock, new WebRecurrence(store, read, hlc));
        var who = new Chaos.Server.Web.WebCaller(caller.AccountId, caller.DeviceId);
        var parts = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        try
        {
            var outcome = parts switch
            {
                ["v1", "web", "tasks"] => await Body(request, ServerJsonContext.Default.WebCaptureRequest, body => writes.CaptureAsync(who, body, default)),
                ["v1", "web", "tasks", var id, "edit"] when Guid.TryParse(id, out var task) =>
                    await Body(request, ServerJsonContext.Default.WebEditTaskRequest, body => writes.EditAsync(who, task, body, default)),
                ["v1", "web", "tasks", var id, "pin"] when Guid.TryParse(id, out var pinned) =>
                    await Body(request, ServerJsonContext.Default.WebPinRequest, body => writes.SetPinnedAsync(who, pinned, body, default)),
                ["v1", "web", "today", "move"] => await Body(request, ServerJsonContext.Default.WebMoveDayTaskRequest, body => writes.MoveAsync(who, body, default)),
                ["v1", "web", "today", "carry"] => await Body(request, ServerJsonContext.Default.WebCarryDayRequest, body => writes.CarryAsync(who, body, default)),
                ["v1", "web", "tasks", var id, "reply"] when Guid.TryParse(id, out var task) =>
                    await Body(request, ServerJsonContext.Default.WebTextCapture, body => writes.ReplyAsync(who, task, body, default)),
                ["v1", "web", "tasks", var id, "subtasks"] when Guid.TryParse(id, out var parent) =>
                    await Body(request, ServerJsonContext.Default.WebAddSubtaskRequest, body => writes.AddSubtaskAsync(who, parent, body, default)),
                ["v1", "web", "subtasks", var id, "edit"] when Guid.TryParse(id, out var subtask) =>
                    await Body(request, ServerJsonContext.Default.WebEditSubtaskRequest, body => writes.EditSubtaskAsync(who, subtask, body, default)),
                ["v1", "web", "subtasks", var id, "complete"] when Guid.TryParse(id, out var finished) => await writes.SetSubtaskDoneAsync(who, finished, done: true, default),
                ["v1", "web", "subtasks", var id, "reopen"] when Guid.TryParse(id, out var reopened) => await writes.SetSubtaskDoneAsync(who, reopened, done: false, default),
                ["v1", "web", "tasks", var id, "delegations", var delegation, "respond"] when Guid.TryParse(id, out var task) && Guid.TryParse(delegation, out var link) =>
                    await Body(request, ServerJsonContext.Default.WebDelegationResponse, body => writes.RespondAsync(who, task, link, body, default)),
                ["v1", "web", "pages"] => await Body(request, ServerJsonContext.Default.WebCreatePageRequest, body => writes.CreatePageAsync(who, body, default)),
                ["v1", "web", "pages", var id, "delete"] when Guid.TryParse(id, out var doomed) =>
                    await Body(request, ServerJsonContext.Default.WebDeletePageRequest, body => writes.DeletePageAsync(who, doomed, body, default)),
                ["v1", "web", "pages", var id, "move"] when Guid.TryParse(id, out var moved) =>
                    await Body(request, ServerJsonContext.Default.WebMovePageRequest, body => writes.MovePageAsync(who, moved, body, default)),
                ["v1", "web", "pages", var id, "edit"] when Guid.TryParse(id, out var page) =>
                    await Body(request, ServerJsonContext.Default.WebEditPageRequest, body => writes.EditPageAsync(who, page, body, default)),
                ["v1", "web", "pages", var id, "share"] when Guid.TryParse(id, out var sharedPage) =>
                    await Body(request, ServerJsonContext.Default.WebShareRequest, body => writes.SetPageSharedAsync(who, sharedPage, body, default)),
                ["v1", "web", "pad", var id, "share"] when Guid.TryParse(id, out var sharedNote) =>
                    await Body(request, ServerJsonContext.Default.WebShareRequest, body => writes.SetPadSharedAsync(who, sharedNote, body, default)),
                ["v1", "web", "pad", var id, "delete"] when Guid.TryParse(id, out var removed) =>
                    await Body(request, ServerJsonContext.Default.WebDeletePadRequest, body => writes.DeletePadAsync(who, removed, body, default)),
                ["v1", "web", "pad", var id, "edit"] when Guid.TryParse(id, out var note) =>
                    await Body(request, ServerJsonContext.Default.WebTextCapture, body => writes.EditPadAsync(who, note, body, default)),
                ["v1", "web", "pad", "media"] => await PadMedia(request, env, db, writes, who),
                ["v1", "web", "pad"] => await Body(request, ServerJsonContext.Default.WebTextCapture, body => writes.CaptureTextAsync(who, body, daily: false, default)),
                ["v1", "web", "pages", "daily", "append"] => await Body(request, ServerJsonContext.Default.WebTextCapture, body => writes.CaptureTextAsync(who, body, daily: true, default)),
                ["v1", "web", "feeds", "follow"] => await Body(request, ServerJsonContext.Default.WebFollowFeed, body => writes.FollowFeedAsync(who, body, default)),
                ["v1", "web", "feeds", var id, "unfollow"] when Guid.TryParse(id, out var feed) => await writes.UnfollowFeedAsync(who, feed, default),
                ["v1", "web", "tasks", var id, var action] when Guid.TryParse(id, out var task) && Action(action) is { } kind => await writes.ActAsync(who, task, kind, default),
                _ => WriteOutcome.NotFound,
            };
            return Respond(outcome);
        }
        catch (PushBusyException)
        {
            return ProblemResults.Problem(503, "The stream is busy. Try again.", "busy");
        }
    }

    /// <summary>A photo or voice note: the body is the file and the query carries the rest. The blob goes through Core's BlobService over R2.</summary>
    private static async Task<WriteOutcome> PadMedia(CfRequest request, CfEnv env, CfD1Database db, WebTaskWrites writes, Chaos.Server.Web.WebCaller who)
    {
        var query = request.Query;
        if (!Guid.TryParse(query.GetValueOrDefault("requestId"), out var requestId)) return WriteOutcome.Problem("Send a request ID.", 400);
        if (long.TryParse(request.Headers["Content-Length"], out var announced) && announced > WebTaskWrites.MaxMediaBytes)
            return WriteOutcome.Problem("Choose a photo or recording of up to 10 MB.", 413);

        var media = new WebPadMedia(requestId, query.GetValueOrDefault("name") ?? "", query.GetValueOrDefault("type") ?? "", query.GetValueOrDefault("title"),
            int.TryParse(query.GetValueOrDefault("width"), out var width) ? width : null, int.TryParse(query.GetValueOrDefault("height"), out var height) ? height : null);
        return await writes.CreatePadMediaAsync(who, Blobs.BlobEndpoints.Service(env, db), media, await request.BytesAsync(), default);
    }

    private static WebTaskAction? Action(string route) => route switch
    {
        "complete" => WebTaskAction.Complete,
        "reopen" => WebTaskAction.Reopen,
        "plan-today" => WebTaskAction.PlanToday,
        "add-to-my-day" => WebTaskAction.AddToMyDay,
        "remove-from-my-day" => WebTaskAction.RemoveFromMyDay,
        _ => null,
    };

    private static async Task<WriteOutcome> Body<T>(CfRequest request, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, Func<T, Task<WriteOutcome>> run) where T : class
    {
        T? body;
        try
        {
            body = JsonSerializer.Deserialize(await request.TextAsync(), type);
        }
        catch (JsonException)
        {
            body = null;
        }

        return body is null ? WriteOutcome.Problem("The request body is not valid.", 400) : await run(body);
    }

    private static CfResponse Respond(WriteOutcome outcome) => outcome.Status switch
    {
        200 => CfResponse.Json(outcome.Task, ServerJsonContext.Default.WebTask),
        204 => CfResponse.Text("", 204),
        401 => CfResponse.Text("", 401),
        404 => CfResponse.Text("", 404),
        _ => ProblemResults.Problem(outcome.Status, outcome.Detail),
    };
}
