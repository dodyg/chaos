using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

/// <summary><see cref="ISyncReadStore"/> on D1: pull and snapshot read the change log and entity rows directly.</summary>
internal sealed class D1SyncReadStore(CfD1Database db) : ISyncReadStore
{
    public static SyncStream ToStream(SyncStreamD1 row) => new()
    {
        Id = Guid.Parse(row.Id), Kind = (short)row.Kind, AccountId = row.AccountId is null ? null : Guid.Parse(row.AccountId),
        SpaceId = row.SpaceId is null ? null : Guid.Parse(row.SpaceId), NextSeq = row.NextSeq, ChangesPrunedThroughSeq = row.ChangesPrunedThroughSeq,
        CreatedAt = D1Convert.At(row.CreatedAt), DeletedAt = D1Convert.At(row.DeletedAt), PurgeAfter = D1Convert.At(row.PurgeAfter),
    };

    public static SyncChangeRow ToChange(SyncChangeRowD1 row) => new()
    {
        AccountId = Guid.Parse(row.StreamId), Seq = row.Seq, ChangeId = Guid.Parse(row.ChangeId), Kind = row.Kind, EntityKey = row.EntityKey, Op = row.Op,
        Groups = row.Groups, OriginDevice = row.OriginDevice is null ? null : Guid.Parse(row.OriginDevice), ActorId = row.ActorId is null ? null : Guid.Parse(row.ActorId),
        PreviousGroups = row.PreviousGroups, CreatedAt = D1Convert.At(row.CreatedAt),
    };

    private readonly D1WebReadStore _members = new(db);

    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) => _members.MembershipVersionAsync(accountId, ct);

    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) => _members.MemberRolesAsync(accountId, ct);

    private async Task<long?> Value(CfD1PreparedStatement statement) =>
        (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.ValueRow) is { Count: > 0 } rows ? rows[0].Value : null;

    public async Task<long> PrunedThroughAsync(Guid stream, CancellationToken ct) => await Value(D1Queries.PrunedThroughStatement(db, stream)) ?? 0;

    public async Task<long> NextSeqAsync(Guid stream, CancellationToken ct) => await Value(D1Queries.NextSeqStatement(db, stream)) ?? 1;

    public async Task<List<SyncChangeRow>> ChangesAfterAsync(Guid stream, long after, int take, CancellationToken ct) =>
        [.. (await D1Queries.ChangesAfterStatement(db, stream, after, take).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncChangeRowD1).Select(ToChange)];

    public async Task<List<SyncEntityRow>> SnapshotRowsAsync(Guid stream, string kind, string? afterKey, int take, CancellationToken ct) =>
        [.. (await (afterKey is null ? D1Queries.SnapshotRowsStatement(db, stream, kind, take) : D1Queries.SnapshotRowsAfterStatement(db, stream, kind, afterKey, take)).AllAsync())
            .DeserializeResults(D1JsonContext.Default.SyncEntityRowD1).Select(D1WebReadStore.ToRow)];

    public async Task<List<SyncStream>> LiveStreamsAsync(Guid[] ids, CancellationToken ct) =>
        [.. (await D1Queries.LiveStreamsInStatement(db, JsonSerializer.Serialize(ids.Select(id => id.ToString("D")).ToArray(), WorkerJsonContext.Default.StringArray)).AllAsync())
            .DeserializeResults(D1JsonContext.Default.SyncStreamD1).Select(ToStream)];

    // The change log is pruned by the scheduled job (Jobs/CronJobs.cs), not by a request.
    public async Task<long> PruneChangesAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        var at = D1Convert.Ms(cutoff);
        var results = await db.BatchAsync([D1Queries.CronPruneMarkStatement(db, at), D1Queries.CronPruneChangesStatement(db, at)]);
        return results[1].Meta.Changes;
    }
}

/// <summary><see cref="ICalendarCacheStore"/> on D1: one guarded upsert, so no unit of work is needed around it.</summary>
internal sealed class D1CalendarCacheStore(CfD1Database db) : ICalendarCacheStore
{
    public Task<T> RunAsync<T>(Func<ICalendarCacheSession, Task<T>> work, CancellationToken ct) => work(new Session(db));

    private sealed class Session(CfD1Database db) : ICalendarCacheSession
    {
        public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => new D1AccountStore(db).FindLiveAsync(accountId, ct);

        public async Task<SyncEntityRow?> FindSourceAsync(Guid accountId, string sourceId, CancellationToken ct) =>
            (await D1Queries.FindEntityStatement(db, accountId, "calendar_source", sourceId).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncEntityRowD1)
                .Where(row => row.PurgedAt is null).Select(D1WebReadStore.ToRow).FirstOrDefault();

        public async Task UpsertCacheAsync(Guid accountId, string sourceId, string json, DateTimeOffset now, CancellationToken ct) =>
            await D1Queries.UpsertCalendarCacheStatement(db, accountId, sourceId, json, D1Convert.Ms(now)).RunAsync();

        public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
