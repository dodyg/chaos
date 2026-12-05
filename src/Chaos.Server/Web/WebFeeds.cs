using System.Security.Claims;
using Chaos.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Web;

internal sealed record WebFeed(Guid Id, string Title);
internal sealed record WebFeedArticles(IReadOnlyList<WebFeedArticle> Articles);

internal sealed partial class WebReadModel
{
    public async Task<IReadOnlyList<WebFeed>> FeedsAsync(Guid accountId, CancellationToken ct) =>
        [.. (await Rows(accountId, "feed_subscription").ToListAsync(ct))
            .Select(row => Feed(row.EntityKey, new WebEntity(row))).OfType<WebFeed>()
            .OrderBy(feed => feed.Title, StringComparer.OrdinalIgnoreCase).ThenBy(feed => feed.Id)];

    public async Task<Uri?> FeedAddressAsync(Guid accountId, Guid id, CancellationToken ct)
    {
        var key = id.ToString("D");
        var row = await Rows(accountId, "feed_subscription").SingleOrDefaultAsync(row => row.EntityKey == key, ct);
        if (row is null) return null;
        var entity = new WebEntity(row);
        return Feed(key, entity) is not null && Uri.TryCreate(entity.Text("create", "Url"), UriKind.Absolute, out var uri) ? uri : null;
    }

    private static WebFeed? Feed(string key, WebEntity entity) => !entity.IsDeleted && Guid.TryParse(key, out var id)
        && entity.Text("create", "Url") is { Length: > 0 } ? new(id, entity.Text("title", "Title") ?? "Feed") : null;
}

internal static class WebFeedEndpoints
{
    public static RouteGroupBuilder MapWebFeeds(this RouteGroupBuilder web)
    {
        web.MapGet("/feeds", async (ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            Results.Ok(await model.FeedsAsync(WebCaller.From(user).AccountId, ct)));
        web.MapGet("/feeds/{id:guid}/articles", Articles);
        return web;
    }

    private static async Task<IResult> Articles(Guid id, ClaimsPrincipal user, WebReadModel model, WebFeedSource source, CancellationToken ct)
    {
        var url = await model.FeedAddressAsync(WebCaller.From(user).AccountId, id, ct);
        if (url is null) return Results.NotFound();
        try
        {
            return Results.Ok(new WebFeedArticles(await source.ReadAsync(url, ct)));
        }
        catch (FeedReaderException error)
        {
            return Results.Problem(error.Message, statusCode: StatusCodes.Status422UnprocessableEntity);
        }
    }
}
