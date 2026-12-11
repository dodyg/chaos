using System.Text.Json;
using System.Text.Json.Serialization;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Server;
using Chaos.Server.Blobs;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Server.Web;
using SharpFlare;

namespace Chaos.Cloudflare.Web;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(IReadOnlyList<WebNote>))]
[JsonSerializable(typeof(IReadOnlyList<WebPage>))]
[JsonSerializable(typeof(IReadOnlyList<WebSavedView>))]
[JsonSerializable(typeof(IReadOnlyList<WebFeed>))]
[JsonSerializable(typeof(DetailBody))]
[JsonSerializable(typeof(CachedFeedArticles))]
[JsonSerializable(typeof(WebPublicShare))]
internal partial class WebReadJsonContext : JsonSerializerContext;

/// <summary>The <c>{ "detail": ... }</c> body of a 400 from the read routes.</summary>
internal sealed record DetailBody(string Detail);

/// <summary>
/// The GET routes of <c>/v1/web</c> (what the PWA reads), over Core's <c>WebReadModel</c> and the D1 read store. Each takes the web
/// session check first (401, 409 on a changed device), then the account's read scope, as <c>WebReadEndpoints</c> in Chaos.Server does.
/// </summary>
internal static class WebReadEndpoints
{
    internal static readonly SpaceMembershipCache Memberships = new();
    private static readonly TimeProvider Clock = TimeProvider.System;

    public static CfRouter Map(CfRouter router) => router
        // Public links: no session, no cookie. The secret in the path is the only credential.
        .Get("/v1/public/:kind/:stream/:id/:secret", PublicItem)
        .Get("/share/:kind/:stream/:id/:secret", PublicSharePage)
        .Get("/v1/web/today", ctx => Scoped(ctx, async (model, scope) => Ok(await model.TodayAsync(scope, default), ServerJsonContext.Default.WebToday)))
        .Get("/v1/web/calendar", ctx => Scoped(ctx, (model, scope) => Calendar(ctx, model, scope)))
        .Get("/v1/web/week", ctx => Scoped(ctx, async (model, scope) => Ok(await model.WeekAsync(scope, default), ServerJsonContext.Default.WebWeek)))
        .Get("/v1/web/assigned", ctx => Scoped(ctx, async (model, scope) =>
            Ok(new WebAssigned((await model.StandardViewAsync(scope, WebStandardView.AssignedToMe, 0, default, int.MaxValue)).Tasks), ServerJsonContext.Default.WebAssigned)))
        .Get("/v1/web/standard-views/:name", ctx => Scoped(ctx, async (model, scope) =>
            WebReadModel.StandardView(ctx.GetRequiredParam("name")) is { } view && Offset(ctx) is { } offset
                ? Ok(await model.StandardViewAsync(scope, view, offset, default), ServerJsonContext.Default.WebStandardViewPage)
                : NotFound))
        .Get("/v1/web/appearance", ctx => Scoped(ctx, async (model, scope) => Ok(await model.AppearanceAsync(scope.Account, default), ServerJsonContext.Default.WebAppearance)))
        .Get("/v1/web/feeds", ctx => Scoped(ctx, async (model, scope) => Ok(await model.FeedsAsync(scope.AccountId, default), WebReadJsonContext.Default.IReadOnlyListWebFeed)))
        .Get("/v1/web/feeds/:id/articles", ctx => Scoped(ctx, (model, scope) => FeedArticles(ctx, model, scope)))
        .Get("/v1/web/lists", ctx => Scoped(ctx, async (model, scope) => Ok(await model.ListsAsync(scope, default), ServerJsonContext.Default.WebLists)))
        .Get("/v1/web/views", ctx => Scoped(ctx, async (model, scope) => Ok(await model.SavedViewsAsync(scope, default), WebReadJsonContext.Default.IReadOnlyListWebSavedView)))
        .Get("/v1/web/views/:id", ctx => Scoped(ctx, async (model, scope) =>
        {
            if (!Id(ctx, out var id) || Offset(ctx) is not { } offset)
            {
                return NotFound;
            }

            var run = await model.RunSavedViewAsync(scope, id, offset, default);
            return run.Page is { } page ? Ok(page, ServerJsonContext.Default.WebSavedViewPage)
                : run.NotFound ? NotFound
                : ProblemResults.Problem(422, "This view needs to be updated on desktop.", type: "urn:chaos:web:saved-view-definition");
        }))
        .Get("/v1/web/pad", ctx => Scoped(ctx, async (model, scope) => Ok(await model.PadAsync(scope, default), WebReadJsonContext.Default.IReadOnlyListWebNote)))
        .Get("/v1/web/pad/:id", ctx => Scoped(ctx, async (model, scope) =>
            Id(ctx, out var id) && await model.PadItemAsync(scope, id, default) is { } item ? Ok(item, ServerJsonContext.Default.WebNote) : NotFound))
        .Get("/v1/web/pages", ctx => Scoped(ctx, async (model, scope) => Ok(await model.PagesAsync(scope, default), WebReadJsonContext.Default.IReadOnlyListWebPage)))
        .Get("/v1/web/pages/:id", ctx => Scoped(ctx, async (model, scope) =>
            Id(ctx, out var id) && await model.PageAsync(scope, id, default) is { } page ? Ok(page, ServerJsonContext.Default.WebPage) : NotFound))
        // Files come from blob storage (CF12); until then every ID is unknown, which is the answer for one that is not readable.
        .Get("/v1/web/attachments/:id", ctx => Scoped(ctx, (model, scope) => Attachment(ctx, model, scope)))
        .Get("/v1/web/search", ctx => Scoped(ctx, async (model, scope) =>
        {
            var query = ctx.Request.Query.GetValueOrDefault("q")?.Trim() ?? "";
            return query.Length > 200 ? Bad("Search must be 200 characters or fewer.")
                : Ok(query.Length == 0 ? new WebSearchResult([], false) : await model.SearchAsync(scope, query, default), ServerJsonContext.Default.WebSearchResult);
        }))
        .Get("/v1/web/lists/:id/tasks", ctx => Scoped(ctx, async (model, scope) =>
            Id(ctx, out var id) && await model.ListAsync(scope, id, default) is { } list
                ? Ok(new ListTasksResponse(list, await model.TasksInListAsync(scope, id, default)), ServerJsonContext.Default.ListTasksResponse)
                : NotFound))
        .Get("/v1/web/tasks/:id", ctx => Scoped(ctx, async (model, scope) =>
            Id(ctx, out var id) && await model.TaskDetailAsync(scope, id, default) is { } task ? Ok(task, ServerJsonContext.Default.WebTask) : NotFound));

