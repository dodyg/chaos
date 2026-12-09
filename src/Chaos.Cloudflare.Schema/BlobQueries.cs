using Chaos.Server.Data;

namespace Chaos.Cloudflare.Schema;

/// <summary>The queries of <c>IBlobMeta</c>, <c>IBlobMetaStore</c> and <c>IBlobSession</c> on D1 (CF12): blob rows, uploads, parts, objects, the deletion queue and quota.</summary>
internal static class BlobQueries
{
    /// <summary>True for a blob (aliased <c>b</c>) that a live attachment of its stream names.</summary>
    private const string Referenced =
        "EXISTS (SELECT 1 FROM \"SyncEntities\" AS \"e\" WHERE \"e\".\"StreamId\" = \"b\".\"StreamId\" AND \"e\".\"Kind\" = 'attachment' AND \"e\".\"PurgedAt\" IS NULL AND \"e\".\"MovedTo\" IS NULL "
        + "AND json_extract(\"e\".\"Groups\", '$.deleted.values.DeletedAtUtc') IS NULL AND json_extract(\"e\".\"Groups\", '$.file.values.Sha256') = \"b\".\"Sha256\")";

    private static QueryDef Rows(string name, string entity, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, Entity = entity };

    private static QueryDef Value(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "ValueRow", Columns = [("Value", "long")] };

    private static QueryDef Ids(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "IdRow", Columns = [("Id", "string")] };

    private static QueryDef Exec(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters };

