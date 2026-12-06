using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Chaos.Domain.Feeds;
using Microsoft.Data.Sqlite;

namespace Chaos.Infrastructure.Sqlite;

/// <summary>Feed subscriptions and this device's article cache and refresh settings.</summary>
public sealed class SqliteFeedStore(SqliteConnection connection, Chaos.Application.Activity.IActivityRecorder? activity = null) : IFeedStore
{
    private void Note(string key) => activity?.Note("feed", key, Chaos.Application.Activity.ActivityOp.Upsert);

    private SqliteCommand Command(string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    private static FeedRecord ReadFeed(SqliteDataReader r) => new(r.S("Id"), r.S("Url"), r.S("Title"), r.Sn("SiteUrl"), r.I("CreatedAtUtc"),
        r.In("LastAttemptUtc"), r.In("LastSuccessUtc"), r.Sn("LastError"), r.Sn("ETag"), r.Sn("LastModified"));

    public async Task<IReadOnlyList<FeedRecord>> ListFeedsAsync(CancellationToken ct)
    {
        using var command = Command("SELECT * FROM Feeds ORDER BY Title COLLATE NOCASE, Id;");
        using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<FeedRecord>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(ReadFeed(reader));
        }

        return rows;
    }

    public async Task<FeedRecord?> GetFeedAsync(string id, CancellationToken ct)
    {
        using var command = Command("SELECT * FROM Feeds WHERE Id = $id;", ("$id", id));
        using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadFeed(reader) : null;
    }

    public async Task<FeedRecord?> FindByUrlAsync(string url, CancellationToken ct)
    {
        using var command = Command("SELECT * FROM Feeds WHERE Url = $url;", ("$url", url));
        using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadFeed(reader) : null;
    }

    public async Task AddFeedAsync(FeedRecord feed, CancellationToken ct)
    {
        Note(feed.Id);
        using var command = Command("""
            INSERT INTO Feeds (Id, Url, Title, SiteUrl, CreatedAtUtc, LastAttemptUtc, LastSuccessUtc, LastError, ETag, LastModified)
            VALUES ($id, $url, $title, $site, $created, $attempt, $success, $error, $etag, $modified);
            """, ("$id", feed.Id), ("$url", feed.Url), ("$title", feed.Title), ("$site", feed.SiteUrl), ("$created", StorageFormats.Instant(feed.CreatedAtUtc)),
            ("$attempt", StorageFormats.Optional(feed.LastAttemptUtc)), ("$success", StorageFormats.Optional(feed.LastSuccessUtc)),
            ("$error", feed.LastError), ("$etag", feed.ETag), ("$modified", feed.LastModified));
        await command.ExecuteNonQueryAsync(ct);
        using var subscription = Command("""
            INSERT INTO FeedSubscriptions (Id, Url, Title, CreatedAtUtc, DeletedAtUtc) VALUES ($id, $url, $title, $created, NULL)
            ON CONFLICT (Id) DO UPDATE SET Title = excluded.Title, DeletedAtUtc = NULL;
            """, ("$id", FeedSubscription.Key(feed.Url)), ("$url", feed.Url), ("$title", feed.Title), ("$created", StorageFormats.Instant(feed.CreatedAtUtc)));
        await subscription.ExecuteNonQueryAsync(ct);
    }

