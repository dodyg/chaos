using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

/// <summary>
/// <see cref="IWebWriteStore"/> on D1: the web read queries plus the ten the writes add. D1 has no row lock, so the web device "lock" is a check; the
/// write's order against a sign-out comes from the push's guarded batch and the account's Durable Object.
/// </summary>
internal sealed class D1WebWriteStore(CfD1Database database) : D1WebReadStore(database), IWebWriteStore
{
    private readonly CfD1Database db = database;

    private async Task<bool> Flag(CfD1PreparedStatement statement) =>
        (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.FlagRow) is [{ Value: not 0 }];

    public Task<bool> LockWebDeviceAsync(Guid deviceId, Guid accountId, string platform, CancellationToken ct) =>
        Flag(D1Queries.WebDeviceActiveStatement(db, deviceId, accountId, platform));

    public Task<List<SyncEntityRow>> EntityRowsAsync(IReadOnlyCollection<Guid> streams, string kind, string key, int limit, CancellationToken ct) =>
        Many(D1Queries.WebEntityRowsStatement(db, Json(streams), kind, key, limit));

    public Task<SyncEntityRow?> LiveEntityAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        One(D1Queries.WebLiveEntityStatement(db, stream, kind, key));

    public async Task<bool> ChangeLoggedAsync(IReadOnlyCollection<Guid> streams, Guid changeId, CancellationToken ct) =>
        (await D1Queries.LoggedStreamStatement(db, Json(streams), changeId).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Count > 0;

    public Task<bool> EntityExistsAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        Flag(D1Queries.WebEntityExistsStatement(db, stream, kind, key));

    public Task<bool> PurgedDayRowExistsAsync(Guid account, string[] keys, CancellationToken ct) =>
        Flag(D1Queries.WebPurgedDayRowExistsStatement(db, account, Json(keys)));

    public async Task<SpaceMember?> MemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        (await D1Queries.WebMemberStatement(db, spaceId, memberId).AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1).Select(ToMember).FirstOrDefault();

    public async Task<List<Guid>> LiveEditorIdsAsync(Guid spaceId, CancellationToken ct) =>
        [.. (await D1Queries.WebLiveEditorIdsStatement(db, spaceId).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];

    public Task<List<SyncEntityRow>> PadRowsAsync(Guid account, CancellationToken ct) => Many(D1Queries.WebPadRowsStatement(db, account));

    public Task<SyncEntityRow?> DailyPageAsync(Guid account, string spaceKey, string date, CancellationToken ct) =>
        One(D1Queries.WebDailyPageStatement(db, account, spaceKey, date));
}

/// <summary>A clock newer than every stored group of an entity, read from committed rows (the push re-reads and retries when it loses a race).</summary>
internal sealed class D1HlcSource(CfD1Database db, TimeProvider clock) : IHlcSource
{
    public async Task<Hlc> NextHlcAsync(Guid streamId, string kind, string key, CancellationToken ct)
    {
        var entity = await new D1WebWriteStore(db).EntityRowsAsync([streamId], kind, key, 1, ct);
        var hybrid = new HybridClock(ServerChangeWriter.DeviceId, clock);
        if (entity.Count > 0)
        {
            var clocks = SyncJson.ReadGroups(entity[0].Groups).Values.Select(group => group.Hlc).ToList();
            if (clocks.Count > 0)
            {
                hybrid.Receive(clocks.Max());
            }
        }

        return hybrid.TickLocal();
    }
}