    public static IEnumerable<QueryDef> Define()
    {
        yield return Rows("BlobReadRow", nameof(BlobRow), "SELECT * FROM \"Blobs\" WHERE \"StreamId\" = ?1 AND \"Sha256\" = ?2 LIMIT 1", ("stream", "Guid"), ("sha", "string"));
        yield return Rows("BlobReadableRow", nameof(BlobRow),
            "SELECT * FROM \"Blobs\" AS \"b\" WHERE \"b\".\"StreamId\" = ?1 AND \"b\".\"Sha256\" = ?2 "
            + "AND EXISTS (SELECT 1 FROM \"SpaceMembers\" AS \"m\" JOIN \"SyncStreams\" AS \"s\" ON \"s\".\"Id\" = \"m\".\"SpaceId\" WHERE \"m\".\"SpaceId\" = \"b\".\"StreamId\" AND \"m\".\"AccountId\" = ?3 "
            + "AND \"m\".\"MemberKind\" = 1 AND \"m\".\"RemovedAt\" IS NULL AND \"s\".\"Kind\" = 2 AND \"s\".\"DeletedAt\" IS NULL) AND " + Referenced + " LIMIT 1",
            ("stream", "Guid"), ("sha", "string"), ("account", "Guid"));
        yield return Rows("BlobCustodianBinding", nameof(AttachmentBlobBinding), "SELECT * FROM \"AttachmentBlobBindings\" WHERE \"StreamId\" = ?1 AND \"AttachmentId\" = ?2 AND \"CustodianAccountId\" = ?3 AND \"Sha256\" = ?4 LIMIT 1",
            ("stream", "Guid"), ("attachment", "string"), ("custodian", "Guid"), ("sha", "string"));
        yield return Rows("BlobCustodianBindings", nameof(AttachmentBlobBinding), "SELECT * FROM \"AttachmentBlobBindings\" WHERE \"CustodianAccountId\" = ?1 AND \"Sha256\" = ?2", ("account", "Guid"), ("sha", "string"));
        yield return Value("BlobAccountStorage", "SELECT \"StorageBytes\" AS \"Value\" FROM \"Accounts\" WHERE \"Id\" = ?1", ("account", "Guid"));
        yield return Rows("BlobUploadOf", nameof(BlobUploadRow), "SELECT * FROM \"BlobUploads\" WHERE \"StreamId\" = ?1 AND \"Sha256\" = ?2 LIMIT 1", ("stream", "Guid"), ("sha", "string"));
        yield return Rows("BlobUploadOfAccount", nameof(BlobUploadRow), "SELECT * FROM \"BlobUploads\" WHERE \"StreamId\" = ?1 AND \"AccountId\" = ?2 AND \"Sha256\" = ?3 LIMIT 1", ("stream", "Guid"), ("account", "Guid"), ("sha", "string"));
        yield return Value("BlobPartIndexes", "SELECT \"PartIndex\" AS \"Value\" FROM \"BlobParts\" WHERE \"StreamId\" = ?1 AND \"Sha256\" = ?2 ORDER BY \"PartIndex\"", ("stream", "Guid"), ("sha", "string"));
        yield return Value("BlobHasObject", "SELECT EXISTS (SELECT 1 FROM \"Blobs\" WHERE \"StreamId\" = ?1 AND \"Sha256\" = ?2 AND \"ObjectId\" = ?3) AS \"Value\"", ("stream", "Guid"), ("sha", "string"), ("objectId", "Guid"));

        yield return Exec("BlobRecordPart", "INSERT INTO \"BlobParts\" (\"StreamId\", \"Sha256\", \"PartIndex\", \"ByteSize\") VALUES (?1, ?2, ?3, ?4) ON CONFLICT (\"StreamId\", \"Sha256\", \"PartIndex\") DO UPDATE SET \"ByteSize\" = excluded.\"ByteSize\"",
            ("stream", "Guid"), ("sha", "string"), ("index", "int"), ("size", "int"));
        yield return Exec("BlobTouchUpload", "UPDATE \"BlobUploads\" SET \"UpdatedAt\" = ?1 WHERE \"StreamId\" = ?2 AND \"AccountId\" = ?3 AND \"Sha256\" = ?4", ("now", "long"), ("stream", "Guid"), ("account", "Guid"), ("sha", "string"));
        yield return Exec("BlobDeleteParts", "DELETE FROM \"BlobParts\" WHERE \"StreamId\" = ?1 AND \"Sha256\" = ?2", ("stream", "Guid"), ("sha", "string"));
        yield return Exec("BlobDeleteUpload", "DELETE FROM \"BlobUploads\" WHERE \"AccountId\" = ?1 AND \"StreamId\" = ?2 AND \"Sha256\" = ?3", ("account", "Guid"), ("stream", "Guid"), ("sha", "string"));
        // Quota: a guarded charge that fails the batch (NOT NULL) when the bytes no longer fit.
        yield return Exec("BlobChargeQuota", "UPDATE \"Accounts\" SET \"StorageBytes\" = CASE WHEN \"StorageBytes\" + ?1 <= ?2 THEN \"StorageBytes\" + ?1 ELSE NULL END WHERE \"Id\" = ?3", ("bytes", "long"), ("limit", "long"), ("account", "Guid"));
        yield return Exec("BlobRefundQuota", "UPDATE \"Accounts\" SET \"StorageBytes\" = \"StorageBytes\" - ?1 WHERE \"Id\" = ?2", ("bytes", "long"), ("account", "Guid"));

        // The sweep
        yield return Ids("BlobAccountObjects", "SELECT \"Id\" AS \"Id\" FROM \"BlobObjects\" WHERE \"AccountId\" = ?1", ("account", "Guid"));
        yield return Exec("BlobClearMarks", "UPDATE \"Blobs\" AS \"b\" SET \"UnreferencedSince\" = NULL WHERE \"b\".\"UnreferencedSince\" IS NOT NULL AND " + Referenced);
        yield return Exec("BlobMarkUnreferenced", "UPDATE \"Blobs\" AS \"b\" SET \"UnreferencedSince\" = ?1 WHERE \"b\".\"UnreferencedSince\" IS NULL AND NOT " + Referenced, ("now", "long"));
        yield return new QueryDef
        {
            Name = "BlobExpiredReferences",
            RawSql = "SELECT \"StreamId\", \"Sha256\", \"ObjectId\" FROM \"Blobs\" WHERE \"UnreferencedSince\" IS NOT NULL AND \"UnreferencedSince\" <= ?1",
            Parameters = [("cutoff", "long")],
            RecordName = "BlobRefRow",
            Columns = [("StreamId", "string"), ("Sha256", "string"), ("ObjectId", "string")],
        };
        yield return new QueryDef
        {
            Name = "BlobReferencesToObjects",
            RawSql = "SELECT \"StreamId\", \"Sha256\", \"ObjectId\" FROM \"Blobs\" WHERE \"ObjectId\" IN (SELECT value FROM json_each(?1))",
            Parameters = [("objects", "string")],
            RecordName = "BlobRefRow",
            Columns = [("StreamId", "string"), ("Sha256", "string"), ("ObjectId", "string")],
        };
        yield return Ids("BlobOrphanObjects", "SELECT \"o\".\"Id\" AS \"Id\" FROM \"BlobObjects\" AS \"o\" WHERE NOT EXISTS (SELECT 1 FROM \"Blobs\" AS \"b\" WHERE \"b\".\"ObjectId\" = \"o\".\"Id\")");
        yield return new QueryDef
        {
            Name = "BlobStaleUploads",
            RawSql = "SELECT \"AccountId\", \"StreamId\", \"Sha256\" FROM \"BlobUploads\" WHERE \"UpdatedAt\" <= ?1",
            Parameters = [("staleBefore", "long")],
            RecordName = "StaleUploadRow",
            Columns = [("AccountId", "string"), ("StreamId", "string"), ("Sha256", "string")],
        };
        yield return Rows("BlobDueDeletions", nameof(BlobDeletionRow), "SELECT * FROM \"BlobDeletions\" WHERE \"NotBefore\" <= ?1", ("now", "long"));
        yield return Exec("BlobDeleteStaleReference", "DELETE FROM \"Blobs\" AS \"b\" WHERE \"b\".\"StreamId\" = ?1 AND \"b\".\"Sha256\" = ?2 AND \"b\".\"ObjectId\" = ?3 AND NOT " + Referenced, ("stream", "Guid"), ("sha", "string"), ("objectId", "Guid"));
        yield return Exec("BlobDeleteStaleReferenceBefore", "DELETE FROM \"Blobs\" AS \"b\" WHERE \"b\".\"StreamId\" = ?1 AND \"b\".\"Sha256\" = ?2 AND \"b\".\"ObjectId\" = ?3 AND \"b\".\"UnreferencedSince\" <= ?4 AND NOT " + Referenced,
            ("stream", "Guid"), ("sha", "string"), ("objectId", "Guid"), ("cutoff", "long"));
        yield return Rows("BlobObjectOf", nameof(BlobObjectRow), "SELECT * FROM \"BlobObjects\" WHERE \"Id\" = ?1 LIMIT 1", ("objectId", "Guid"));
        yield return Value("BlobObjectReferenced", "SELECT EXISTS (SELECT 1 FROM \"Blobs\" WHERE \"ObjectId\" = ?1) AS \"Value\"", ("objectId", "Guid"));
    }
}
