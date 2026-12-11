using System.Net;
using System.Security.Claims;
using Chaos.Server.Blobs;
using Chaos.Server.Data;
using Microsoft.Net.Http.Headers;

namespace Chaos.Server.Web;

internal static class WebReadEndpoints
{
    /// <summary>The public link of a shared page or note: no sign-in, the secret in the path is the only credential.</summary>
    public static IEndpointRouteBuilder MapPublicShares(this IEndpointRouteBuilder app)
    {
        app.MapGet("/v1/public/{kind}/{stream:guid}/{id:guid}/{secret}", async (string kind, Guid stream, Guid id, string secret, HttpContext http,
            WebReadModel model, CancellationToken ct) =>
        {
            http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            return await model.PublicItemAsync(kind, stream, id, secret, ct) is { } item ? Results.Ok(item) : Results.NotFound();
        });
        // The same link as a page a chat app can unfurl: title and description in the HTML, then on to the web app.
        app.MapGet("/share/{kind}/{stream:guid}/{id:guid}/{secret}", async (string kind, Guid stream, Guid id, string secret, HttpContext http,
            WebReadModel model, CancellationToken ct) =>
        {
            http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
            return await model.PublicItemAsync(kind, stream, id, secret, ct) is { } item
                ? Results.Content(PublicSharePreview.Html(item, kind, stream.ToString("D"), id.ToString("D"), WebUtility.UrlEncode(secret),
                    $"{http.Request.Scheme}://{http.Request.Host}"), "text/html; charset=utf-8")
                : Results.NotFound();
        });
        return app;
    }

