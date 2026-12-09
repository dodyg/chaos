using Chaos.Server.Data;

namespace Chaos.Cloudflare.Schema;

/// <summary>The queries of <c>IAgentSession</c> and <c>IAgentWorkReads</c> on D1 (CF13). The jsonb path operators of PostgreSQL become <c>json_extract</c>.</summary>
internal static class AgentQueries
{
    private const string Live = "\"PurgedAt\" IS NULL AND \"MovedTo\" IS NULL";
    private const string Cols = "\"StreamId\", \"Kind\", \"EntityKey\", \"Groups\", \"LastSeq\", \"MovedTo\", \"PurgedAt\", \"UpdatedAt\"";
    private const string LiveAgent = "\"MemberKind\" = 2 AND \"RemovedAt\" IS NULL";

    private static QueryDef Agents(string name, string sql, params (string, string)[] p) => new() { Name = name, RawSql = sql, Parameters = p, Entity = nameof(AgentRow) };
    private static QueryDef Members(string name, string sql, params (string, string)[] p) => new() { Name = name, RawSql = sql, Parameters = p, Entity = nameof(SpaceMember) };
    private static QueryDef Rows(string name, string sql, params (string, string)[] p) => new() { Name = name, RawSql = sql, Parameters = p, Entity = nameof(SyncEntityRow) };
    private static QueryDef Count(string name, string sql, params (string, string)[] p) => new() { Name = name, RawSql = sql, Parameters = p, RecordName = "ValueRow", Columns = [("Value", "long")] };
    private static QueryDef Ids(string name, string sql, params (string, string)[] p) => new() { Name = name, RawSql = sql, Parameters = p, RecordName = "IdRow", Columns = [("Id", "string")] };

