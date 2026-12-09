using Chaos.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Cloudflare.Schema;

/// <summary>The queries of the account and device routes under <c>/v1</c>.</summary>
internal static class ApiQueries
{
    public static IEnumerable<QueryDef> Define(D1SchemaContext db)
    {
        Guid account = Guid.Empty;

        yield return new QueryDef
        {
            Name = "LiveAgentsOfOwner",
            Query = db.Agents.Where(a => a.OwnerAccountId == account && a.RemovedAt == null).OrderBy(a => a.Name).ThenBy(a => a.Id),
            Parameters = [("account", "Guid")],
            Entity = nameof(AgentRow),
        };
        yield return new QueryDef
        {
            Name = "ActiveDevicesOfAccount",
            Query = db.Devices.Where(d => d.AccountId == account && d.RevokedAt == null).OrderBy(d => d.CreatedAt),
            Parameters = [("account", "Guid")],
            Entity = nameof(Device),
        };
        yield return new QueryDef
        {
            Name = "UpdateDeviceDetails",
            RawSql = "UPDATE \"Devices\" SET \"Name\" = ?1, \"Platform\" = ?2, \"ClientVersion\" = ?3, \"ClientSchema\" = ?4, \"LastSeenAt\" = ?5 WHERE \"Id\" = ?6",
            Parameters = [("name", "string"), ("platform", "string"), ("clientVersion", "string"), ("clientSchema", "long"), ("lastSeenAt", "long"), ("id", "Guid")],
        };
        // The first device binds the canonical IDs; only one caller can, and an ID another account already holds is refused by the unique index.
        yield return new QueryDef
        {
            Name = "BindAccountIds",
            RawSql = "UPDATE \"Accounts\" SET \"ProfileId\" = ?1, \"PersonalSpaceId\" = ?2, \"InboxId\" = ?3 WHERE \"Id\" = ?4 AND \"ProfileId\" IS NULL AND NOT EXISTS (SELECT 1 FROM \"Accounts\" AS \"o\" WHERE \"o\".\"Id\" <> ?4 AND \"o\".\"ProfileId\" = ?1)",
            Parameters = [("profileId", "Guid"), ("personalSpaceId", "Guid"), ("inboxId", "Guid"), ("account", "Guid")],
        };
        // Live entities of the kinds the person recognises; the Inbox is not a list. Same rules as the PostgreSQL query in ServiceEndpoints.
        yield return new QueryDef
        {
            Name = "CountLiveEntitiesByKind",
            RawSql = "SELECT \"Kind\", count(*) AS \"Count\" FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"PurgedAt\" IS NULL AND \"Kind\" IN ('task', 'container', 'tag', 'page') AND json_extract(\"Groups\", '$.deleted.values.DeletedAtUtc') IS NULL AND NOT (\"Kind\" = 'container' AND CAST(json_extract(\"Groups\", '$.create.values.IsInbox') AS TEXT) = '1') GROUP BY \"Kind\"",
            Parameters = [("account", "Guid")],
            RecordName = "KindCountRow",
            Columns = [("Kind", "string"), ("Count", "long")],
        };
    }
}
