using Chaos.Server.Ports;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Data;

/// <summary>EF Core / PostgreSQL adapter for <see cref="IWebReadStore"/>: the JSON group filters run in SQL.</summary>
public sealed class EfWebReadStore(ChaosDbContext db) : IWebWriteStore
{
    public async Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) =>
        await db.Accounts.AsNoTracking().Where(a => a.Id == accountId && a.DeletedAt == null)
            .Select(a => (long?)a.MembershipVersion).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) =>
        await db.SpaceMembers.AsNoTracking()
            .Where(m => m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt == null
                && db.SyncStreams.Any(s => s.Id == m.SpaceId && s.Kind == SyncStream.SpaceKind && s.DeletedAt == null))
            .ToDictionaryAsync(m => m.SpaceId, m => m.Role, ct);

    public Task<Account?> FindLiveAccountAsync(Guid accountId, CancellationToken ct) =>
        db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, ct);

    private IQueryable<SyncEntityRow> Rows(IReadOnlyCollection<Guid> streams, string kind, bool includeMoved)
    {
        var ids = streams.ToArray();
        var query = db.SyncEntities.AsNoTracking().Where(e => ids.Contains(e.AccountId) && e.Kind == kind && e.PurgedAt == null);
        return includeMoved ? query : query.Where(e => e.MovedTo == null);
    }

    public Task<List<SyncEntityRow>> EntitiesAsync(IReadOnlyCollection<Guid> streams, string kind, bool includeMoved, CancellationToken ct) =>
        Rows(streams, kind, includeMoved).ToListAsync(ct);

    public Task<List<SyncEntityRow>> EntitiesOfKindsAsync(IReadOnlyCollection<Guid> streams, IReadOnlyCollection<string> kinds, CancellationToken ct)
    {
        var ids = streams.ToArray();
        var wanted = kinds.ToArray();
        return db.SyncEntities.AsNoTracking()
            .Where(row => ids.Contains(row.AccountId) && wanted.Contains(row.Kind) && row.PurgedAt == null && row.MovedTo == null).ToListAsync(ct);
    }

    public Task<SyncEntityRow?> EntityAsync(IReadOnlyCollection<Guid> streams, string kind, string key, bool includeMoved, CancellationToken ct) =>
        Rows(streams, kind, includeMoved).OrderBy(row => row.AccountId).FirstOrDefaultAsync(row => row.EntityKey == key, ct);

    public Task<List<SyncEntityRow>> SearchAsync(IReadOnlyCollection<Guid> streams, string query, CancellationToken ct)
    {
        var ids = streams.ToArray();
        return db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities"
            WHERE "StreamId" = ANY({ids}) AND "Kind" IN ('task', 'pad', 'page') AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'deleted' -> 'values' ->> 'DeletedAtUtc' IS NULL
              AND (strpos(lower(coalesce("Groups" -> 'title' -> 'values' ->> 'Title', '')), lower({query})) > 0
                OR strpos(lower(coalesce("Groups" -> 'notes' -> 'values' ->> 'Notes', '')), lower({query})) > 0
                OR strpos(lower(coalesce("Groups" -> 'text' -> 'values' ->> 'RawMarkdown', '')), lower({query})) > 0)
            ORDER BY "StreamId", "Kind", "EntityKey"
            """).AsNoTracking().ToListAsync(ct);
    }

    public Task<List<SyncEntityRow>> TasksByKeysAsync(IReadOnlyCollection<Guid> streams, string[] keys, CancellationToken ct)
    {
        var ids = streams.ToArray();
        return db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups" - 'notes' AS "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities"
            WHERE "StreamId" = ANY({ids}) AND "Kind" = 'task' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "EntityKey" = ANY({keys})
            """).AsNoTracking().ToListAsync(ct);
    }

    public Task<List<SyncEntityRow>> TasksInContainerAsync(IReadOnlyCollection<Guid> streams, string containerKey, CancellationToken ct)
    {
        var ids = streams.ToArray();
        return db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups" - 'notes' AS "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities"
            WHERE "StreamId" = ANY({ids}) AND "Kind" = 'task' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'deleted' -> 'values' ->> 'DeletedAtUtc' IS NULL
              AND "Groups" -> 'place' -> 'values' ->> 'ContainerId' = {containerKey}
            """).AsNoTracking().ToListAsync(ct);
    }

    public Task<List<SyncEntityRow>> TasksBetweenAsync(IReadOnlyCollection<Guid> streams, string first, string last, string[]? orKeys, CancellationToken ct)
    {
        var ids = streams.ToArray();
        if (orKeys is null)
        {
            return db.SyncEntities.FromSqlInterpolated($"""
                SELECT "StreamId", "Kind", "EntityKey", "Groups" - 'notes' AS "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
                FROM "SyncEntities" WHERE "StreamId" = ANY({ids}) AND "Kind" = 'task'
                  AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
                  AND ("Groups" -> 'planned' -> 'values' ->> 'PlannedDate' BETWEEN {first} AND {last}
                    OR "Groups" -> 'due' -> 'values' ->> 'DueDate' BETWEEN {first} AND {last})
                """).AsNoTracking().ToListAsync(ct);
        }

        return db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups" - 'notes' AS "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities" WHERE "StreamId" = ANY({ids}) AND "Kind" = 'task'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND
              ("EntityKey" = ANY({orKeys})
              OR "Groups" -> 'planned' -> 'values' ->> 'PlannedDate' BETWEEN {first} AND {last}
              OR "Groups" -> 'due' -> 'values' ->> 'DueDate' BETWEEN {first} AND {last})
            """).AsNoTracking().ToListAsync(ct);
    }

    public Task<List<SyncEntityRow>> AssigneeRowsAsync(Guid spaceId, string[] taskKeys, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities"
            WHERE "StreamId" = {spaceId} AND "Kind" = 'task_assignee' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND split_part("EntityKey", '|', 1) = ANY({taskKeys})
            """).AsNoTracking().ToListAsync(ct);

    public Task<List<SpaceMember>> MembersAsync(IReadOnlyCollection<Guid> spaceIds, CancellationToken ct)
    {
        var ids = spaceIds.ToArray();
        return db.SpaceMembers.AsNoTracking().Where(m => ids.Contains(m.SpaceId)).ToListAsync(ct);
    }

    public Task<List<SyncEntityRow>> DiaryRowsAsync(Guid stream, string taskKey, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities"
            WHERE "StreamId" = {stream} AND "Kind" = 'diary_entry' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'TaskId' = {taskKey}
            """).AsNoTracking().ToListAsync(ct);

    public Task<List<SyncEntityRow>> SubtaskRowsAsync(Guid stream, string taskKey, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities"
            WHERE "StreamId" = {stream} AND "Kind" = 'subtask' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'TaskId' = {taskKey}
            """).AsNoTracking().ToListAsync(ct);

    public Task<List<SyncEntityRow>> DiaryBetweenAsync(Guid stream, string author, string from, string before, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities"
            WHERE "StreamId" = {stream} AND "Kind" = 'diary_entry' AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'AuthorProfileId' = {author}
              AND ("Groups" -> 'create' -> 'values' ->> 'EntryAtUtc') COLLATE "C" >= {from}
              AND ("Groups" -> 'create' -> 'values' ->> 'EntryAtUtc') COLLATE "C" < {before}
            """).AsNoTracking().ToListAsync(ct);

    public Task<List<SyncEntityRow>> OccurrencesInSeriesAsync(Guid stream, string seriesId, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {stream} AND "Kind" = 'recurrence_occurrence'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND "Groups" -> 'create' -> 'values' ->> 'SeriesId' = {seriesId}
            """).AsNoTracking().ToListAsync(ct);

    public Task<SyncEntityRow?> DayPlanAsync(Guid account, string profile, string day, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities"
            WHERE "StreamId" = {account} AND "Kind" = 'day_plan' AND "PurgedAt" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'ProfileId' = {profile}
              AND "Groups" -> 'create' -> 'values' ->> 'LocalDate' = {day}
            ORDER BY "EntityKey" LIMIT 1
            """).AsNoTracking().FirstOrDefaultAsync(ct);

    public Task<List<SyncEntityRow>> DayPlanItemsAsync(Guid account, string planKey, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities"
            WHERE "StreamId" = {account} AND "Kind" = 'day_plan_item' AND "PurgedAt" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'DayPlanId' = {planKey}
            ORDER BY "EntityKey"
            """).AsNoTracking().ToListAsync(ct);

    public Task<SyncEntityRow?> ConfirmedWeekAsync(Guid account, string profile, string earliest, string day, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities"
            WHERE "StreamId" = {account} AND "Kind" = 'week_plan' AND "PurgedAt" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'ProfileId' = {profile}
              AND "Groups" -> 'state' -> 'values' ->> 'State' = '1'
              AND "Groups" -> 'create' -> 'values' ->> 'WeekStartDate' BETWEEN {earliest} AND {day}
            ORDER BY "Groups" -> 'create' -> 'values' ->> 'WeekStartDate' DESC, "EntityKey" LIMIT 1
            """).AsNoTracking().FirstOrDefaultAsync(ct);

    public Task<List<SyncEntityRow>> WeekAssignmentsAsync(Guid account, string weekKey, string? placementDay, CancellationToken ct)
    {
        if (placementDay is not null)
        {
            return db.SyncEntities.FromSqlInterpolated($"""
                SELECT * FROM "SyncEntities"
                WHERE "StreamId" = {account} AND "Kind" = 'week_assignment' AND "PurgedAt" IS NULL
                  AND "Groups" -> 'create' -> 'values' ->> 'WeekPlanId' = {weekKey}
                  AND "Groups" -> 'placement' -> 'values' ->> 'LocalDate' = {placementDay}
                ORDER BY "EntityKey"
                """).AsNoTracking().ToListAsync(ct);
        }

        return db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {account} AND "Kind" = 'week_assignment'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND "Groups" -> 'create' -> 'values' ->> 'WeekPlanId' = {weekKey}
            """).AsNoTracking().ToListAsync(ct);
    }

    public Task<List<SyncEntityRow>> DelegationRowsAsync(Guid stream, string taskKey, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {stream} AND "Kind" = 'task_delegation'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND "Groups" -> 'create' -> 'values' ->> 'TaskId' = {taskKey}
            """).AsNoTracking().ToListAsync(ct);

    public Task<List<SyncEntityRow>> AttachmentsOwnedByAsync(Guid stream, string ownerKey, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {stream} AND "Kind" = 'attachment'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND "Groups" -> 'create' -> 'values' ->> 'OwnerId' = {ownerKey}
            """).AsNoTracking().ToListAsync(ct);

    public async Task<bool> LockWebDeviceAsync(Guid deviceId, Guid accountId, string platform, CancellationToken ct) =>
        await db.Devices.FromSqlInterpolated($"""
            SELECT * FROM "Devices" WHERE "Id" = {deviceId} AND "AccountId" = {accountId}
              AND "Platform" = {platform} AND "RevokedAt" IS NULL FOR UPDATE
            """).AsNoTracking().FirstOrDefaultAsync(ct) is not null;

    public Task<List<SyncEntityRow>> EntityRowsAsync(IReadOnlyCollection<Guid> streams, string kind, string key, int limit, CancellationToken ct)
    {
        var ids = streams.ToArray();
        return db.SyncEntities.AsNoTracking().Where(e => ids.Contains(e.AccountId) && e.Kind == kind && e.EntityKey == key)
            .Take(limit).ToListAsync(ct);
    }

    public Task<SyncEntityRow?> LiveEntityAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().SingleOrDefaultAsync(row => row.AccountId == stream && row.Kind == kind
            && row.EntityKey == key && row.PurgedAt == null && row.MovedTo == null, ct);

    public Task<bool> ChangeLoggedAsync(IReadOnlyCollection<Guid> streams, Guid changeId, CancellationToken ct)
    {
        var ids = streams.ToArray();
        return db.SyncChanges.AnyAsync(row => ids.Contains(row.AccountId) && row.ChangeId == changeId, ct);
    }

    public Task<bool> EntityExistsAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().AnyAsync(row => row.AccountId == stream && row.Kind == kind && row.EntityKey == key, ct);

    public Task<bool> PurgedDayRowExistsAsync(Guid account, string[] keys, CancellationToken ct) =>
        db.SyncEntities.AnyAsync(row => row.AccountId == account && row.PurgedAt != null
            && (row.Kind == "day_plan" || row.Kind == "day_plan_item") && keys.Contains(row.EntityKey), ct);

    public Task<SpaceMember?> MemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().SingleOrDefaultAsync(member => member.SpaceId == spaceId && member.MemberId == memberId, ct);

    public Task<List<Guid>> LiveEditorIdsAsync(Guid spaceId, CancellationToken ct) =>
        db.SpaceMembers.AsNoTracking().Where(member => member.SpaceId == spaceId && member.RemovedAt == null
            && member.MemberKind == SpaceMember.PersonKind && (member.Role == SpaceMember.OwnerRole || member.Role == SpaceMember.EditorRole))
            .Select(member => member.MemberId).ToListAsync(ct);

    public Task<List<SyncEntityRow>> PadRowsAsync(Guid account, CancellationToken ct) =>
        db.SyncEntities.AsNoTracking().Where(row => row.AccountId == account && row.Kind == "pad").ToListAsync(ct);

    public Task<SyncEntityRow?> DailyPageAsync(Guid account, string spaceKey, string date, CancellationToken ct) =>
        db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {account} AND "Kind" = 'page'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND "Groups" -> 'create' -> 'values' ->> 'SpaceId' = {spaceKey}
              AND "Groups" -> 'create' -> 'values' ->> 'DailyDate' = {date}
            ORDER BY ("Groups" -> 'deleted' -> 'values' ->> 'DeletedAtUtc' IS NOT NULL), "EntityKey" LIMIT 1
            """).AsNoTracking().FirstOrDefaultAsync(ct);
}