    public static IEnumerable<QueryDef> Define()
    {
        // Agents
        yield return Count("AgentCountOwned", "SELECT COUNT(*) AS \"Value\" FROM \"Agents\" WHERE \"OwnerAccountId\" = ?1 AND \"RemovedAt\" IS NULL", ("account", "Guid"));
        yield return Agents("AgentsOwned", "SELECT * FROM \"Agents\" WHERE \"OwnerAccountId\" = ?1 AND \"RemovedAt\" IS NULL ORDER BY \"Name\", \"Id\"", ("account", "Guid"));
        yield return Agents("AgentsOfAccounts", "SELECT * FROM \"Agents\" WHERE \"RemovedAt\" IS NULL AND \"OwnerAccountId\" IN (SELECT value FROM json_each(?1)) ORDER BY \"Name\", \"Id\"", ("accounts", "string"));
        yield return Agents("AgentLive", "SELECT * FROM \"Agents\" WHERE \"Id\" = ?1 AND \"RemovedAt\" IS NULL LIMIT 1", ("agent", "Guid"));
        yield return new QueryDef { Name = "AgentName", RawSql = "SELECT \"Name\" AS \"Value\" FROM \"Agents\" WHERE \"Id\" = ?1", Parameters = [("agent", "Guid")], RecordName = "TextRow", Columns = [("Value", "string?")] };

        // Memberships
        yield return Members("AgentLiveMemberships", $"SELECT * FROM \"SpaceMembers\" WHERE {LiveAgent} AND \"MemberId\" IN (SELECT value FROM json_each(?1))", ("agents", "string"));
        yield return Members("AgentMemberRows", "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberKind\" = 2 AND \"MemberId\" IN (SELECT value FROM json_each(?2))", ("space", "Guid"), ("agents", "string"));
        yield return Members("AgentLiveMembershipsOf", $"SELECT * FROM \"SpaceMembers\" WHERE \"MemberId\" = ?1 AND {LiveAgent}", ("agent", "Guid"));
        yield return Ids("AgentLiveSpaceIds", $"SELECT \"SpaceId\" AS \"Id\" FROM \"SpaceMembers\" WHERE \"MemberId\" = ?1 AND {LiveAgent}", ("agent", "Guid"));
        yield return Ids("AgentSpaceIdsEver", "SELECT DISTINCT \"SpaceId\" AS \"Id\" FROM \"SpaceMembers\" WHERE \"MemberId\" = ?1 AND \"MemberKind\" = 2", ("agent", "Guid"));
        yield return Count("AgentSpaceLive", "SELECT EXISTS (SELECT 1 FROM \"SyncStreams\" WHERE \"Id\" = ?1 AND \"Kind\" = 2 AND \"DeletedAt\" IS NULL) AS \"Value\"", ("space", "Guid"));
        yield return Count("AgentStreamLive", "SELECT EXISTS (SELECT 1 FROM \"SyncStreams\" WHERE \"Id\" = ?1 AND \"DeletedAt\" IS NULL) AS \"Value\"", ("stream", "Guid"));
        yield return new QueryDef { Name = "AgentLiveStream", RawSql = "SELECT * FROM \"SyncStreams\" WHERE \"Id\" = ?1 AND \"DeletedAt\" IS NULL LIMIT 1", Parameters = [("stream", "Guid")], Entity = nameof(SyncStream) };
        yield return Members("AgentLivePerson", "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"AccountId\" = ?2 AND \"MemberKind\" = 1 AND \"RemovedAt\" IS NULL LIMIT 1", ("space", "Guid"), ("account", "Guid"));
        yield return Members("AgentMemberRow", "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 LIMIT 1", ("space", "Guid"), ("member", "Guid"));
        yield return Members("AgentLiveMemberOfKind", "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 AND \"MemberKind\" = ?3 AND \"RemovedAt\" IS NULL LIMIT 1", ("space", "Guid"), ("member", "Guid"), ("kind", "long"));
        yield return Count("AgentIsLiveMember", "SELECT EXISTS (SELECT 1 FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 AND \"RemovedAt\" IS NULL) AS \"Value\"", ("space", "Guid"), ("member", "Guid"));
        yield return Count("AgentCountLiveMembers", $"SELECT COUNT(*) AS \"Value\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND {LiveAgent}", ("space", "Guid"));
        yield return new QueryDef { Name = "AgentSpacePeople", RawSql = "SELECT \"DisplayName\", \"AccountId\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberKind\" = 1 AND \"RemovedAt\" IS NULL AND \"AccountId\" IS NOT NULL", Parameters = [("space", "Guid")], RecordName = "PersonNameRow", Columns = [("DisplayName", "string"), ("AccountId", "string")] };
        yield return Count("AgentCountLiveContainers", $"SELECT COUNT(*) AS \"Value\" FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'container' AND {Live} AND \"EntityKey\" IN (SELECT value FROM json_each(?2))", ("space", "Guid"), ("keys", "string"));

        // Tasks and claims
        yield return Ids("AgentTaskStreams", $"SELECT DISTINCT \"StreamId\" AS \"Id\" FROM \"SyncEntities\" WHERE \"StreamId\" IN (SELECT value FROM json_each(?1)) AND \"Kind\" = 'task' AND \"EntityKey\" = ?2 AND {Live}", ("streams", "string"), ("task", "string"));
        yield return Count("AgentTaskInAnySpace", $"SELECT EXISTS (SELECT 1 FROM \"SyncEntities\" AS \"e\" WHERE \"e\".\"Kind\" = 'task' AND \"e\".\"EntityKey\" = ?1 AND \"e\".\"PurgedAt\" IS NULL AND \"e\".\"MovedTo\" IS NULL AND EXISTS (SELECT 1 FROM \"SyncStreams\" AS \"s\" WHERE \"s\".\"Id\" = \"e\".\"StreamId\" AND \"s\".\"Kind\" = 2)) AS \"Value\"", ("task", "string"));
        yield return Ids("AgentClaimedTasks", $"SELECT \"EntityKey\" AS \"Id\" FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'task' AND {Live} AND json_extract(\"Groups\", '$.claim.values.ClaimedById') = ?2", ("stream", "Guid"), ("actor", "string"));
        yield return new QueryDef
        {
            Name = "AgentClaimCandidates",
            RawSql = "SELECT \"e\".\"StreamId\" AS \"StreamId\", \"e\".\"EntityKey\" AS \"EntityKey\", json_extract(\"e\".\"Groups\", '$.claim.values.ClaimExpiresAtUtc') AS \"Until\" FROM \"SyncEntities\" AS \"e\" "
                + "WHERE \"e\".\"Kind\" = 'task' AND \"e\".\"PurgedAt\" IS NULL AND \"e\".\"MovedTo\" IS NULL AND json_extract(\"e\".\"Groups\", '$.claim.values.ClaimedById') IS NOT NULL "
                + "AND EXISTS (SELECT 1 FROM \"SyncStreams\" AS \"s\" WHERE \"s\".\"Id\" = \"e\".\"StreamId\" AND \"s\".\"Kind\" = 2 AND \"s\".\"DeletedAt\" IS NULL)",
            Parameters = [],
            RecordName = "ClaimCandidateRow",
            Columns = [("StreamId", "string"), ("EntityKey", "string"), ("Until", "string?")],
        };
        yield return Count("AgentStateBasedOn", $"SELECT EXISTS (SELECT 1 FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'space_state' AND \"EntityKey\" = ?2 AND \"PurgedAt\" IS NULL AND CAST(json_extract(\"Groups\", '$.base.values.BaseStatus') AS TEXT) = ?3) AS \"Value\"", ("stream", "Guid"), ("key", "string"), ("status", "string"));
        yield return Rows("AgentIssueLink", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'github_issue_link' AND {Live} AND json_extract(\"Groups\", '$.state.values.TaskId') = ?2 AND CAST(json_extract(\"Groups\", '$.state.values.State') AS TEXT) = '0' LIMIT 1", ("stream", "Guid"), ("task", "string"));
        yield return new QueryDef { Name = "AgentMemberName", RawSql = "SELECT \"DisplayName\" AS \"Value\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 LIMIT 1", Parameters = [("stream", "Guid"), ("member", "Guid")], RecordName = "TextRow", Columns = [("Value", "string?")] };
        yield return Ids("AgentProfileId", "SELECT \"ProfileId\" AS \"Id\" FROM \"Accounts\" WHERE \"Id\" = ?1", ("account", "Guid"));
        yield return new QueryDef { Name = "AgentChanges", RawSql = "SELECT * FROM \"SyncChanges\" WHERE \"StreamId\" = ?1 AND \"ActorId\" = ?2 AND \"CreatedAt\" >= ?3 AND \"Op\" = 'upsert' ORDER BY \"Seq\"", Parameters = [("space", "Guid"), ("agent", "Guid"), ("since", "long")], Entity = nameof(SyncChangeRow) };
        yield return Count("AgentChangeBefore", "SELECT EXISTS (SELECT 1 FROM \"SyncChanges\" WHERE \"StreamId\" = ?1 AND \"Kind\" = ?2 AND \"EntityKey\" = ?3 AND \"Seq\" < ?4) AS \"Value\"", ("space", "Guid"), ("kind", "string"), ("key", "string"), ("seq", "long"));
        yield return Count("AgentChangeAfter", "SELECT EXISTS (SELECT 1 FROM \"SyncChanges\" WHERE \"StreamId\" = ?1 AND \"Kind\" = ?2 AND \"EntityKey\" = ?3 AND \"Seq\" > ?4) AS \"Value\"", ("space", "Guid"), ("kind", "string"), ("key", "string"), ("seq", "long"));

        // The work tools' reads
        yield return Members("WorkLiveAgentMembers", $"SELECT * FROM \"SpaceMembers\" WHERE \"MemberId\" = ?1 AND {LiveAgent}", ("agent", "Guid"));
        yield return Rows("WorkLiveSpace", $"SELECT {Cols} FROM \"SyncEntities\" AS \"e\" WHERE \"e\".\"StreamId\" = ?1 AND \"e\".\"Kind\" = 'space' AND \"e\".\"PurgedAt\" IS NULL AND EXISTS (SELECT 1 FROM \"SyncStreams\" AS \"s\" WHERE \"s\".\"Id\" = ?1 AND \"s\".\"DeletedAt\" IS NULL) LIMIT 1", ("space", "Guid"));
        yield return Rows("WorkContainers", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'container' AND {Live}", ("space", "Guid"));
        yield return Rows("WorkTasksByKey", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" IN (SELECT value FROM json_each(?1)) AND \"Kind\" = 'task' AND \"EntityKey\" = ?2 AND {Live} LIMIT 2", ("streams", "string"), ("task", "string"));
        yield return Count("WorkTaskCreatedBy", "SELECT EXISTS (SELECT 1 FROM \"SyncChanges\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'task' AND \"EntityKey\" = ?2 AND \"ActorId\" = ?3 AND json_extract(\"Groups\", '$.create') IS NOT NULL) AS \"Value\"", ("stream", "Guid"), ("task", "string"), ("agent", "Guid"));
        yield return Rows("WorkTasksInLists", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'task' AND {Live} AND json_extract(\"Groups\", '$.place.values.ContainerId') IN (SELECT value FROM json_each(?2))", ("stream", "Guid"), ("lists", "string"));
        yield return Rows("WorkChildrenOfTask", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = ?2 AND {Live} AND json_extract(\"Groups\", '$.create.values.TaskId') = ?3", ("stream", "Guid"), ("kind", "string"), ("task", "string"));
        yield return Rows("WorkEntitiesOfKind", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = ?2 AND {Live}", ("stream", "Guid"), ("kind", "string"));
    }
}