    public async Task SaveFeedAsync(FeedRecord feed, CancellationToken ct)
    {
        Note(feed.Id);
        using var command = Command("""
            UPDATE Feeds SET Title = $title, SiteUrl = $site, LastAttemptUtc = $attempt, LastSuccessUtc = $success,
                LastError = $error, ETag = $etag, LastModified = $modified WHERE Id = $id;
            """, ("$id", feed.Id), ("$title", feed.Title), ("$site", feed.SiteUrl), ("$attempt", StorageFormats.Optional(feed.LastAttemptUtc)),
            ("$success", StorageFormats.Optional(feed.LastSuccessUtc)), ("$error", feed.LastError), ("$etag", feed.ETag), ("$modified", feed.LastModified));
        await command.ExecuteNonQueryAsync(ct);
        using var subscription = Command("UPDATE FeedSubscriptions SET Title = $title WHERE Url = $url AND DeletedAtUtc IS NULL AND Title <> $title;",
            ("$title", feed.Title), ("$url", feed.Url));
        await subscription.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteFeedAsync(string id, CancellationToken ct)
    {
        Note(id);
        using var command = Command("""
            UPDATE FeedSubscriptions SET DeletedAtUtc = strftime('%Y-%m-%dT%H:%M:%fZ', 'now')
            WHERE Url = (SELECT Url FROM Feeds WHERE Id = $id);
            """, ("$id", id));
        await command.ExecuteNonQueryAsync(ct);
        using var delete = Command("DELETE FROM Feeds WHERE Id = $id;", ("$id", id));
        await delete.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> UpsertItemsAsync(string feedId, IReadOnlyList<FeedItemRecord> items, CancellationToken ct)
    {
        Note(feedId);
        var added = 0;
        foreach (var item in items)
        {
            using var probe = Command("SELECT 1 FROM FeedItems WHERE FeedId = $feed AND ExternalId = $external;", ("$feed", feedId), ("$external", item.ExternalId));
            var isNew = await probe.ExecuteScalarAsync(ct) is null;
            using var command = Command("""
                INSERT INTO FeedItems (FeedId, ExternalId, Title, Link, Author, PublishedUtc, Html, ImageUrl, EnclosureUrl, EnclosureType, FirstSeenUtc)
                VALUES ($feed, $external, $title, $link, $author, $published, $html, $image, $enclosure, $type, $seen)
                ON CONFLICT (FeedId, ExternalId) DO UPDATE SET Title = $title, Link = $link, Author = $author, Html = $html,
                    ImageUrl = $image, EnclosureUrl = $enclosure, EnclosureType = $type;
                """, ("$feed", feedId), ("$external", item.ExternalId), ("$title", item.Title), ("$link", item.Link), ("$author", item.Author),
                ("$published", StorageFormats.Instant(item.PublishedUtc)), ("$html", item.Html), ("$image", item.ImageUrl),
                ("$enclosure", item.EnclosureUrl), ("$type", item.EnclosureType), ("$seen", StorageFormats.Instant(item.FirstSeenUtc)));
            await command.ExecuteNonQueryAsync(ct);
            if (isNew)
            {
                added++;
            }
        }

        return added;
    }

    public async Task<int> PruneAsync(string? feedId, int keep, DateTimeOffset? publishedBefore, CancellationToken ct)
    {
        using var command = Command("""
            DELETE FROM FeedItems WHERE ($feed IS NULL OR FeedId = $feed) AND (
                ($cutoff IS NOT NULL AND PublishedUtc < $cutoff)
                OR rowid IN (SELECT rowid FROM (
                    SELECT rowid, ROW_NUMBER() OVER (PARTITION BY FeedId ORDER BY PublishedUtc DESC, ExternalId) AS Position
                    FROM FeedItems WHERE ($feed IS NULL OR FeedId = $feed)) WHERE Position > $keep));
            """, ("$feed", feedId), ("$keep", keep), ("$cutoff", StorageFormats.Optional(publishedBefore)));
        var deleted = await command.ExecuteNonQueryAsync(ct);
        if (deleted > 0)
        {
            Note(feedId ?? "all");
        }

        return deleted;
    }

    public async Task<IReadOnlyList<FeedItemWithFeed>> ListItemsAsync(string? feedId, int limit, CancellationToken ct)
    {
        using var command = Command("""
            SELECT i.*, f.Title AS FeedTitle FROM FeedItems i JOIN Feeds f ON f.Id = i.FeedId
            WHERE ($feed IS NULL OR i.FeedId = $feed)
            ORDER BY i.PublishedUtc DESC, i.FeedId, i.ExternalId LIMIT $limit;
            """, ("$feed", feedId), ("$limit", limit));
        using var r = await command.ExecuteReaderAsync(ct);
        var rows = new List<FeedItemWithFeed>();
        while (await r.ReadAsync(ct))
        {
            rows.Add(new(new FeedItemRecord(r.S("FeedId"), r.S("ExternalId"), r.S("Title"), r.Sn("Link"), r.Sn("Author"), r.I("PublishedUtc"),
                r.Sn("Html"), r.Sn("ImageUrl"), r.Sn("EnclosureUrl"), r.Sn("EnclosureType"), r.I("FirstSeenUtc")), r.S("FeedTitle")));
        }

        return rows;
    }

    public async Task<IReadOnlyList<FeedItemWithFeed>> GetItemsAsync(IReadOnlyList<FeedItemKey> keys, CancellationToken ct)
    {
        var rows = new List<FeedItemWithFeed>();
        foreach (var key in keys)
        {
            using var command = Command("""
                SELECT i.*, f.Title AS FeedTitle FROM FeedItems i JOIN Feeds f ON f.Id = i.FeedId
                WHERE i.FeedId = $feed AND i.ExternalId = $external;
                """, ("$feed", key.FeedId), ("$external", key.ExternalId));
            using var r = await command.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                rows.Add(new(new FeedItemRecord(r.S("FeedId"), r.S("ExternalId"), r.S("Title"), r.Sn("Link"), r.Sn("Author"), r.I("PublishedUtc"),
                    r.Sn("Html"), r.Sn("ImageUrl"), r.Sn("EnclosureUrl"), r.Sn("EnclosureType"), r.I("FirstSeenUtc")), r.S("FeedTitle")));
            }
        }

        return rows;
    }

    public async Task<int> CountItemsAsync(CancellationToken ct)
    {
        using var command = Command("SELECT count(*) FROM FeedItems;");
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }


    public async Task<FeedSettingsRecord> GetSettingsAsync(CancellationToken ct)
    {
        using var command = Command("SELECT RefreshMinutes, MaxItemsPerFeed, ExpireDays FROM FeedSettings WHERE Id = 1;");
        using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new FeedSettingsRecord((int)reader.GetInt64(0), (int)reader.GetInt64(1), (int)reader.GetInt64(2))
            : FeedSettingsRecord.Default;
    }

    public async Task SetSettingsAsync(FeedSettingsRecord settings, CancellationToken ct)
    {
        Note("settings");
        using var command = Command("UPDATE FeedSettings SET RefreshMinutes = $minutes, MaxItemsPerFeed = $keep, ExpireDays = $days WHERE Id = 1;",
            ("$minutes", settings.RefreshMinutes), ("$keep", settings.MaxItemsPerFeed), ("$days", settings.ExpireDays));
        await command.ExecuteNonQueryAsync(ct);
    }
}
