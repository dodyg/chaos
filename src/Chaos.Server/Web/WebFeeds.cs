using System.Security.Claims;
using Chaos.Application.Abstractions;
using Chaos.Application.Feeds;
using Chaos.Domain.Feeds;
using Chaos.Server.Sync;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Web;


internal static class WebFeedEndpoints
{
    public static RouteGroupBuilder MapWebFeeds(this RouteGroupBuilder web)
    {
        web.MapGet("/feeds", async (ClaimsPrincipal user, WebReadModel model, CancellationToken ct) =>
            Results.Ok(await model.FeedsAsync(WebCallers.From(user).AccountId, ct)));
        web.MapGet("/feeds/{id:guid}/articles", Articles);
        web.MapPost("/feeds/follow", async (ClaimsPrincipal user, WebFollowFeed request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.FollowFeedAsync(WebCallers.From(user), request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/feeds/{id:guid}/unfollow", async (ClaimsPrincipal user, Guid id, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.UnfollowFeedAsync(WebCallers.From(user), id, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        return web;
    }

    private static async Task<IResult> Articles(Guid id, ClaimsPrincipal user, WebReadModel model, WebFeedSource source, CancellationToken ct)
    {
        var url = await model.FeedAddressAsync(WebCallers.From(user).AccountId, id, ct);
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
