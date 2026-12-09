using Chaos.Domain.Feeds;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Web;

internal sealed partial class WebTaskWrites
{
    public Task<WriteOutcome> FollowFeedAsync(WebCaller caller, WebFollowFeed request, CancellationToken ct)
    {
        if (WebFeedAddress.Parse(request.Url) is not { } uri)
            return Task.FromResult(WriteOutcome.Problem("Enter an HTTP or HTTPS feed URL using the default port and no credentials.", 400));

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

    public Task<WriteOutcome> UnfollowFeedAsync(WebCaller caller, Guid id, CancellationToken ct) =>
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


/// <summary>The feed addresses the web reader accepts: an absolute http or https URL on the default port, without credentials.</summary>
internal static class WebFeedAddress
{
    public static Uri? Parse(string? text) => Normalize(text) is { } uri && IsFeedAddress(uri) ? uri : null;

    internal static bool IsFeedAddress(Uri uri) => uri.Scheme is "http" or "https" && uri.IsDefaultPort
        && uri.UserInfo.Length == 0 && uri.Host.Length > 0;

    /// <summary>A bare host or path gets https://; only absolute http and https addresses are accepted.</summary>
    internal static Uri? Normalize(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 2000) return null;
        if (!trimmed.Contains("://", StringComparison.Ordinal)) trimmed = "https://" + trimmed;
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.Host) ? uri : null;
    }
}
