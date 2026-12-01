using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Chaos.Application.Feeds;
using NeoAstra.Rpc;

namespace Chaos.Desktop.Services;

/// <summary>A followed feed. Instants are ISO 8601 UTC.</summary>
public sealed record FeedDto(string Id, string Url, string Title, string? SiteUrl, string? LastAttemptUtc, string? LastSuccessUtc, string? LastError);
/// <summary>One article of the river. <c>Html</c> is the publisher's markup; the page sanitizes it.</summary>
public sealed record FeedItemDto(
    string FeedId,
    string ExternalId,
    string FeedTitle,
    string Title,
    string? Link,
    string? Author,
    string PublishedUtc,
    string? Html,
    string? ImageUrl,
    string? EnclosureUrl,
    string? EnclosureType);
public sealed record FeedsListRequest();
/// <summary>How often feeds are fetched, how many articles each feed keeps and after how many days articles expire (0 = never).</summary>
public sealed record FeedSettingsDto(int RefreshMinutes, int MaxItemsPerFeed, int ExpireDays);
public sealed record FeedsListResponse(bool Ok, IReadOnlyList<FeedDto> Feeds, FeedSettingsDto Settings, TaskErrorResponse? Error);
public sealed record FeedItemsRequest(string? Query, int Limit);
public sealed record FeedItemsResponse(bool Ok, IReadOnlyList<FeedItemDto> Items, TaskErrorResponse? Error);
public sealed record FeedSubscribeRequest(string Url);
/// <summary>RefreshError is set when the feed was added but the first fetch failed; the feed still exists.</summary>
public sealed record FeedSubscribeResponse(bool Ok, FeedDto? Feed, string? RefreshError, TaskErrorResponse? Error);
public sealed record FeedUnsubscribeRequest(string FeedId);
public sealed record FeedUnsubscribeManyRequest(IReadOnlyList<string> FeedIds);
public sealed record FeedUnsubscribeManyResponse(bool Ok, int Removed, TaskErrorResponse? Error);
public sealed record FeedOperationResponse(bool Ok, TaskErrorResponse? Error);
/// <summary>A null FeedId refreshes every feed. Without OnlyDue each feed is fetched now.</summary>
public sealed record FeedRefreshRequest(string? FeedId = null, bool OnlyDue = false);
public sealed record FeedRefreshResponse(bool Ok, int NewItems, int Failed, TaskErrorResponse? Error);
public sealed record FeedSetSettingsRequest(int RefreshMinutes, int MaxItemsPerFeed, int ExpireDays);
public sealed record FeedPreviewOpmlRequest(string Xml);
public sealed record OpmlCandidateDto(string Title, string FeedUrl, string? SiteUrl, string? Category, bool AlreadySubscribed);
public sealed record FeedPreviewOpmlResponse(bool Ok, IReadOnlyList<OpmlCandidateDto> Feeds, TaskErrorResponse? Error);
public sealed record FeedImportChoiceDto(string FeedUrl, string? Title);
public sealed record FeedImportOpmlRequest(IReadOnlyList<FeedImportChoiceDto> Feeds);
public sealed record FeedImportOpmlResponse(bool Ok, int Added, int Skipped, int Invalid, TaskErrorResponse? Error);

/// <summary>The RSS reader (river of news): subscriptions, articles, read state, the refresh interval and OPML import. Errors are returned as data.</summary>
[NeoRpcService("feeds", Version = 1)]
public sealed class FeedsRpcService(FeedCommands commands, FeedRefresher refresher)
{
    [NeoRpcMethod("list")]
    public ValueTask<FeedsListResponse> ListAsync(FeedsListRequest request, CancellationToken ct) =>
        Rpc.Run<FeedsListResponse>("feeds.list", async () =>
            new(true, [.. (await commands.ListAsync(ct)).Select(Map)], Map(await commands.GetSettingsAsync(ct)), null),
            error => new(false, [], Map(FeedSettingsRecord.Default), error));

    [NeoRpcMethod("items")]
    public ValueTask<FeedItemsResponse> ItemsAsync(FeedItemsRequest request, CancellationToken ct) =>
        Rpc.Run<FeedItemsResponse>("feeds.items", async () =>
            new(true, [.. (await commands.ItemsAsync(request.Query, request.Limit, ct)).Select(Map)], null),
            error => new(false, [], error));

    [NeoRpcMethod("subscribe")]
    public ValueTask<FeedSubscribeResponse> SubscribeAsync(FeedSubscribeRequest request, CancellationToken ct) =>
        Rpc.Run<FeedSubscribeResponse>("feeds.subscribe", async () =>
        {
            var added = await commands.SubscribeAsync(request.Url, ct);
            var outcome = (await refresher.RefreshAsync(added.Id, ct)).FirstOrDefault();
            var current = (await commands.ListAsync(ct)).FirstOrDefault(item => item.Id == added.Id) ?? added;
            return new(true, Map(current), outcome is { Ok: false } ? outcome.Error : null, null);
        },
            error => new(false, null, null, error));

