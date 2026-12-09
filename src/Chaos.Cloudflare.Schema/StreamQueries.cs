using Chaos.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Cloudflare.Schema;

/// <summary>The queries of <c>ISyncStreamStore</c> and <c>ISyncReadStore</c> (the sync push and pull ports).</summary>
internal static class StreamQueries
{
    public static IEnumerable<QueryDef> Define(D1SchemaContext db)
    {
        Guid stream = Guid.Empty;
        Guid account = Guid.Empty;
        Guid device = Guid.Empty;
        Guid member = Guid.Empty;
        string kind = "";
        string key = "";
        string suffix = "";
        string afterKey = "";
        long after = 0;
        int take = 0;

        yield return new QueryDef
        {
            Name = "FindEntity",
            Query = db.SyncEntities.Where(e => e.AccountId == stream && e.Kind == kind && e.EntityKey == key),
            Parameters = [("stream", "Guid"), ("kind", "string"), ("key", "string")],
            Entity = nameof(SyncEntityRow),
        };
        yield return new QueryDef
        {
            Name = "FindStream",
            Query = db.SyncStreams.Where(s => s.Id == stream),
            Parameters = [("stream", "Guid")],
            Entity = nameof(SyncStream),
        };
        yield return new QueryDef
        {
            Name = "LiveEntities",
            Query = db.SyncEntities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null),
            Parameters = [("stream", "Guid"), ("kind", "string")],
            Entity = nameof(SyncEntityRow),
        };
        yield return new QueryDef
        {
            Name = "LiveEntitiesBySuffix",
            Query = db.SyncEntities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null && e.EntityKey.EndsWith(suffix)),
            Parameters = [("stream", "Guid"), ("kind", "string"), ("suffix", "string")],
            Entity = nameof(SyncEntityRow),
        };
        yield return new QueryDef
        {
            Name = "DeviceBelongsTo",
            Query = db.Devices.Where(d => d.Id == device && d.AccountId == account).Select(d => new LongValue { Value = 1 }),
            Parameters = [("device", "Guid"), ("account", "Guid")],
            RecordName = "FlagRow",
            Columns = [("Value", "long")],
        };
        yield return new QueryDef
        {
            Name = "IsLiveEditor",
            Query = db.SpaceMembers.Where(m => m.SpaceId == stream && m.MemberId == member && m.RemovedAt == null
                && m.MemberKind == SpaceMember.PersonKind && (m.Role == SpaceMember.OwnerRole || m.Role == SpaceMember.EditorRole))
                .Select(m => new LongValue { Value = 1 }),
            Parameters = [("stream", "Guid"), ("member", "Guid")],
            RecordName = "FlagRow",
            Columns = [("Value", "long")],
        };
        yield return new QueryDef
        {
            Name = "PrunedThrough",
            Query = db.SyncStreams.Where(s => s.Id == stream).Select(s => new LongValue { Value = s.ChangesPrunedThroughSeq }),
            Parameters = [("stream", "Guid")],
            RecordName = "ValueRow",
            Columns = [("Value", "long")],
        };
        yield return new QueryDef
        {
            Name = "NextSeq",
            Query = db.SyncStreams.Where(s => s.Id == stream).Select(s => new LongValue { Value = s.NextSeq }),
            Parameters = [("stream", "Guid")],
            RecordName = "ValueRow",
            Columns = [("Value", "long")],
        };
        yield return new QueryDef
        {
            Name = "ChangesAfter",
            Query = db.SyncChanges.Where(c => c.AccountId == stream && c.Seq > after).OrderBy(c => c.Seq).Take(take),
            Parameters = [("stream", "Guid"), ("after", "long"), ("take", "int")],
            Entity = nameof(SyncChangeRow),
            TakeParameter = "take",
        };
        yield return new QueryDef
        {
            Name = "SnapshotRows",
            Query = db.SyncEntities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null)
                .OrderBy(e => e.EntityKey).Take(take),
            Parameters = [("stream", "Guid"), ("kind", "string"), ("take", "int")],
            Entity = nameof(SyncEntityRow),
            TakeParameter = "take",
        };
        yield return new QueryDef
        {
            Name = "SnapshotRowsAfter",
            Query = db.SyncEntities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null && e.EntityKey.CompareTo(afterKey) > 0)
                .OrderBy(e => e.EntityKey).Take(take),
            Parameters = [("stream", "Guid"), ("kind", "string"), ("afterKey", "string"), ("take", "int")],
            Entity = nameof(SyncEntityRow),
            TakeParameter = "take",
        };
        yield return new QueryDef
        {
            Name = "LiveStreamsIn",
            RawSql = "SELECT * FROM \"SyncStreams\" WHERE \"Id\" IN (SELECT value FROM json_each(?1)) AND \"DeletedAt\" IS NULL ORDER BY \"Id\"",
            Parameters = [("streams", "string")],
            Entity = nameof(SyncStream),
        };
    }
}
