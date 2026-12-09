using Chaos.Server.Data;

namespace Chaos.Cloudflare.Schema;

/// <summary>
/// The queries of <c>ISpaceStore</c> and <c>ISpaceSession</c> on D1 (CF11). The unit of work that uses them keeps its changes in memory and commits one
/// batch, so there are no locking reads: a lock call is a plain read here.
/// </summary>
internal static class SpaceQueries
{
    private const string Live = "\"PurgedAt\" IS NULL AND \"MovedTo\" IS NULL";
    private const string Cols = "\"StreamId\", \"Kind\", \"EntityKey\", \"Groups\", \"LastSeq\", \"MovedTo\", \"PurgedAt\", \"UpdatedAt\"";
    private const string LiveStream = "EXISTS (SELECT 1 FROM \"SyncStreams\" AS \"s\" WHERE \"s\".\"Id\" = \"SpaceMembers\".\"SpaceId\" AND \"s\".\"DeletedAt\" IS NULL)";

    private static QueryDef Members(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, Entity = nameof(SpaceMember) };

    private static QueryDef Invites(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, Entity = nameof(SpaceInvite) };

    private static QueryDef Rows(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, Entity = nameof(SyncEntityRow) };

    private static QueryDef Count(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "ValueRow", Columns = [("Value", "long")] };

    private static QueryDef Ids(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "IdRow", Columns = [("Id", "string")] };

