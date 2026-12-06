using System.Security.Claims;
using Chaos.Application.Abstractions;
using Chaos.Application.Feeds;
using Chaos.Domain.Feeds;
using Chaos.Server.Sync;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Web;

internal sealed record WebFeed(Guid Id, string Title, string Url);
internal sealed record WebFeedArticles(IReadOnlyList<WebFeedArticle> Articles);
internal sealed record WebFollowFeed(string? Url);

internal sealed partial class WebReadModel
{
    public async Task<IReadOnlyList<WebFeed>> FeedsAsync(Guid accountId, CancellationToken ct) =>
        [.. (await Rows(accountId, "feed_subscription").ToListAsync(ct))
            .Select(row => Feed(row.EntityKey, new WebEntity(row))).OfType<WebFeed>()
            .OrderBy(feed => feed.Title, StringComparer.OrdinalIgnoreCase).ThenBy(feed => feed.Id)];

    public async Task<Uri?> FeedAddressAsync(Guid accountId, Guid id, CancellationToken ct)
    {
        var key = id.ToString("D");
        var entity = await FeedSubscriptionAsync(accountId, key, ct);
        return entity is not null && Feed(key, entity) is { } feed && Uri.TryCreate(feed.Url, UriKind.Absolute, out var uri) ? uri : null;
    }

    internal async Task<WebEntity?> FeedSubscriptionAsync(Guid accountId, string key, CancellationToken ct)
    {
        var row = await Rows(accountId, "feed_subscription").SingleOrDefaultAsync(row => row.EntityKey == key, ct);
        return row is null ? null : new WebEntity(row);
    }

    private static WebFeed? Feed(string key, WebEntity entity) => !entity.IsDeleted && Guid.TryParse(key, out var id)
        && entity.Text("create", "Url") is { Length: > 0 } url ? new(id, entity.Text("title", "Title") ?? "Feed", url) : null;
}

internal sealed partial class WebTaskWrites
{
    public Task<IResult> FollowFeedAsync(WebCaller caller, WebFollowFeed request, CancellationToken ct)
    {
        if (FeedCommands.NormalizeUrl(request.Url) is not { } uri || !WebFeedSource.IsFeedAddress(uri))
            return Task.FromResult<IResult>(Results.Problem("Enter an HTTP or HTTPS feed URL using the default port and no credentials.", statusCode: 400));

        var url = uri.AbsoluteUri;
        var key = FeedSubscription.Key(url);
        return PushAsync(caller, null, async (scope, token) =>
        {
            var existing = await read.FeedSubscriptionAsync(scope.AccountId, key, token);
            if (existing is { IsDeleted: false }) return new([]);

            var hlc = await changes.NextHlcAsync(scope.AccountId, "feed_subscription", key, token);
            var groups = new Dictionary<string, SyncGroupState> { ["deleted"] = Group(hlc, ("DeletedAtUtc", null)) };
            if (existing is null)
            {
                groups["create"] = Group(hlc, ("Url", url), ("CreatedAtUtc", Instant(time.GetUtcNow())));
                groups["title"] = Group(hlc, ("Title", uri.Host[..Math.Min(uri.Host.Length, 200)]));
            }
            return new([Upsert("feed_subscription", key, groups)]);
        }, ct);
    }

    public Task<IResult> UnfollowFeedAsync(WebCaller caller, Guid id, CancellationToken ct) =>
        PushAsync(caller, null, async (scope, token) =>
        {
            var key = id.ToString("D");
            var existing = await read.FeedSubscriptionAsync(scope.AccountId, key, token);
            if (existing is null) return Refuse("not-found");
            if (existing.IsDeleted) return new([]);

            var hlc = await changes.NextHlcAsync(scope.AccountId, "feed_subscription", key, token);
            return new([Upsert("feed_subscription", key, new()
            {
                ["deleted"] = Group(hlc, ("DeletedAtUtc", Instant(time.GetUtcNow()))),
            })]);
        }, ct);
}

internal static class WebFeedEndpoints
{
    public static RouteGroupBuilder MapWebFeeds(this RouteGroupBuilder web)
    {
        web.MapGet("/feeds", async (ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            Results.Ok(await model.FeedsAsync(WebCaller.From(user).AccountId, ct)));
        web.MapGet("/feeds/{id:guid}/articles", Articles);
        web.MapPost("/feeds/follow", (ClaimsPrincipal user, WebFollowFeed request, WebTaskWrites writes, CancellationToken ct) =>
            writes.FollowFeedAsync(WebCaller.From(user), request, ct)).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/feeds/{id:guid}/unfollow", (ClaimsPrincipal user, Guid id, WebTaskWrites writes, CancellationToken ct) =>
            writes.UnfollowFeedAsync(WebCaller.From(user), id, ct)).AddEndpointFilter<WebAntiforgery>();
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
