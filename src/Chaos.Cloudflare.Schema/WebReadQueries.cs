using Chaos.Server.Data;

namespace Chaos.Cloudflare.Schema;

/// <summary>
/// The queries behind <c>IWebReadStore</c> on D1. A list of streams or keys is one JSON array of text (<c>?1</c>) read with
/// <c>json_each</c>, since D1 has no array parameter. The group filters are the SQLite form of the PostgreSQL ones in
/// <c>EfWebReadStore</c>; text search folds case for ASCII only (SQLite's <c>lower</c>).
/// </summary>
internal static class WebReadQueries
{
    private const string Cols = "\"StreamId\", \"Kind\", \"EntityKey\", \"Groups\", \"LastSeq\", \"MovedTo\", \"PurgedAt\", \"UpdatedAt\"";

    /// <summary>Columns with the notes group left out, as the task queries of the PostgreSQL store do.</summary>
    private const string ColsNoNotes = "\"StreamId\", \"Kind\", \"EntityKey\", json_remove(\"Groups\", '$.notes') AS \"Groups\", \"LastSeq\", \"MovedTo\", \"PurgedAt\", \"UpdatedAt\"";

    private const string InStreams = "\"StreamId\" IN (SELECT value FROM json_each(?1))";
    private const string Live = "\"PurgedAt\" IS NULL AND \"MovedTo\" IS NULL";
    private const string NotDeleted = "json_extract(\"Groups\", '$.deleted.values.DeletedAtUtc') IS NULL";

    private static string V(string group, string field) => $"json_extract(\"Groups\", '$.{group}.values.{field}')";

    private static QueryDef Rows(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, Entity = nameof(SyncEntityRow) };

    private static QueryDef Flag(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "FlagRow", Columns = [("Value", "long")] };

    private static QueryDef Ids(string name, string sql, params (string, string)[] parameters) =>
        new() { Name = name, RawSql = sql, Parameters = parameters, RecordName = "IdRow", Columns = [("Id", "string")] };