    private static CfResponse NotFound => CfResponse.Text("", 404);

    private static async Task<CfResponse> PublicItem(CfRouteContext ctx)
    {
        if (!Guid.TryParse(ctx.GetRequiredParam("stream"), out var stream) || !Guid.TryParse(ctx.GetRequiredParam("id"), out var id))
        {
            return NotFound;
        }

        var model = new WebReadModel(new D1WebReadStore(ctx.Env.GetD1("DB")), Memberships, Clock);
        var kind = ctx.GetRequiredParam("kind");
        return await PublicItemCache.GetAsync(ctx.Env, kind, stream, id, ctx.GetRequiredParam("secret"), () => model.PublicShareAsync(kind, stream, id, default)) is { } item
            ? Ok(item, ServerJsonContext.Default.WebPublicItem).WithHeader("x-robots-tag", "noindex, nofollow")
            : NotFound;
    }

    /// <summary>The public link as HTML a chat app can unfurl (title and description), which then sends a browser on to the web app.</summary>
    private static async Task<CfResponse> PublicSharePage(CfRouteContext ctx)
    {
        if (!Guid.TryParse(ctx.GetRequiredParam("stream"), out var stream) || !Guid.TryParse(ctx.GetRequiredParam("id"), out var id))
        {
            return NotFound;
        }

        var kind = ctx.GetRequiredParam("kind");
        var secret = ctx.GetRequiredParam("secret");
        var model = new WebReadModel(new D1WebReadStore(ctx.Env.GetD1("DB")), Memberships, Clock);
        if (await PublicItemCache.GetAsync(ctx.Env, kind, stream, id, secret, () => model.PublicShareAsync(kind, stream, id, default)) is not { } item)
        {
            return NotFound;
        }

        var origin = new Uri(ctx.Request.Url).GetLeftPart(UriPartial.Authority);
        return CfResponse.Text(PublicSharePreview.Html(item, kind, stream.ToString("D"), id.ToString("D"), Uri.EscapeDataString(secret), origin), 200)
            .WithHeader("content-type", "text/html; charset=utf-8")
            .WithHeader("x-robots-tag", "noindex, nofollow");
    }

    private static CfResponse Ok<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => CfResponse.Json(value, type);

    private static CfResponse Bad(string detail) => CfResponse.Json(new DetailBody(detail), WebReadJsonContext.Default.DetailBody, 400);

    private static bool Id(CfRouteContext ctx, out Guid id) => Guid.TryParse(ctx.GetRequiredParam("id"), out id);

