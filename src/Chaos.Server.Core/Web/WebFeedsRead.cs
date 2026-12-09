namespace Chaos.Server.Web;

internal sealed partial class WebReadModel
{
    public async Task<IReadOnlyList<WebFeed>> FeedsAsync(Guid accountId, CancellationToken ct) =>
        [.. (await store.EntitiesAsync([accountId], "feed_subscription", true, ct))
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
        var row = await store.EntityAsync([accountId], "feed_subscription", key, true, ct);
        return row is null ? null : new WebEntity(row);
    }

    private static WebFeed? Feed(string key, WebEntity entity) => !entity.IsDeleted && Guid.TryParse(key, out var id)
        && entity.Text("create", "Url") is { Length: > 0 } url ? new(id, entity.Text("title", "Title") ?? "Feed", url) : null;
}
