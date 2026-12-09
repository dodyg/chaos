using Chaos.Server.Data;

namespace Chaos.Cloudflare.Schema;

/// <summary>The queries of the scheduled jobs (CF15): space purge, change-log pruning and the removal of expired short-lived rows.</summary>
internal static class CronQueries
{
    private static QueryDef Ids(string name, string sql, params (string, string)[] p) => new() { Name = name, RawSql = sql, Parameters = p, RecordName = "IdRow", Columns = [("Id", "string")] };
    private static QueryDef Exec(string name, string sql, params (string, string)[] p) => new() { Name = name, RawSql = sql, Parameters = p };

    public static IEnumerable<QueryDef> Define()
    {
        yield return Ids("CronDueSpaces", "SELECT \"Id\" FROM \"SyncStreams\" WHERE \"Kind\" = 2 AND \"DeletedAt\" IS NOT NULL AND \"PurgeAfter\" IS NOT NULL AND \"PurgeAfter\" <= ?1", ("now", "long"));
        yield return Ids("CronObjectsOf", "SELECT DISTINCT \"ObjectId\" AS \"Id\" FROM \"Blobs\" WHERE \"StreamId\" IN (SELECT value FROM json_each(?1))", ("streams", "string"));
        yield return new QueryDef
        {
            Name = "CronUploadsOf", RawSql = "SELECT \"AccountId\", \"StreamId\", \"Sha256\" FROM \"BlobUploads\" WHERE \"StreamId\" IN (SELECT value FROM json_each(?1))", Parameters = [("streams", "string")],
            RecordName = "StaleUploadRow", Columns = [("AccountId", "string"), ("StreamId", "string"), ("Sha256", "string")],
        };
        yield return Exec("CronDeleteStreams", "DELETE FROM \"SyncStreams\" WHERE \"Id\" IN (SELECT value FROM json_each(?1))", ("streams", "string"));

        // Pruning: the high-water mark first (it reads the rows the second statement deletes), both in one batch.
        yield return Exec("CronPruneMark", "UPDATE \"SyncStreams\" SET \"ChangesPrunedThroughSeq\" = max(\"ChangesPrunedThroughSeq\", (SELECT max(\"c\".\"Seq\") FROM \"SyncChanges\" AS \"c\" WHERE \"c\".\"StreamId\" = \"SyncStreams\".\"Id\" AND \"c\".\"CreatedAt\" < ?1)) "
            + "WHERE EXISTS (SELECT 1 FROM \"SyncChanges\" AS \"c\" WHERE \"c\".\"StreamId\" = \"SyncStreams\".\"Id\" AND \"c\".\"CreatedAt\" < ?1)", ("cutoff", "long"));
        yield return Exec("CronPruneChanges", "DELETE FROM \"SyncChanges\" WHERE \"CreatedAt\" < ?1", ("cutoff", "long"));

        // Short-lived rows past their time.
        yield return Exec("CronDeleteEmailCodes", "DELETE FROM \"EmailCodes\" WHERE \"ExpiresAt\" < ?1", ("now", "long"));
        yield return Exec("CronDeleteOAuthTokens", "DELETE FROM \"OAuthTokens\" WHERE \"ExpiresAt\" < ?1", ("now", "long"));
        yield return Exec("CronDeleteUnusedGrants", "DELETE FROM \"OAuthAuthorizations\" WHERE \"CodeHash\" IS NOT NULL AND \"CodeExpiresAt\" < ?1 AND NOT EXISTS (SELECT 1 FROM \"OAuthTokens\" AS \"t\" WHERE \"t\".\"AuthorizationId\" = \"OAuthAuthorizations\".\"Id\")", ("now", "long"));
        yield return Exec("CronDeleteDeletedTokens", "DELETE FROM \"DeletedTokens\" WHERE \"ExpiresAt\" < ?1", ("now", "long"));
        yield return Exec("CronDeleteWebSessions", "DELETE FROM \"WebSessions\" WHERE \"ExpiresAt\" < ?1", ("now", "long"));
        yield return Exec("CronDeletePendingLinks", "DELETE FROM \"PendingLinks\" WHERE \"ExpiresAt\" < ?1", ("now", "long"));
        yield return Exec("CronDeleteStreamLeases", "DELETE FROM \"StreamLeases\" WHERE \"ExpiresAt\" < ?1", ("now", "long"));
    }
}
