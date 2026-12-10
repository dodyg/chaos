using Chaos.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Cloudflare.Schema;

/// <summary>
/// The queries of <c>ISyncPushSession</c> on D1. A push reads what it needs, stages its writes in memory and commits them as one
/// batch; the batch carries a guarded update of each stream's <c>NextSeq</c> that fails (a NOT NULL violation) when another push
/// moved the stream first, and the push runs again.
/// </summary>
internal static class PushQueries
{
    private const string Live = "\"PurgedAt\" IS NULL AND \"MovedTo\" IS NULL";

    private static QueryDef Flag(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "FlagRow", Columns = [("Value", "long")] };

    private static QueryDef Ids(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "IdRow", Columns = [("Id", "string")] };

    private static QueryDef Text(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "TextRow", Columns = [("Value", "string?")] };

    public static IEnumerable<QueryDef> Define(D1SchemaContext db)
    {
        Guid id = Guid.Empty;
        string sha = "";
        string attachment = "";
        Guid stream = Guid.Empty;

        yield return new QueryDef { Name = "FindAgentById", Query = db.Agents.Where(a => a.Id == id), Parameters = [("id", "Guid")], Entity = nameof(AgentRow) };
        yield return new QueryDef
        {
            Name = "FindAttachmentBinding",
            Query = db.AttachmentBlobBindings.Where(b => b.StreamId == stream && b.AttachmentId == attachment),
            Parameters = [("stream", "Guid"), ("attachment", "string")],
            Entity = nameof(AttachmentBlobBinding),
        };
        yield return new QueryDef
        {
            Name = "FindBlobRow",
            Query = db.Blobs.Where(b => b.StreamId == stream && b.Sha256 == sha),
            Parameters = [("stream", "Guid"), ("sha", "string")],
            Entity = nameof(BlobRow),
        };
        yield return new QueryDef
        {
            Name = "StreamsIn",
            RawSql = "SELECT * FROM \"SyncStreams\" WHERE \"Id\" IN (SELECT value FROM json_each(?1)) ORDER BY \"Id\"",
            Parameters = [("streams", "string")],
            Entity = nameof(SyncStream),
        };
        // A push reads, for the changes it carries, the rows they touch, who else holds them and which are already logged, in one batch
        // (D1SyncPushSession.PrefetchAsync), instead of a few round trips per change.
        yield return new QueryDef
        {
            Name = "PrefetchEntities",
            RawSql = "SELECT * FROM \"SyncEntities\" WHERE \"StreamId\" IN (SELECT value FROM json_each(?1)) AND (\"Kind\", \"EntityKey\") IN (SELECT json_extract(value, '$[0]'), json_extract(value, '$[1]') FROM json_each(?2))",
            Parameters = [("streams", "string"), ("keys", "string")],
            Entity = nameof(SyncEntityRow),
        };
        yield return new QueryDef
        {
            Name = "PrefetchSpaceHolders",
            RawSql = "SELECT \"e\".\"Kind\" AS \"Kind\", \"e\".\"EntityKey\" AS \"EntityKey\", \"e\".\"StreamId\" AS \"Id\" FROM \"SyncEntities\" AS \"e\" WHERE (\"e\".\"Kind\", \"e\".\"EntityKey\") IN (SELECT json_extract(value, '$[0]'), json_extract(value, '$[1]') FROM json_each(?1)) "
                + "AND \"e\".\"PurgedAt\" IS NULL AND \"e\".\"MovedTo\" IS NULL AND EXISTS (SELECT 1 FROM \"SyncStreams\" AS \"s\" WHERE \"s\".\"Id\" = \"e\".\"StreamId\" AND \"s\".\"Kind\" = 2)",
            Parameters = [("keys", "string")],
            RecordName = "HolderRow",
            Columns = [("Kind", "string"), ("EntityKey", "string"), ("Id", "string")],
        };
        yield return Ids("PrefetchLoggedChanges", "SELECT DISTINCT \"ChangeId\" AS \"Id\" FROM \"SyncChanges\" WHERE \"StreamId\" IN (SELECT value FROM json_each(?1)) AND \"ChangeId\" IN (SELECT value FROM json_each(?2))", ("streams", "string"), ("changes", "string"));
        yield return Ids("AgentSpaceIds", "SELECT DISTINCT \"SpaceId\" AS \"Id\" FROM \"SpaceMembers\" WHERE \"MemberId\" = ?1 AND \"MemberKind\" = 2 AND \"RemovedAt\" IS NULL", ("agent", "Guid"));
        yield return Ids("LoggedStream", "SELECT \"StreamId\" AS \"Id\" FROM \"SyncChanges\" WHERE \"StreamId\" IN (SELECT value FROM json_each(?1)) AND \"ChangeId\" = ?2 LIMIT 1", ("streams", "string"), ("change", "Guid"));
        yield return Flag("ChangeLogged", "SELECT EXISTS (SELECT 1 FROM \"SyncChanges\" WHERE \"StreamId\" = ?1 AND \"ChangeId\" = ?2) AS \"Value\"", ("stream", "Guid"), ("change", "Guid"));
        yield return Ids("EntityStreamsOf", $"SELECT DISTINCT \"StreamId\" AS \"Id\" FROM \"SyncEntities\" WHERE \"StreamId\" IN (SELECT value FROM json_each(?1)) AND \"Kind\" = ?2 AND \"EntityKey\" = ?3 AND {Live}", ("streams", "string"), ("kind", "string"), ("key", "string"));
        yield return Ids("SpaceStreamsHolding", $"SELECT DISTINCT \"e\".\"StreamId\" AS \"Id\" FROM \"SyncEntities\" AS \"e\" WHERE \"e\".\"Kind\" = ?1 AND \"e\".\"EntityKey\" = ?2 AND \"e\".\"PurgedAt\" IS NULL AND \"e\".\"MovedTo\" IS NULL AND EXISTS (SELECT 1 FROM \"SyncStreams\" AS \"s\" WHERE \"s\".\"Id\" = \"e\".\"StreamId\" AND \"s\".\"Kind\" = 2)", ("kind", "string"), ("key", "string"));
        yield return Flag("SpaceStreamLive", "SELECT EXISTS (SELECT 1 FROM \"SyncStreams\" WHERE \"Id\" = ?1 AND \"Kind\" = 2 AND \"DeletedAt\" IS NULL) AS \"Value\"", ("space", "Guid"));
        yield return Flag("IsLiveRecipient", "SELECT EXISTS (SELECT 1 FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 AND \"RemovedAt\" IS NULL AND ((\"MemberKind\" = 1 AND \"Role\" IN (1, 2)) OR (\"MemberKind\" = 2 AND \"Role\" = 4))) AS \"Value\"", ("space", "Guid"), ("member", "Guid"));
        // The realtime layer (CF9): who hears a space's change, and whether a PWA session's device still counts.
        yield return Ids("PersonAccountsOfSpace", "SELECT \"AccountId\" AS \"Id\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberKind\" = 1 AND \"RemovedAt\" IS NULL AND \"AccountId\" IS NOT NULL", ("space", "Guid"));
        yield return Flag("WebDeviceActive", "SELECT EXISTS (SELECT 1 FROM \"Devices\" AS \"d\" WHERE \"d\".\"Id\" = ?1 AND \"d\".\"AccountId\" = ?2 AND \"d\".\"Platform\" = ?3 AND \"d\".\"RevokedAt\" IS NULL AND EXISTS (SELECT 1 FROM \"Accounts\" AS \"a\" WHERE \"a\".\"Id\" = \"d\".\"AccountId\" AND \"a\".\"DeletedAt\" IS NULL)) AS \"Value\"", ("device", "Guid"), ("account", "Guid"), ("platform", "string"));
        yield return Flag("IsLiveAgent", "SELECT EXISTS (SELECT 1 FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 AND \"MemberKind\" = 2 AND \"RemovedAt\" IS NULL) AS \"Value\"", ("space", "Guid"), ("member", "Guid"));
        yield return Text("AllowedContainersOf", "SELECT \"AllowedContainers\" AS \"Value\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 AND \"RemovedAt\" IS NULL LIMIT 1", ("space", "Guid"), ("agent", "Guid"));
        yield return Text("StoredGroupsOf", $"SELECT \"Groups\" AS \"Value\" FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = ?2 AND \"EntityKey\" = ?3 AND {Live}", ("stream", "Guid"), ("kind", "string"), ("key", "string"));
        yield return Text("LiveGroupsOfKind", $"SELECT \"Groups\" AS \"Value\" FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = ?2 AND {Live}", ("stream", "Guid"), ("kind", "string"));

        // A calendar cache whose source is gone or switched off is dropped (the PostgreSQL version runs at the end of the push).
        yield return new QueryDef
        {
            Name = "CleanCalendarCache",
            RawSql = "DELETE FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'calendar_cache' AND NOT EXISTS (SELECT 1 FROM \"SyncEntities\" AS \"source\" WHERE \"source\".\"StreamId\" = \"SyncEntities\".\"StreamId\" AND \"source\".\"Kind\" = 'calendar_source' "
                + "AND \"source\".\"EntityKey\" = \"SyncEntities\".\"EntityKey\" AND \"source\".\"PurgedAt\" IS NULL AND json_extract(\"source\".\"Groups\", '$.deleted.values.DeletedAtUtc') IS NULL AND CAST(json_extract(\"source\".\"Groups\", '$.enabled.values.Enabled') AS TEXT) = '1')",
            Parameters = [("account", "Guid")],
        };

        // The seq guard: when the stream is not at the expected NextSeq the assignment is NULL, which a NOT NULL column refuses, and the whole batch fails.
        yield return new QueryDef
        {
            Name = "AdvanceStreamSeq",
            RawSql = "UPDATE \"SyncStreams\" SET \"NextSeq\" = CASE WHEN \"NextSeq\" = ?3 THEN ?1 ELSE NULL END WHERE \"Id\" = ?2",
            Parameters = [("next", "long"), ("stream", "Guid"), ("expected", "long")],
        };

        // A device's calendar cache replaces the stored one unless a newer fetch is already there (FetchedAt is an ISO-8601 UTC string, so it orders as text).
        yield return new QueryDef
        {
            Name = "UpsertCalendarCache",
            RawSql = "INSERT INTO \"SyncEntities\" (\"StreamId\", \"Kind\", \"EntityKey\", \"Groups\", \"LastSeq\", \"UpdatedAt\") VALUES (?1, 'calendar_cache', ?2, ?3, 0, ?4) "
                + "ON CONFLICT (\"StreamId\", \"Kind\", \"EntityKey\") DO UPDATE SET \"Groups\" = excluded.\"Groups\", \"UpdatedAt\" = excluded.\"UpdatedAt\" "
                + "WHERE json_extract(\"SyncEntities\".\"Groups\", '$.FetchedAt') <= json_extract(excluded.\"Groups\", '$.FetchedAt')",
            Parameters = [("account", "Guid"), ("source", "string"), ("json", "string"), ("now", "long")],
        };
    }
}