    /// <summary>The <c>offset</c> query value (default 0), or null when it is not a number.</summary>
    private static int? Offset(CfRouteContext ctx) =>
        ctx.Request.Query.GetValueOrDefault("offset") is not { Length: > 0 } text ? 0 : int.TryParse(text, out var offset) ? offset : null;

    /// <summary>Lists the feed's newest articles from the KV cache, asking the publisher (with <c>fetch</c>) only when nothing is cached or <c>?refresh=1</c> is sent. Same parser (Rocket.Syndication) and address rules as Chaos.Server.</summary>
    private static async Task<CfResponse> FeedArticles(CfRouteContext ctx, WebReadModel model, ReadScope scope)
    {
        if (!Id(ctx, out var id) || await model.FeedAddressAsync(scope.AccountId, id, default) is not { } url)
        {
            return NotFound;
        }

        try
        {
            var articles = await FeedArticleCache.GetAsync(ctx, url, refresh: ctx.Request.Query.GetValueOrDefault("refresh") == "1");
            return Ok(new WebFeedArticles(articles), ServerJsonContext.Default.WebFeedArticles);
        }
        catch (FeedProblemException error)
        {
            return ProblemResults.Problem(422, error.Message);
        }
        catch (WebFeedFormatException error)
        {
            return ProblemResults.Problem(422, error.Message);
        }
    }

    private static async Task<CfResponse> Scoped(CfRouteContext ctx, Func<WebReadModel, ReadScope, Task<CfResponse>> handler)
    {
        var (caller, refusal) = await WebSessions.RequireAsync(ctx, Clock, write: false);
        if (caller is null)
        {
            return refusal!;
        }

        var model = new WebReadModel(new D1WebReadStore(ctx.Env.GetD1("DB")), Memberships, Clock);
        if (await model.ScopeAsync(caller.AccountId, default) is not { } scope)
        {
            return CfResponse.Text("", 401);
        }

        return WebSessions.Finish(await handler(model, scope), caller);
    }

    /// <summary>Files from readable content. Safe raster images display inline and other files download.</summary>
    private static async Task<CfResponse> Attachment(CfRouteContext ctx, WebReadModel model, ReadScope scope)
    {
        if (!Guid.TryParse(ctx.GetRequiredParam("id"), out var id) || await model.AttachmentAsync(scope, id, default) is not { } attachment)
        {
            return NotFound;
        }

        var blobs = Blobs.BlobEndpoints.Service(ctx.Env, ctx.Env.GetD1("DB"));
        var blob = attachment.StreamId == scope.AccountId
            ? await blobs.FindAsync(scope.AccountId, attachment.Sha256, default)
            : await blobs.FindReadableInStreamAsync(scope.AccountId, attachment.StreamId, attachment.Sha256, default);
        if (blob is not { State: BlobStates.Clean })
        {
            return NotFound;
        }

        var ascii = new string([.. attachment.FileName.Select(c => c is >= ' ' and < (char)127 and not '"' and not (char)92 ? c : '_')]);
        var disposition = $"{(attachment.Inline ? "inline" : "attachment")}; filename=\"{ascii}\"" + (ascii == attachment.FileName ? "" : "; filename*=UTF-8''" + Uri.EscapeDataString(attachment.FileName));
        return Blobs.BlobEndpoints.Serve(ctx.Request.Headers["Range"], blobs, blob, attachment.MediaType, disposition);
    }

    private static async Task<CfResponse> Calendar(CfRouteContext ctx, WebReadModel model, ReadScope scope)
    {
        var startText = ctx.Request.Query.GetValueOrDefault("start");
        var spaceText = ctx.Request.Query.GetValueOrDefault("space");
        DateOnly? start = null;
        Guid? space = null;
        if (!string.IsNullOrEmpty(startText))
        {
            if (!DateOnly.TryParseExact(startText, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed))
            {
                return ProblemResults.Problem(400, null);
            }

            start = parsed;
        }

        if (!string.IsNullOrEmpty(spaceText))
        {
            if (!Guid.TryParse(spaceText, out var id))
            {
                return ProblemResults.Problem(400, null);
            }

            space = id;
        }

        if (space is { } known && known != scope.Account.PersonalSpaceId && scope.Space(known) is null)
        {
            return NotFound;
        }

        if (start is { } date && (date < WebReadModel.FirstCalendarStart || date > WebReadModel.LastCalendarStart))
        {
            return Bad("The 14-day range falls outside the supported calendar dates.");
        }

        return Ok(await model.CalendarAsync(scope, start, space, default), ServerJsonContext.Default.WebCalendar);
    }
}