    [NeoRpcMethod("unsubscribe")]
    public ValueTask<FeedOperationResponse> UnsubscribeAsync(FeedUnsubscribeRequest request, CancellationToken ct) =>
        Rpc.Run<FeedOperationResponse>("feeds.unsubscribe", async () =>
        {
            await commands.UnsubscribeAsync(request.FeedId, ct);
            return new(true, null);
        },
            error => new(false, error));

    [NeoRpcMethod("unsubscribeMany")]
    public ValueTask<FeedUnsubscribeManyResponse> UnsubscribeManyAsync(FeedUnsubscribeManyRequest request, CancellationToken ct) =>
        Rpc.Run<FeedUnsubscribeManyResponse>("feeds.unsubscribeMany", async () => new(true, await commands.UnsubscribeManyAsync(request.FeedIds, ct), null),
            error => new(false, 0, error));

    [NeoRpcMethod("refresh")]
    public ValueTask<FeedRefreshResponse> RefreshAsync(FeedRefreshRequest request, CancellationToken ct) =>
        Rpc.Run<FeedRefreshResponse>("feeds.refresh", async () =>
        {
            var results = await refresher.RefreshAsync(string.IsNullOrWhiteSpace(request.FeedId) ? null : request.FeedId, ct, request.OnlyDue);
            return new(true, results.Sum(item => item.NewItems), results.Count(item => !item.Ok), null);
        },
            error => new(false, 0, 0, error));

    [NeoRpcMethod("setSettings")]
    public ValueTask<FeedOperationResponse> SetSettingsAsync(FeedSetSettingsRequest request, CancellationToken ct) =>
        Rpc.Run<FeedOperationResponse>("feeds.setSettings", async () =>
        {
            await commands.SetSettingsAsync(new FeedSettingsRecord(request.RefreshMinutes, request.MaxItemsPerFeed, request.ExpireDays), ct);
            return new(true, null);
        },
            error => new(false, error));

    [NeoRpcMethod("previewOpml")]
    public ValueTask<FeedPreviewOpmlResponse> PreviewOpmlAsync(FeedPreviewOpmlRequest request, CancellationToken ct) =>
        Rpc.Run<FeedPreviewOpmlResponse>("feeds.previewOpml", async () =>
            new(true, [.. (await commands.PreviewOpmlAsync(request.Xml, ct)).Select(item => new OpmlCandidateDto(item.Title, item.FeedUrl, item.SiteUrl, item.Category, item.AlreadySubscribed))], null),
            error => new(false, [], error));

    /// <summary>Subscribes to the chosen feeds and returns at once; they are fetched in the background so a long list does not make the person wait.</summary>
    [NeoRpcMethod("importOpml")]
    public ValueTask<FeedImportOpmlResponse> ImportOpmlAsync(FeedImportOpmlRequest request, CancellationToken ct) =>
        Rpc.Run<FeedImportOpmlResponse>("feeds.importOpml", async () =>
        {
            var result = await commands.ImportAsync([.. request.Feeds.Select(item => new ImportChoice(item.FeedUrl, item.Title))], ct);
            if (result.Added.Count > 0)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await refresher.RefreshAsync(onlyDue: true);
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        System.Diagnostics.Trace.TraceWarning("Feed refresh after import failed: " + error.GetType().Name);
                    }
                }, CancellationToken.None);
            }

            return new(true, result.Added.Count, result.Skipped, result.Invalid, null);
        },
            error => new(false, 0, 0, 0, error));

    private static FeedSettingsDto Map(FeedSettingsRecord settings) => new(settings.RefreshMinutes, settings.MaxItemsPerFeed, settings.ExpireDays);

    private static FeedDto Map(FeedRecord feed) => new(feed.Id, feed.Url, feed.Title, feed.SiteUrl,
        feed.LastAttemptUtc is { } attempt ? StorageFormats.Instant(attempt) : null,
        feed.LastSuccessUtc is { } success ? StorageFormats.Instant(success) : null, feed.LastError);

    private static FeedItemDto Map(FeedItemWithFeed row) => new(row.Item.FeedId, row.Item.ExternalId, row.FeedTitle, row.Item.Title, row.Item.Link, row.Item.Author,
        StorageFormats.Instant(row.Item.PublishedUtc), row.Item.Html, row.Item.ImageUrl, row.Item.EnclosureUrl, row.Item.EnclosureType);
}
