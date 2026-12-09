using Chaos.Server.Ports;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Data;

/// <summary>EF Core adapter for <see cref="ISyncStreamStore"/>: the context's change tracker is the unit of work.</summary>
public sealed class EfSyncStreamStore(ChaosDbContext db) : ISyncStreamStore
{
    public async Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        await db.SyncEntities.FindAsync([stream, kind, key], ct);

    public async Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) =>
        (await db.SyncStreams.Where(s => s.Id == id).ToListAsync(ct)).Single();

    public void AddEntity(SyncEntityRow row) => db.SyncEntities.Add(row);

    public void AddChange(SyncChangeRow row) => db.SyncChanges.Add(row);

    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct)
    {
        var rows = db.SyncEntities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null);
        return (keySuffix is null ? rows : rows.Where(e => e.EntityKey.EndsWith(keySuffix))).ToListAsync(ct);
    }

    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) =>
        db.Devices.AsNoTracking().AnyAsync(d => d.Id == deviceId && d.AccountId == accountId, ct);

    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        db.SpaceMembers.AnyAsync(m => m.SpaceId == spaceId && m.MemberId == memberId && m.RemovedAt == null
            && m.MemberKind == SpaceMember.PersonKind && (m.Role == SpaceMember.OwnerRole || m.Role == SpaceMember.EditorRole), ct);
}
