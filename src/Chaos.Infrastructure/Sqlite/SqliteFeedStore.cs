using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Microsoft.Data.Sqlite;

namespace Chaos.Infrastructure.Sqlite;

/// <summary>Subscribed feeds, their articles and read state, and the refresh interval (migration 052). All device-local.</summary>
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
    }

    public async Task DeleteFeedAsync(string id, CancellationToken ct)
    {
        Note(id);
        using var command = Command("DELETE FROM Feeds WHERE Id = $id;", ("$id", id));
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyDictionary<string, int>> UnreadCountsAsync(CancellationToken ct)
    {
        using var command = Command("SELECT FeedId, count(*) FROM FeedItems WHERE ReadAtUtc IS NULL GROUP BY FeedId;");
        using var reader = await command.ExecuteReaderAsync(ct);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct))
        {
            counts[reader.GetString(0)] = (int)reader.GetInt64(1);
        }

        return counts;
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
                INSERT INTO FeedItems (FeedId, ExternalId, Title, Link, Author, PublishedUtc, Html, ImageUrl, EnclosureUrl, EnclosureType, FirstSeenUtc, ReadAtUtc)
                VALUES ($feed, $external, $title, $link, $author, $published, $html, $image, $enclosure, $type, $seen, NULL)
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

    public async Task PruneAsync(string feedId, int keep, CancellationToken ct)
    {
        using var command = Command("""
            DELETE FROM FeedItems WHERE FeedId = $feed AND ReadAtUtc IS NOT NULL AND ExternalId NOT IN
                (SELECT ExternalId FROM FeedItems WHERE FeedId = $feed ORDER BY PublishedUtc DESC, ExternalId LIMIT $keep);
            """, ("$feed", feedId), ("$keep", keep));
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<FeedItemWithFeed>> ListItemsAsync(string? feedId, bool unreadOnly, int limit, CancellationToken ct)
    {
        using var command = Command($"""
            SELECT i.*, f.Title AS FeedTitle FROM FeedItems i JOIN Feeds f ON f.Id = i.FeedId
            WHERE ($feed IS NULL OR i.FeedId = $feed){(unreadOnly ? " AND i.ReadAtUtc IS NULL" : string.Empty)}
            ORDER BY i.PublishedUtc DESC, i.FeedId, i.ExternalId LIMIT $limit;
            """, ("$feed", feedId), ("$limit", limit));
        using var r = await command.ExecuteReaderAsync(ct);
        var rows = new List<FeedItemWithFeed>();
        while (await r.ReadAsync(ct))
        {
            rows.Add(new(new FeedItemRecord(r.S("FeedId"), r.S("ExternalId"), r.S("Title"), r.Sn("Link"), r.Sn("Author"), r.I("PublishedUtc"),
                r.Sn("Html"), r.Sn("ImageUrl"), r.Sn("EnclosureUrl"), r.Sn("EnclosureType"), r.I("FirstSeenUtc"), r.In("ReadAtUtc")), r.S("FeedTitle")));
        }

        return rows;
    }

    public async Task SetReadAsync(IReadOnlyList<FeedItemKey> keys, DateTimeOffset? readAtUtc, CancellationToken ct)
    {
        foreach (var key in keys)
        {
            Note(key.FeedId);
            using var command = Command("UPDATE FeedItems SET ReadAtUtc = $read WHERE FeedId = $feed AND ExternalId = $external;",
                ("$read", StorageFormats.Optional(readAtUtc)), ("$feed", key.FeedId), ("$external", key.ExternalId));
            await command.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task MarkAllReadAsync(string? feedId, DateTimeOffset readAtUtc, CancellationToken ct)
    {
        Note(feedId ?? "all");
        using var command = Command("UPDATE FeedItems SET ReadAtUtc = $read WHERE ReadAtUtc IS NULL AND ($feed IS NULL OR FeedId = $feed);",
            ("$read", StorageFormats.Instant(readAtUtc)), ("$feed", feedId));
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> GetRefreshMinutesAsync(CancellationToken ct)
    {
        using var command = Command("SELECT RefreshMinutes FROM FeedSettings WHERE Id = 1;");
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct) ?? 10);
    }

    public async Task SetRefreshMinutesAsync(int minutes, CancellationToken ct)
    {
        Note("settings");
        using var command = Command("UPDATE FeedSettings SET RefreshMinutes = $minutes WHERE Id = 1;", ("$minutes", minutes));
        await command.ExecuteNonQueryAsync(ct);
    }
}