    public static IEnumerable<QueryDef> Define()
    {
        // Members and invites, read tracked by the unit (the unit maps them to rows and watches them)
        yield return Members("SpaceCurrentMember", $"SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"AccountId\" = ?2 AND \"MemberKind\" = 1 AND \"RemovedAt\" IS NULL AND {LiveStream} LIMIT 1", ("space", "Guid"), ("account", "Guid"));
        yield return Members("SpaceMembersOf", "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 ORDER BY \"JoinedAt\"", ("space", "Guid"));
        yield return Members("SpaceMemberByKey", "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 LIMIT 1", ("space", "Guid"), ("member", "Guid"));
        yield return Members("SpaceLiveMemberByKey", "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 AND \"RemovedAt\" IS NULL LIMIT 1", ("space", "Guid"), ("member", "Guid"));
        yield return Members("SpacePersonOfAccount", "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?2 AND \"AccountId\" = ?1 AND \"MemberKind\" = 1 AND \"RemovedAt\" IS NULL LIMIT 1", ("account", "Guid"), ("space", "Guid"));
        yield return Invites("SpaceInvitesOf", "SELECT * FROM \"SpaceInvites\" WHERE \"SpaceId\" = ?1 ORDER BY \"CreatedAt\" DESC", ("space", "Guid"));
        yield return Invites("SpaceInviteByKey", "SELECT * FROM \"SpaceInvites\" WHERE \"SpaceId\" = ?1 AND \"Id\" = ?2 LIMIT 1", ("space", "Guid"), ("invite", "Guid"));
        yield return Invites("SpaceInviteByHash", "SELECT * FROM \"SpaceInvites\" WHERE hex(\"TokenHash\") = ?1 LIMIT 1", ("hash", "string"));

        // The space stream, with the deletion state the caller expects (0 any, 1 not deleted, 2 deleted)
        yield return new QueryDef
        {
            Name = "SpaceStreamWhere",
            RawSql = "SELECT * FROM \"SyncStreams\" WHERE \"Id\" = ?1 AND (?2 = 0 OR (?2 = 1 AND \"DeletedAt\" IS NULL) OR (?2 = 2 AND \"DeletedAt\" IS NOT NULL))",
            Parameters = [("space", "Guid"), ("deletion", "long")],
            Entity = nameof(SyncStream),
        };

        yield return Count("SpaceOwnedCount", "SELECT COUNT(*) AS \"Value\" FROM \"SpaceMembers\" WHERE \"AccountId\" = ?1 AND \"Role\" = 1 AND \"RemovedAt\" IS NULL", ("account", "Guid"));
        yield return Count("SpaceLiveOwnerCount", "SELECT COUNT(*) AS \"Value\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"Role\" = 1 AND \"RemovedAt\" IS NULL", ("space", "Guid"));
        yield return Count("SpaceLivePeopleCount", "SELECT COUNT(*) AS \"Value\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberKind\" = 1 AND \"RemovedAt\" IS NULL", ("space", "Guid"));
        yield return Count("SpaceGitHubLoginTaken", "SELECT EXISTS (SELECT 1 FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" <> ?2 AND \"RemovedAt\" IS NULL AND \"GitHubLogin\" IS NOT NULL AND lower(\"GitHubLogin\") = ?3) AS \"Value\"", ("space", "Guid"), ("except", "Guid"), ("login", "string"));
        yield return Count("SpaceOpenInviteCount", "SELECT COUNT(*) AS \"Value\" FROM \"SpaceInvites\" WHERE \"SpaceId\" = ?1 AND \"RevokedAt\" IS NULL AND (\"ExpiresAt\" IS NULL OR \"ExpiresAt\" > ?2) AND (\"MaxUses\" IS NULL OR \"Uses\" < \"MaxUses\")", ("space", "Guid"), ("now", "long"));
        yield return Count("SpaceEmailInvitesSince", "SELECT COUNT(*) AS \"Value\" FROM \"SpaceInvites\" AS \"i\" WHERE \"i\".\"Email\" IS NOT NULL AND \"i\".\"CreatedAt\" >= ?2 AND EXISTS (SELECT 1 FROM \"SpaceMembers\" AS \"m\" WHERE \"m\".\"SpaceId\" = \"i\".\"SpaceId\" AND \"m\".\"MemberId\" = \"i\".\"CreatedByMemberId\" AND \"m\".\"AccountId\" = ?1)", ("account", "Guid"), ("since", "long"));
        yield return Count("SpaceHasLogin", "SELECT EXISTS (SELECT 1 FROM \"AccountLogins\" WHERE \"AccountId\" = ?1 AND \"Email\" = ?2) AS \"Value\"", ("account", "Guid"), ("email", "string"));
        yield return Count("SpaceMembershipVersionOf", "SELECT \"MembershipVersion\" AS \"Value\" FROM \"Accounts\" WHERE \"Id\" = ?1", ("account", "Guid"));
        yield return Ids("SpaceLiveMemberAccounts", "SELECT \"AccountId\" AS \"Id\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"RemovedAt\" IS NULL AND \"AccountId\" IS NOT NULL", ("space", "Guid"));
        yield return Ids("SpaceUnpurgedKeys", "SELECT \"EntityKey\" AS \"Id\" FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"PurgedAt\" IS NULL", ("stream", "Guid"));

        yield return new QueryDef
        {
            Name = "SpaceGroupsOf",
            RawSql = "SELECT \"Groups\" AS \"Value\" FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'space' LIMIT 1",
            Parameters = [("space", "Guid")],
            RecordName = "TextRow",
            Columns = [("Value", "string?")],
        };
        yield return new QueryDef
        {
            Name = "SpaceWrites",
            RawSql = "SELECT \"ActorId\" AS \"ActorId\", \"Groups\" AS \"Groups\" FROM \"SyncChanges\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'space' AND \"EntityKey\" = ?2 AND \"Op\" = 'upsert' ORDER BY \"Seq\" DESC",
            Parameters = [("space", "Guid"), ("key", "string")],
            RecordName = "ActorGroupsRow",
            Columns = [("ActorId", "string?"), ("Groups", "string")],
        };

        yield return Rows("SpaceLiveContainer", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'container' AND \"EntityKey\" = ?2 AND {Live} LIMIT 1", ("stream", "Guid"), ("key", "string"));
        yield return Rows("SpaceLiveRows", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND {Live}", ("stream", "Guid"));
        yield return Rows("SpaceUnpurgedRows", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"PurgedAt\" IS NULL", ("stream", "Guid"));

        yield return new QueryDef { Name = "SpaceRevokeInvite", RawSql = "UPDATE \"SpaceInvites\" SET \"RevokedAt\" = ?1 WHERE \"Id\" = ?2", Parameters = [("now", "long"), ("invite", "Guid")] };
        yield return new QueryDef { Name = "SpaceBumpMembership", RawSql = "UPDATE \"Accounts\" SET \"MembershipVersion\" = \"MembershipVersion\" + ?1 WHERE \"Id\" = ?2", Parameters = [("by", "long"), ("account", "Guid")] };
    }
}