    public static RouteGroupBuilder MapWebReads(this RouteGroupBuilder web)
    {
        web.MapGet("/today", Today);
        web.MapGet("/calendar", Calendar);
        web.MapGet("/week", async (ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
                ? Results.Ok(await model.WeekAsync(scope, ct)) : Results.Unauthorized());
        web.MapGet("/assigned", async (ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
                ? Results.Ok(new WebAssigned((await model.StandardViewAsync(scope, WebStandardView.AssignedToMe, 0, ct, int.MaxValue)).Tasks)) : Results.Unauthorized());
        web.MapGet("/standard-views/{name}", async (string name, int? offset, ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is not { } scope ? Results.Unauthorized()
                : WebReadModel.StandardView(name) is { } view ? Results.Ok(await model.StandardViewAsync(scope, view, offset ?? 0, ct))
                : Results.NotFound());
        web.MapGet("/appearance", Appearance);
        web.MapGet("/lists", Lists);
        web.MapGet("/views", async (ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
                ? Results.Ok(await model.SavedViewsAsync(scope, ct)) : Results.Unauthorized());
        web.MapGet("/views/{id:guid}", async (Guid id, int? offset, ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
                ? SavedViewResult(await model.RunSavedViewAsync(scope, id, offset ?? 0, ct)) : Results.Unauthorized());
        web.MapGet("/pad", Pad);
        web.MapGet("/pad/{id:guid}", async (Guid id, ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
                ? await model.PadItemAsync(scope, id, ct) is { } item ? Results.Ok(item) : Results.NotFound()
                : Results.Unauthorized());
        web.MapGet("/pages", Pages);
        web.MapGet("/pages/{id:guid}", async (Guid id, ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
                ? await model.PageAsync(scope, id, ct) is { } page ? Results.Ok(page) : Results.NotFound()
                : Results.Unauthorized());
        web.MapGet("/attachments/{id:guid}", Attachment);
        web.MapGet("/search", Search);
        web.MapGet("/lists/{id:guid}/tasks", ListTasks);
        web.MapGet("/tasks/{id:guid}", TaskDetail);
        return web;
    }

    private static async Task<IResult> Appearance(ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
        await model.AccountAsync(WebCallers.From(user).AccountId, ct) is { } account
            ? Results.Ok(await model.AppearanceAsync(account, ct))
            : Results.Unauthorized();

    private static async Task<IResult> Today(ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
        await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
            ? Results.Ok(await model.TodayAsync(scope, ct))
            : Results.Unauthorized();

    private static async Task<IResult> Calendar(DateOnly? start, Guid? space, ClaimsPrincipal user, WebReadModel model, CancellationToken ct)
    {
        var scope = await model.ScopeAsync(WebCallers.From(user).AccountId, ct);
        if (scope is null) return Results.Unauthorized();
        if (space is { } id && id != scope.Account.PersonalSpaceId && scope.Space(id) is null) return Results.NotFound();
        if (start is { } date && (date < WebReadModel.FirstCalendarStart || date > WebReadModel.LastCalendarStart))
            return Results.BadRequest(new { Detail = "The 14-day range falls outside the supported calendar dates." });
        return Results.Ok(await model.CalendarAsync(scope, start, space, ct));
    }

    private static async Task<IResult> Lists(ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
        await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
            ? Results.Ok(await model.ListsAsync(scope, ct))
            : Results.Unauthorized();

    private static IResult SavedViewResult(SavedViewRun run) =>
        run.Page is { } page ? Results.Ok(page)
        : run.NotFound ? Results.NotFound()
        : Results.Problem("This view needs to be updated on desktop.", statusCode: StatusCodes.Status422UnprocessableEntity,
            type: "urn:chaos:web:saved-view-definition");

    private static async Task<IResult> Pad(ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
        await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
            ? Results.Ok(await model.PadAsync(scope, ct)) : Results.Unauthorized();

    /// <summary>Files from readable content. Safe raster images display inline and other files download.</summary>
    private static async Task<IResult> Attachment(Guid id, HttpContext http, ClaimsPrincipal user, WebReadModel model, BlobService blobs, CancellationToken ct)
    {
        if (await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is not { } scope)
        {
            return Results.Unauthorized();
        }

        // The blob is looked up the way the service's own download does: in the caller's account, or in the space stream
        // through the server-recorded attachment custody (PLAN3 Q3, Q6).
        if (await model.AttachmentAsync(scope, id, ct) is not { } attachment)
        {
            return Results.NotFound();
        }

        var blob = attachment.StreamId == scope.AccountId
            ? await blobs.FindAsync(scope.AccountId, attachment.Sha256, ct)
            : await blobs.FindReadableInStreamAsync(scope.AccountId, attachment.StreamId, attachment.Sha256, ct);
        if (blob is not { State: BlobStates.Clean }) return Results.NotFound();
        var disposition = new ContentDispositionHeaderValue(attachment.Inline ? "inline" : "attachment");
        disposition.SetHttpFileName(attachment.FileName);
        // Byte ranges let a browser play and seek audio and video (Safari will not play a file it cannot request in ranges).
        var range = ByteRanges.Parse(http.Request.Headers.Range.ToString(), blob.ByteSize);
        if (range is { Satisfiable: false })
        {
            http.Response.Headers.ContentRange = $"bytes */{blob.ByteSize}";
            return Results.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
        }

        return new BlobDownloadResult(blobs, blob, range?.Start ?? 0, range?.End ?? Math.Max(blob.ByteSize - 1, 0), range is not null,
            attachment.MediaType, disposition.ToString());
    }

    private static async Task<IResult> Pages(ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
        await model.ScopeAsync(WebCallers.From(user).AccountId, ct) is { } scope
            ? Results.Ok(await model.PagesAsync(scope, ct)) : Results.Unauthorized();

    private static async Task<IResult> Search(string? q, ClaimsPrincipal user, WebReadModel model, CancellationToken ct)
    {
        var scope = await model.ScopeAsync(WebCallers.From(user).AccountId, ct);
        if (scope is null) return Results.Unauthorized();
        var query = q?.Trim() ?? "";
        if (query.Length > 200) return Results.BadRequest(new { Detail = "Search must be 200 characters or fewer." });
        return Results.Ok(query.Length == 0 ? new WebSearchResult([], false) : await model.SearchAsync(scope, query, ct));
    }

    private static async Task<IResult> ListTasks(Guid id, ClaimsPrincipal user, WebReadModel model, CancellationToken ct)
    {
        var scope = await model.ScopeAsync(WebCallers.From(user).AccountId, ct);
        if (scope is null)
        {
            return Results.Unauthorized();
        }

        return await model.ListAsync(scope, id, ct) is { } list
            ? Results.Ok(new ListTasksResponse(list, await model.TasksInListAsync(scope, id, ct)))
            : Results.NotFound();
    }

    private static async Task<IResult> TaskDetail(Guid id, ClaimsPrincipal user, WebReadModel model, CancellationToken ct)
    {
        var scope = await model.ScopeAsync(WebCallers.From(user).AccountId, ct);
        if (scope is null)
        {
            return Results.Unauthorized();
        }

        return await model.TaskDetailAsync(scope, id, ct) is { } task ? Results.Ok(task) : Results.NotFound();
    }
}
