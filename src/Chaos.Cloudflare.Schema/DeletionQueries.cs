using Chaos.Server.Data;

namespace Chaos.Cloudflare.Schema;

/// <summary>The queries of <c>IAccountDeletionSession</c> on D1 (CF13). The deletes rely on the schema's cascades (streams, devices, logins, agents, OAuth grants, web sessions).</summary>
internal static class DeletionQueries
{
    private static QueryDef Ids(string name, string sql, params (string, string)[] p) => new() { Name = name, RawSql = sql, Parameters = p, RecordName = "IdRow", Columns = [("Id", "string")] };

    public static IEnumerable<QueryDef> Define()
    {
        yield return Ids("DeletionMemberSpaceIds", "SELECT DISTINCT \"SpaceId\" AS \"Id\" FROM \"SpaceMembers\" WHERE \"AccountId\" = ?1 ORDER BY \"SpaceId\"", ("account", "Guid"));
        yield return new QueryDef { Name = "DeletionPersonMemberships", RawSql = "SELECT * FROM \"SpaceMembers\" WHERE \"AccountId\" = ?1 AND \"MemberKind\" = 1 ORDER BY \"SpaceId\", \"MemberId\"", Parameters = [("account", "Guid")], Entity = nameof(SpaceMember) };
        yield return new QueryDef { Name = "DeletionLivePeers", RawSql = "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"RemovedAt\" IS NULL AND \"AccountId\" <> ?2", Parameters = [("space", "Guid"), ("except", "Guid")], Entity = nameof(SpaceMember) };
        yield return new QueryDef
        {
            Name = "DeletionUploadsInStream", RawSql = "SELECT \"AccountId\", \"StreamId\", \"Sha256\" FROM \"BlobUploads\" WHERE \"StreamId\" = ?1", Parameters = [("stream", "Guid")],
            RecordName = "StaleUploadRow", Columns = [("AccountId", "string"), ("StreamId", "string"), ("Sha256", "string")],
        };
        yield return new QueryDef { Name = "DeletionDeleteStream", RawSql = "DELETE FROM \"SyncStreams\" WHERE \"Id\" = ?1", Parameters = [("stream", "Guid")] };
        yield return new QueryDef { Name = "DeletionDeleteEmailCodes", RawSql = "DELETE FROM \"EmailCodes\" WHERE \"Email\" = ?1", Parameters = [("email", "string")] };
        yield return new QueryDef { Name = "DeletionRememberTokens", RawSql = "INSERT OR IGNORE INTO \"DeletedTokens\" (\"TokenHash\", \"ExpiresAt\") SELECT \"t\".\"TokenHash\", \"t\".\"ExpiresAt\" FROM \"OAuthTokens\" AS \"t\" JOIN \"OAuthAuthorizations\" AS \"a\" ON \"a\".\"Id\" = \"t\".\"AuthorizationId\" WHERE \"a\".\"AccountId\" = ?1 AND \"t\".\"Kind\" = 'access'", Parameters = [("account", "Guid")] };
        yield return new QueryDef { Name = "DeletionTokenRemembered", RawSql = "SELECT EXISTS (SELECT 1 FROM \"DeletedTokens\" WHERE \"TokenHash\" = ?1 AND \"ExpiresAt\" > ?2) AS \"Value\"", Parameters = [("hash", "string"), ("now", "long")], RecordName = "ValueRow", Columns = [("Value", "long")] };
        yield return new QueryDef { Name = "DeletionDeleteAccount", RawSql = "DELETE FROM \"Accounts\" WHERE \"Id\" = ?1", Parameters = [("account", "Guid")] };
    }
}