    public static IEnumerable<QueryDef> Define()
    {
        // What the web writes read on top of that (IWebWriteStore)
        yield return Rows("WebEntityRows", $"SELECT {Cols} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = ?2 AND \"EntityKey\" = ?3 LIMIT ?4", ("streams", "string"), ("kind", "string"), ("key", "string"), ("limit", "long"));
        yield return Rows("WebLiveEntity", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = ?2 AND \"EntityKey\" = ?3 AND {Live} LIMIT 1", ("stream", "Guid"), ("kind", "string"), ("key", "string"));
        yield return Flag("WebEntityExists", "SELECT EXISTS (SELECT 1 FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = ?2 AND \"EntityKey\" = ?3) AS \"Value\"", ("stream", "Guid"), ("kind", "string"), ("key", "string"));
        yield return Flag("WebPurgedDayRowExists", "SELECT EXISTS (SELECT 1 FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"PurgedAt\" IS NOT NULL AND \"Kind\" IN ('day_plan', 'day_plan_item') AND \"EntityKey\" IN (SELECT value FROM json_each(?2))) AS \"Value\"", ("account", "Guid"), ("keys", "string"));
        yield return new QueryDef
        {
            Name = "WebMember",
            RawSql = "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"MemberId\" = ?2 LIMIT 1",
            Parameters = [("space", "Guid"), ("member", "Guid")],
            Entity = nameof(SpaceMember),
        };
        yield return Ids("WebLiveEditorIds", "SELECT \"MemberId\" AS \"Id\" FROM \"SpaceMembers\" WHERE \"SpaceId\" = ?1 AND \"RemovedAt\" IS NULL AND \"MemberKind\" = 1 AND \"Role\" IN (1, 2)", ("space", "Guid"));
        yield return Rows("WebPadRows", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'pad'", ("account", "Guid"));
        yield return Rows("WebDailyPage", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'page' AND {Live} AND {V("create", "SpaceId")} = ?2 AND {V("create", "DailyDate")} = ?3 "
            + $"ORDER BY ({V("deleted", "DeletedAtUtc")} IS NOT NULL), \"EntityKey\" LIMIT 1", ("account", "Guid"), ("space", "string"), ("date", "string"));

        // Membership
        yield return new QueryDef
        {
            Name = "MemberRolesOfAccount",
            RawSql = "SELECT \"m\".\"SpaceId\" AS \"SpaceId\", \"m\".\"Role\" AS \"Role\" FROM \"SpaceMembers\" AS \"m\" WHERE \"m\".\"AccountId\" = ?1 AND \"m\".\"MemberKind\" = 1 AND \"m\".\"RemovedAt\" IS NULL "
                + "AND EXISTS (SELECT 1 FROM \"SyncStreams\" AS \"s\" WHERE \"s\".\"Id\" = \"m\".\"SpaceId\" AND \"s\".\"Kind\" = 2 AND \"s\".\"DeletedAt\" IS NULL)",
            Parameters = [("account", "Guid")],
            RecordName = "MemberRoleRow",
            Columns = [("SpaceId", "string"), ("Role", "long")],
        };
        yield return new QueryDef
        {
            Name = "MembersOfSpaces",
            RawSql = "SELECT * FROM \"SpaceMembers\" WHERE \"SpaceId\" IN (SELECT value FROM json_each(?1))",
            Parameters = [("spaces", "string")],
            Entity = nameof(SpaceMember),
        };

        // Entity reads over a set of streams
        yield return Rows("WebEntitiesOfKind", $"SELECT {Cols} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = ?2 AND {Live}", ("streams", "string"), ("kind", "string"));
        yield return Rows("WebEntitiesOfKindWithMoved", $"SELECT {Cols} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = ?2 AND \"PurgedAt\" IS NULL", ("streams", "string"), ("kind", "string"));
        yield return Rows("WebEntitiesOfKinds", $"SELECT {Cols} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" IN (SELECT value FROM json_each(?2)) AND {Live}", ("streams", "string"), ("kinds", "string"));
        yield return Rows("WebEntityByKey", $"SELECT {Cols} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = ?2 AND \"EntityKey\" = ?3 AND {Live} ORDER BY \"StreamId\" LIMIT 1", ("streams", "string"), ("kind", "string"), ("key", "string"));
        yield return Rows("WebEntityByKeyWithMoved", $"SELECT {Cols} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = ?2 AND \"EntityKey\" = ?3 AND \"PurgedAt\" IS NULL ORDER BY \"StreamId\" LIMIT 1", ("streams", "string"), ("kind", "string"), ("key", "string"));
        yield return Rows("WebSearch",
            $"SELECT {Cols} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" IN ('task', 'pad', 'page') AND {Live} AND {NotDeleted} "
            + $"AND (instr(lower(coalesce({V("title", "Title")}, '')), lower(?2)) > 0 OR instr(lower(coalesce({V("notes", "Notes")}, '')), lower(?2)) > 0 OR instr(lower(coalesce({V("text", "RawMarkdown")}, '')), lower(?2)) > 0) "
            + "ORDER BY \"StreamId\", \"Kind\", \"EntityKey\"", ("streams", "string"), ("query", "string"));
        yield return Rows("WebTasksByKeys", $"SELECT {ColsNoNotes} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = 'task' AND {Live} AND \"EntityKey\" IN (SELECT value FROM json_each(?2))", ("streams", "string"), ("keys", "string"));
        yield return Rows("WebTasksInContainer", $"SELECT {ColsNoNotes} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = 'task' AND {Live} AND {NotDeleted} AND {V("place", "ContainerId")} = ?2", ("streams", "string"), ("container", "string"));
        yield return Rows("WebTasksBetween", $"SELECT {ColsNoNotes} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = 'task' AND {Live} AND ({V("planned", "PlannedDate")} BETWEEN ?2 AND ?3 OR {V("due", "DueDate")} BETWEEN ?2 AND ?3)", ("streams", "string"), ("first", "string"), ("last", "string"));
        yield return Rows("WebTasksBetweenOrKeys", $"SELECT {ColsNoNotes} FROM \"SyncEntities\" WHERE {InStreams} AND \"Kind\" = 'task' AND {Live} AND (\"EntityKey\" IN (SELECT value FROM json_each(?4)) OR {V("planned", "PlannedDate")} BETWEEN ?2 AND ?3 OR {V("due", "DueDate")} BETWEEN ?2 AND ?3)", ("streams", "string"), ("first", "string"), ("last", "string"), ("keys", "string"));

        // Rows of one stream that hang off a task
        yield return Rows("WebAssigneeRows", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'task_assignee' AND {Live} "
            + "AND (CASE WHEN instr(\"EntityKey\", '|') > 0 THEN substr(\"EntityKey\", 1, instr(\"EntityKey\", '|') - 1) ELSE \"EntityKey\" END) IN (SELECT value FROM json_each(?2))", ("space", "Guid"), ("keys", "string"));
        yield return Rows("WebSubtaskRows", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'subtask' AND {Live} AND {V("create", "TaskId")} = ?2", ("stream", "Guid"), ("task", "string"));
        yield return Rows("WebDiaryRows", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'diary_entry' AND {Live} AND {V("create", "TaskId")} = ?2", ("stream", "Guid"), ("task", "string"));
        yield return Rows("WebDiaryBetween", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'diary_entry' AND {Live} AND {V("create", "AuthorProfileId")} = ?2 AND {V("create", "EntryAtUtc")} >= ?3 AND {V("create", "EntryAtUtc")} < ?4 ORDER BY \"EntityKey\"", ("stream", "Guid"), ("author", "string"), ("from", "string"), ("before", "string"));
        yield return Rows("WebOccurrencesInSeries", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'recurrence_occurrence' AND {Live} AND {V("create", "SeriesId")} = ?2", ("stream", "Guid"), ("series", "string"));
        yield return Rows("WebDelegationRows", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'task_delegation' AND {Live} AND {V("create", "TaskId")} = ?2", ("stream", "Guid"), ("task", "string"));
        yield return Rows("WebAttachmentsOwnedBy", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'attachment' AND {Live} AND {V("create", "OwnerId")} = ?2", ("stream", "Guid"), ("owner", "string"));

        // Planning rows of the account stream
        yield return Rows("WebDayPlan", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'day_plan' AND \"PurgedAt\" IS NULL AND {V("create", "ProfileId")} = ?2 AND {V("create", "LocalDate")} = ?3 ORDER BY \"EntityKey\" LIMIT 1", ("account", "Guid"), ("profile", "string"), ("day", "string"));
        yield return Rows("WebDayPlanItems", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'day_plan_item' AND \"PurgedAt\" IS NULL AND {V("create", "DayPlanId")} = ?2 ORDER BY \"EntityKey\"", ("account", "Guid"), ("plan", "string"));
        yield return Rows("WebConfirmedWeek", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'week_plan' AND \"PurgedAt\" IS NULL AND {V("create", "ProfileId")} = ?2 AND CAST({V("state", "State")} AS TEXT) = '1' AND {V("create", "WeekStartDate")} BETWEEN ?3 AND ?4 ORDER BY {V("create", "WeekStartDate")} DESC, \"EntityKey\" LIMIT 1", ("account", "Guid"), ("profile", "string"), ("earliest", "string"), ("day", "string"));
        yield return Rows("WebWeekAssignments", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'week_assignment' AND {Live} AND {V("create", "WeekPlanId")} = ?2", ("account", "Guid"), ("week", "string"));
        yield return Rows("WebWeekAssignmentsOnDay", $"SELECT {Cols} FROM \"SyncEntities\" WHERE \"StreamId\" = ?1 AND \"Kind\" = 'week_assignment' AND \"PurgedAt\" IS NULL AND {V("create", "WeekPlanId")} = ?2 AND {V("placement", "LocalDate")} = ?3 ORDER BY \"EntityKey\"", ("account", "Guid"), ("week", "string"), ("day", "string"));
    }
}
