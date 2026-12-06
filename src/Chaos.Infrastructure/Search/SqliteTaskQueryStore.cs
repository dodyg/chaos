using Chaos.Domain.Views;
using System.Text;
using System.Text.Json;
using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Chaos.Infrastructure.Sqlite;
using Microsoft.Data.Sqlite;

namespace Chaos.Infrastructure.Search;

/// <summary>
/// Built-in views and search over SQLite (PLAN §10). One candidate CTE is built from the
/// criteria and used for both COUNT(*) and the page, so counts and rows cannot disagree.
/// Pages use keyset cursors over the view's sort keys with the task ID as final tie-breaker,
/// so paging is deterministic and an edit to an earlier row never duplicates or skips rows.
/// Every value is a bound parameter; free text only reaches FTS through
/// <see cref="SearchText.ToMatchExpression"/>.
/// </summary>
public sealed class SqliteTaskQueryStore : ITaskQueryStore
{
    private readonly SqliteConnection connection;
    public SqliteTaskQueryStore(SqliteConnection connection)
    {
        this.connection = connection;
        connection.CreateFunction<string?, string>("chaos_normalize", value => SearchText.Normalize(value).ToLowerInvariant(), isDeterministic: true);
    }
    private const int MaxTagDepth = 16;

    public async Task<TaskQueryPage> QueryAsync(TaskQueryCriteria criteria, CancellationToken ct)
    {
        var plan = Plan.Build(criteria);
        if (plan is null)
        {
            return new TaskQueryPage([], 0, null);
        }

        var total = await CountAsync(plan, ct);
        var after = criteria.Cursor is null ? null : Cursor.Decode(criteria.Cursor, criteria.View, plan.Keys.Count);

        using var command = connection.CreateCommand();
        var seek = after is null ? "1" : plan.Seek(command, after);
        var keyColumns = string.Join(", ", plan.Keys.Select((_, index) => $"x.K{index}"));
        var order = string.Join(", ", plan.Keys.Select((key, index) => $"x.K{index}{(key.Descending ? " DESC" : string.Empty)}"));
        command.CommandText = $"""
            {plan.With}
            SELECT t.*, c.Name AS ContainerName, c.ArchivedAtUtc AS ContainerArchivedAtUtc, x.GroupDate AS GroupDate, x.Kinds AS Kinds,
                w.Person AS WaitingPerson, f.DueAtUtc AS FollowUpDueAtUtc, {(plan.DelegationJoins.Length == 0 ? "NULL" : "dm.DisplayName")} AS DelegatedTo,
                (SELECT MAX(h.EffectiveAtUtc) FROM TaskHistory h WHERE h.TaskId = t.Id) AS LastActivityAtUtc, {keyColumns}
            FROM Candidates x
            JOIN Tasks t ON t.Id = x.Id
            JOIN Containers c ON c.Id = t.ContainerId
            LEFT JOIN WaitingDetails w ON w.TaskId = t.Id AND w.DeletedAtUtc IS NULL
            LEFT JOIN FollowUps f ON f.TaskId = t.Id AND f.DeletedAtUtc IS NULL AND f.ResolvedAtUtc IS NULL
            {plan.DelegationJoins}
            WHERE {seek}
            ORDER BY {order}, x.Id
            LIMIT $limit;
            """;
        plan.Bind(command);
        command.Parameters.AddWithValue("$limit", criteria.Limit + 1);

        var rows = new List<(TaskQueryRow Row, object[] Keys)>();
        using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var keys = plan.Keys.Select((_, index) => reader.GetValue(reader.GetOrdinal($"K{index}"))).ToArray();
                rows.Add((new TaskQueryRow(
                    SqliteTaskStore.ReadTask(reader),
                    reader.S("ContainerName"),
                    !reader.IsDBNull(reader.GetOrdinal("ContainerArchivedAtUtc")),
                    [],
                    ParseKinds(reader.Sn("Kinds")),
                    reader.Dn("GroupDate"),
                    reader.Sn("WaitingPerson"),
                    reader.In("FollowUpDueAtUtc"),
                    reader.In("LastActivityAtUtc"),
                    reader.Sn("DelegatedTo")), keys));
            }
        }

        string? next = null;
        if (rows.Count > criteria.Limit)
        {
            rows.RemoveAt(rows.Count - 1);
            var last = rows[^1];
            next = Cursor.Encode(criteria.View, last.Keys, last.Row.Task.Id);
        }

        var tags = await TagIdsAsync([.. rows.Select(row => row.Row.Task.Id)], ct);
        return new TaskQueryPage(
            [.. rows.Select(row => row.Row with { TagIds = tags.TryGetValue(row.Row.Task.Id, out var ids) ? ids : [] })],
            total,
            next);
    }

    public async Task<long> CountAsync(TaskQueryCriteria criteria, CancellationToken ct)
    {
        var plan = Plan.Build(criteria);
        return plan is null ? 0 : await CountAsync(plan, ct);
    }

    public async Task<IReadOnlyList<string>> ListOpenDueZoneIdsAsync(string spaceId, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT DueZoneId FROM Tasks
            WHERE SpaceId = $space AND DeletedAtUtc IS NULL AND Status NOT IN (4,5)
              AND DueTime IS NOT NULL AND DueZoneId IS NOT NULL
            UNION
            SELECT DISTINCT json_extract(s.RuleJson, '$.payload.zoneId') FROM RecurrenceSeries s
            JOIN RecurrenceOccurrences o ON o.SeriesId = s.Id
            JOIN Tasks t ON t.Id = o.TaskId
            WHERE t.SpaceId = $space AND t.DeletedAtUtc IS NULL AND t.Status NOT IN (4,5)
              AND t.DueDate IS NULL AND o.State = 0 AND o.DeletedAtUtc IS NULL
              AND json_extract(s.RuleJson, '$.payload.zoneId') IS NOT NULL
            ORDER BY 1;
            """;
        command.Parameters.AddWithValue("$space", spaceId);
        using var reader = await command.ExecuteReaderAsync(ct);
        var zones = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            zones.Add(reader.GetString(0));
        }

        return zones;
    }

    public async Task<long> RebuildSearchIndexAsync(DateTimeOffset now, CancellationToken ct) =>
        await SearchIndexWriter.RebuildAsync(connection, now, ct);

    private async Task<long> CountAsync(Plan plan, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"{plan.With} SELECT COUNT(*) FROM Candidates;";
        plan.Bind(command);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct));
    }

    private async Task<Dictionary<string, IReadOnlyList<string>>> TagIdsAsync(IReadOnlyList<string> taskIds, CancellationToken ct)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (taskIds.Count == 0)
        {
            return result;
        }

        using var command = connection.CreateCommand();
        var names = taskIds.Select((id, index) =>
        {
            command.Parameters.AddWithValue($"$t{index}", id);
            return $"$t{index}";
        }).ToList();
        command.CommandText = $"""
            SELECT l.TaskId, l.TagId FROM TaskTags l JOIN Tags g ON g.Id = l.TagId
            WHERE g.DeletedAtUtc IS NULL AND l.DeletedAtUtc IS NULL AND l.TaskId IN ({string.Join(", ", names)})
            ORDER BY l.TaskId, g.NormalizedName, g.Id;
            """;
        using var reader = await command.ExecuteReaderAsync(ct);
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct))
        {
            var taskId = reader.GetString(0);
            if (!grouped.TryGetValue(taskId, out var list))
            {
                grouped[taskId] = list = [];
            }

            list.Add(reader.GetString(1));
        }

        foreach (var (taskId, list) in grouped)
        {
            result[taskId] = list;
        }

        return result;
    }

    private static IReadOnlyList<SearchMatchKind> ParseKinds(string? kinds) =>
        kinds is null
            ? []
            : [.. kinds.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(kind => (SearchMatchKind)int.Parse(kind, System.Globalization.CultureInfo.InvariantCulture))
                .Distinct()
                .Order()];

    private sealed record SortKey(string Expression, bool Descending);

    /// <summary>The SQL for one criteria object: CTEs, predicates, sort keys and their parameters.</summary>
    private sealed class Plan
    {
        private readonly List<(string Name, object Value)> _parameters = [];

        public required string With { get; init; }
        public required IReadOnlyList<SortKey> Keys { get; init; }
        /// <summary>The joins the Delegated by me view orders by; empty for every other view.</summary>
        public string DelegationJoins { get; init; } = string.Empty;

        public void Bind(SqliteCommand command)
        {
            foreach (var (name, value) in _parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }
        }

        /// <summary>Lexicographic "after the cursor" predicate over (keys..., Id) honoring each key's direction.</summary>
        public string Seek(SqliteCommand command, Cursor cursor)
        {
            var terms = new List<string>();
            for (var depth = 0; depth <= Keys.Count; depth++)
            {
                var parts = new List<string>();
                for (var index = 0; index < depth; index++)
                {
                    parts.Add($"x.K{index} = $c{index}");
                }

                parts.Add(depth == Keys.Count
                    ? "x.Id > $cid"
                    : $"x.K{depth} {(Keys[depth].Descending ? "<" : ">")} $c{depth}");
                terms.Add($"({string.Join(" AND ", parts)})");
            }

            for (var index = 0; index < Keys.Count; index++)
            {
                command.Parameters.AddWithValue($"$c{index}", cursor.Keys[index]);
            }

            command.Parameters.AddWithValue("$cid", cursor.Id);
            return $"({string.Join(" OR ", terms)})";
        }

        /// <returns>The plan, or null when the text filter has no searchable word (the result is empty).</returns>
        public static Plan? Build(TaskQueryCriteria criteria)
        {
            var ctes = new List<string>();
            var builder = new PlanBuilder();
            var delegationJoins = string.Empty;
            var where = new List<string>
            {
                criteria.View == TaskView.AssignedToMe
                    ? $"(t.SpaceId = {builder.P(criteria.SpaceId)} OR EXISTS (SELECT 1 FROM TaskAssignees a JOIN SpaceMembers m ON m.SpaceId = t.SpaceId AND m.MemberId = a.MemberId JOIN Spaces s ON s.Id=m.SpaceId WHERE a.TaskId = t.Id AND a.MemberId = {builder.P(criteria.ProfileId)} AND a.DeletedAtUtc IS NULL AND m.RemovedAtUtc IS NULL AND s.DeletedAtUtc IS NULL))"
                    : criteria.View == TaskView.DelegatedByMe
                    ? $"(t.SpaceId = {builder.P(criteria.SpaceId)} OR EXISTS (SELECT 1 FROM SpaceMembers m JOIN Spaces s ON s.Id=m.SpaceId WHERE m.SpaceId=t.SpaceId AND m.MemberId={builder.P(criteria.ProfileId)} AND m.RemovedAtUtc IS NULL AND s.DeletedAtUtc IS NULL))"
                    : criteria.View is TaskView.Custom or TaskView.Search or TaskView.MyDay or TaskView.AgentWork
                    ? $"(t.SpaceId = {builder.P(criteria.SpaceId)} OR EXISTS (SELECT 1 FROM SpaceMembers m JOIN Spaces s ON s.Id=m.SpaceId WHERE m.SpaceId=t.SpaceId AND m.MemberId={builder.P(criteria.ProfileId)} AND m.RemovedAtUtc IS NULL AND s.DeletedAtUtc IS NULL))"
                    : $"t.SpaceId = {builder.P(criteria.SpaceId)}",
                "t.DeletedAtUtc IS NULL",
                "c.DeletedAtUtc IS NULL",
            };

            if (criteria.FilterSpaceId is { } filterSpaceId)
            {
                where.Add($"t.SpaceId = {builder.P(filterSpaceId)}");
            }

            if (criteria.SharedViewSpaceId is { } sharedViewSpaceId)
            {
                where.Add($"t.SpaceId = {builder.P(sharedViewSpaceId)}");
            }

            var join = string.Empty;
            var kinds = "NULL";
            if (criteria.Text is not null)
            {
                var match = SearchText.ToMatchExpression(criteria.Text);
                if (match is null)
                {
                    return null;
                }

                // bm25() is only valid in a plain full-text query, so the matches are materialized
                // before aggregation. Subtask/diary hits link to their parent task; tombstoned
                // sources never count. Title matches weigh ten times body matches.
                ctes.Add($"""
                    Matches AS MATERIALIZED (
                        SELECT rowid AS RowId, bm25(SearchIndex, 10.0, 1.0) AS Rank FROM SearchIndex WHERE SearchIndex MATCH {builder.P(match)})
                    """);
                // The outside person's name also matches (PLAN §10 search by waiting-person text):
                // every search term must occur in the normalized name.
                var terms = SearchText.Terms(SearchText.Normalize(criteria.Text).ToLowerInvariant());
                var personMatch = terms.Count == 0
                    ? "0"
                    : string.Join(" AND ", terms.Select(term => $"instr(w.PersonNormalized, {builder.P(term)}) > 0"));
                var assigneeMatch = terms.Count == 0
                    ? "0"
                    : string.Join(" AND ", terms.Select(term => $"instr(chaos_normalize(m.DisplayName), {builder.P(term)}) > 0"));
                ctes.Add($"""
                    Hits AS (
                        SELECT TaskId, MIN(Rank) AS Rank, group_concat(DISTINCT Kind) AS Kinds FROM (
                            SELECT d.TaskId AS TaskId, m.Rank AS Rank, d.TargetKind AS Kind
                            FROM Matches m
                            JOIN SearchDocuments d ON d.RowId = m.RowId
                            LEFT JOIN Subtasks s ON d.TargetKind = 2 AND s.Id = d.TargetId
                            LEFT JOIN DiaryEntries e ON d.TargetKind = 3 AND e.Id = d.TargetId
                            WHERE d.TaskId IS NOT NULL
                              AND (d.TargetKind <> 2 OR s.DeletedAtUtc IS NULL)
                              AND (d.TargetKind <> 3 OR e.DeletedAtUtc IS NULL)
                            UNION ALL
                            SELECT w.TaskId, -1000.0, 5 FROM WaitingDetails w WHERE w.DeletedAtUtc IS NULL AND {personMatch}
                            UNION ALL
                            SELECT a.TaskId, -1000.0, 6 FROM TaskAssignees a JOIN Tasks assignedTask ON assignedTask.Id=a.TaskId
                            JOIN SpaceMembers m ON m.SpaceId=assignedTask.SpaceId AND m.MemberId=a.MemberId
                            WHERE a.DeletedAtUtc IS NULL AND m.RemovedAtUtc IS NULL AND {assigneeMatch})
                        GROUP BY TaskId)
                    """);
                join = "JOIN Hits h ON h.TaskId = t.Id";
                kinds = "h.Kinds";
            }

            if (criteria.TagId is not null)
            {
                // Group filtering includes descendants through a bounded recursive CTE (PLAN §6).
                ctes.Add($"""
                    TagScope(Id, Depth) AS (
                        SELECT Id, 0 FROM Tags WHERE Id = {builder.P(criteria.TagId)} AND OwnerProfileId = {builder.P(criteria.ProfileId)} AND DeletedAtUtc IS NULL
                        UNION ALL
                        SELECT child.Id, scope.Depth + 1 FROM Tags child JOIN TagScope scope ON child.ParentTagId = scope.Id
                        WHERE child.DeletedAtUtc IS NULL AND scope.Depth < {MaxTagDepth})
                    """);
                where.Add("""
                    (EXISTS (SELECT 1 FROM TaskTags tt WHERE tt.TaskId = t.Id AND tt.DeletedAtUtc IS NULL AND tt.TagId IN (SELECT Id FROM TagScope))
                     OR EXISTS (SELECT 1 FROM Subtasks st JOIN SubtaskTags stt ON stt.SubtaskId = st.Id
                                WHERE st.TaskId = t.Id AND st.DeletedAtUtc IS NULL AND stt.DeletedAtUtc IS NULL AND stt.TagId IN (SELECT Id FROM TagScope)))
                    """);
            }

            if (criteria.DayPlanOn is { } dayPlanOn)
            {
                // My Day: the active membership rows of one profile's plan for one local date.
                var profile = builder.P(criteria.ProfileId);
                var day = builder.P(StorageFormats.Date(dayPlanOn));
                join += $" JOIN DayPlans dp ON dp.ProfileId = {profile} AND dp.LocalDate = {day}"
                    + " JOIN DayPlanItems di ON di.DayPlanId = dp.Id AND di.TaskId = t.Id AND di.RemovedAtUtc IS NULL";
            }

            if (!criteria.IncludeArchived) where.Add("c.ArchivedAtUtc IS NULL");
            if (criteria.ContainerId is not null) where.Add($"t.ContainerId = {builder.P(criteria.ContainerId)}");
            if (criteria.View == TaskView.DelegatedByMe)
            {
                var delegator = builder.P(criteria.ProfileId);
                where.Add($"EXISTS (SELECT 1 FROM TaskDelegations d WHERE d.TaskId = t.Id AND d.DeletedAtUtc IS NULL AND d.State IN (0,1,2,4) AND d.FromMemberId = {delegator})");
                delegationJoins = $"LEFT JOIN TaskDelegations dg ON dg.TaskId = t.Id AND dg.DeletedAtUtc IS NULL AND dg.State IN (0,1,2,4) AND dg.FromMemberId = {delegator}"
                    + " LEFT JOIN SpaceMembers dm ON dm.SpaceId = t.SpaceId AND dm.MemberId = dg.ToMemberId";
            }

            if (criteria.View == TaskView.AgentWork)
            {
                // PLAN3 12.8: Ready for agent, held by an agent (a live claim), or Needs review after an agent worked on it.
                where.Add($"""
                    ((t.AgentReady = 1 AND t.ClaimedById IS NULL)
                     OR (t.ClaimedById LIKE 'agent:%' AND t.ClaimExpiresAtUtc > {builder.P(StorageFormats.Instant(criteria.Now))})
                     OR (t.Status = 3 AND EXISTS (SELECT 1 FROM TaskHistory h WHERE h.TaskId = t.Id AND h.Actor LIKE 'agent:%')))
                    """);
            }

            if (criteria.Statuses.Count > 0) where.Add($"t.Status IN ({string.Join(", ", criteria.Statuses.Select(status => builder.P((long)status)))})");
            else if (criteria.OpenOnly) where.Add("t.Status NOT IN (4,5)");
            if (criteria.DoneOnly) where.Add("t.Status = 4");
            if (criteria.Category is { } category) where.Add($"t.CapacityCategory = {builder.P((long)category)}");
            if (criteria.Priorities.Count > 0) where.Add($"t.Priority IN ({string.Join(", ", criteria.Priorities.Select(priority => builder.P((long)priority)))})");

            if (criteria.PlannedFrom is { } plannedFrom) where.Add($"t.PlannedDate >= {builder.P(StorageFormats.Date(plannedFrom))}");
            if (criteria.PlannedTo is { } plannedTo) where.Add($"t.PlannedDate <= {builder.P(StorageFormats.Date(plannedTo))}");
            if (criteria.DueFrom is { } dueFrom) where.Add($"t.DueDate >= {builder.P(StorageFormats.Date(dueFrom))}");
            if (criteria.DueTo is { } dueTo) where.Add($"t.DueDate <= {builder.P(StorageFormats.Date(dueTo))}");
            if (criteria.Unscheduled) where.Add("t.PlannedDate IS NULL");
            if (criteria.CompletedFromUtc is { } completedFrom) where.Add($"t.CompletedAtUtc >= {builder.P(StorageFormats.Instant(completedFrom))}");
            if (criteria.CompletedBeforeUtc is { } completedBefore) where.Add($"t.CompletedAtUtc < {builder.P(StorageFormats.Instant(completedBefore))}");

            if (criteria.PlannedOrDueOn is { } on)
            {
                var day = builder.P(StorageFormats.Date(on));
                where.Add($"(t.PlannedDate = {day} OR t.DueDate = {day})");
            }

            var groupDate = "NULL";
            if (criteria.UpcomingAfter is { } after && criteria.UpcomingThrough is { } through)
            {
                var start = builder.P(StorageFormats.Date(after));
                var end = builder.P(StorageFormats.Date(through));
                // IS NOT NULL keeps both tests strictly true/false: a NULL here would make the
                // CASE below fall through to a NULL group date for planned-only tasks.
                var plannedIn = $"(t.PlannedDate IS NOT NULL AND t.PlannedDate > {start} AND t.PlannedDate <= {end})";
                var dueIn = $"(t.DueDate IS NOT NULL AND t.DueDate > {start} AND t.DueDate <= {end})";
                where.Add($"({plannedIn} OR {dueIn})");
                // Grouped by the earliest relevant date inside the range (PLAN §10).
                groupDate = $"CASE WHEN {plannedIn} AND (NOT {dueIn} OR t.PlannedDate <= t.DueDate) THEN t.PlannedDate ELSE t.DueDate END";
            }

            if (criteria.OverdueBefore is { } overdueBefore)
            {
                // Date-only due values pass when their local date ends; timed values when their
                // instant passes, judged in the value's own zone (PLAN §6). Planned-in-past alone is not overdue.
                where.Add(ViewPredicateCompiler.Overdue(builder.P, overdueBefore, criteria.OverdueZoneCutoffs));
                groupDate = "COALESCE(t.DueDate, t.PlannedDate)";
            }

            if (criteria.Definition is { } definition)
            {
                where.Add(ViewPredicateCompiler.Compile(definition, builder.P, ctes, criteria.ProfileId));
            }

            IReadOnlyList<SortKey> keys = criteria.View switch
            {
                TaskView.Custom => CustomKeys(criteria.Sort),
                TaskView.Container => [new("t.Position", false)],
                TaskView.MyDay => [new("di.Position", false)],
                TaskView.Today => [new("t.Priority", true), new("c.Position", false), new("t.Position", false)],
                TaskView.Upcoming => [new(groupDate, false), new("t.Priority", true)],
                TaskView.Overdue => [new("COALESCE(t.DueDate, t.PlannedDate)", false), new("COALESCE(t.DueTime, t.PlannedTime, '24:00:00')", false)],
                TaskView.RecentlyCompleted => [new("t.CompletedAtUtc", true)],
                TaskView.Waiting => [new("(w.PersonNormalized IS NULL)", false), new("COALESCE(w.PersonNormalized, '')", false), new("COALESCE(f.DueAtUtc, '9999-12-31')", false)],
        TaskView.DelegatedByMe => [new("COALESCE(dm.DisplayName, '')", false), new("COALESCE(t.DueDate, '9999-12-31')", false), new("t.Title", false)],
                TaskView.AgentWork => [new("CASE WHEN t.AgentReady = 1 AND t.ClaimedById IS NULL THEN 0 WHEN t.ClaimedById IS NOT NULL THEN 1 ELSE 2 END", false), new("t.Title", false)],
                TaskView.Search when criteria.Text is not null => [new("h.Rank", false)],
                TaskView.Search => [new("t.UpdatedAtUtc", true)],
                _ => [new("c.Position", false), new("t.Position", false)],
            };

            var keyColumns = string.Join(string.Empty, keys.Select((key, index) => $", {key.Expression} AS K{index}"));
            ctes.Add($"""
                Candidates AS (
                    SELECT t.Id AS Id{keyColumns}, {groupDate} AS GroupDate, {kinds} AS Kinds
                    FROM Tasks t
                    JOIN Containers c ON c.Id = t.ContainerId
                    LEFT JOIN WaitingDetails w ON w.TaskId = t.Id AND w.DeletedAtUtc IS NULL
                    LEFT JOIN FollowUps f ON f.TaskId = t.Id AND f.DeletedAtUtc IS NULL AND f.ResolvedAtUtc IS NULL
                    {delegationJoins}
                    {join}
                    WHERE {string.Join("\n      AND ", where)})
                """);

            var plan = new Plan { With = $"WITH RECURSIVE {string.Join(",\n", ctes)}", Keys = keys, DelegationJoins = delegationJoins };
            plan._parameters.AddRange(builder.Parameters);
            return plan;
        }
    }

    /// <summary>
    /// A custom view's sort (PLAN2 §11.2). Dates sort with empty values last in either direction, so a
    /// descending sort never puts the undated tasks first; every key is non-NULL for the cursor.
    /// </summary>
    private static IReadOnlyList<SortKey> CustomKeys(ViewSort? sort) =>
        [.. ViewSortOrder.Keys(sort?.Field, sort?.Descending ?? false).Select(key => new SortKey(key.Value switch
        {
            ViewSortValue.DueEmpty => "(t.DueDate IS NULL)",
            ViewSortValue.DueDate => "COALESCE(t.DueDate, '')",
            ViewSortValue.DueTime => "COALESCE(t.DueTime, '24:00:00')",
            ViewSortValue.PlannedEmpty => "(t.PlannedDate IS NULL)",
            ViewSortValue.PlannedDate => "COALESCE(t.PlannedDate, '')",
            ViewSortValue.PlannedTime => "COALESCE(t.PlannedTime, '24:00:00')",
            ViewSortValue.Priority => "t.Priority",
            ViewSortValue.Created => "t.CreatedAtUtc",
            ViewSortValue.Changed => "t.UpdatedAtUtc",
            ViewSortValue.Title => "lower(t.Title)",
            ViewSortValue.ListPosition => "c.Position",
            ViewSortValue.TaskPosition => "t.Position",
            _ => throw new ArgumentOutOfRangeException(nameof(key)),
        }, key.Descending))];

    private sealed class PlanBuilder
    {
        public List<(string Name, object Value)> Parameters { get; } = [];

        public string P(object value)
        {
            var name = $"$p{Parameters.Count}";
            Parameters.Add((name, value));
            return name;
        }
    }

    /// <summary>Opaque keyset cursor: the view, the last row's sort-key values and its ID, as base64url JSON.</summary>
    private sealed record Cursor(int View, object[] Keys, string Id)
    {
        public static string Encode(TaskView view, object[] keys, string id)
        {
            if (keys.Any(key => key is DBNull))
            {
                throw new InvalidOperationException("Sort keys must never be NULL; a view's sort expression is missing a COALESCE.");
            }

            var json = JsonSerializer.Serialize(new CursorPayload((int)view, keys, id));
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        public static Cursor Decode(string text, TaskView view, int keyCount)
        {
            try
            {
                var base64 = text.Replace('-', '+').Replace('_', '/');
                base64 = base64.PadRight(base64.Length + ((4 - base64.Length % 4) % 4), '=');
                var payload = JsonSerializer.Deserialize<JsonElement>(Encoding.UTF8.GetString(Convert.FromBase64String(base64)));
                var keys = payload.GetProperty("k").EnumerateArray().Select(element => element.ValueKind switch
                {
                    JsonValueKind.Number when element.TryGetInt64(out var integer) => (object)integer,
                    JsonValueKind.Number => element.GetDouble(),
                    JsonValueKind.String => element.GetString()!,
                    _ => throw new FormatException("Unsupported cursor value."),
                }).ToArray();
                if (payload.GetProperty("v").GetInt32() != (int)view || keys.Length != keyCount)
                {
                    throw new FormatException("Cursor belongs to another view.");
                }

                return new Cursor((int)view, keys, payload.GetProperty("id").GetString() ?? throw new FormatException("Cursor has no ID."));
            }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                const string message = "This page link is out of date. Reload the list from the top.";
                throw new AppException(AppErrorKind.Validation, message, [new AppErrorField("cursor", message)], innerException: error);
            }
        }
    }

    private sealed record CursorPayload(
        [property: System.Text.Json.Serialization.JsonPropertyName("v")] int V,
        [property: System.Text.Json.Serialization.JsonPropertyName("k")] object[] K,
        [property: System.Text.Json.Serialization.JsonPropertyName("id")] string Id);
}
