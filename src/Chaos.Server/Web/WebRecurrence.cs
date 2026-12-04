using System.Globalization;
using System.Text.Json;
using Chaos.Domain.Recurrence;
using Chaos.Domain.Tasks;
using Chaos.Domain.Validation;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;
using static Chaos.Server.Web.WebTaskWrites;

namespace Chaos.Server.Web;

/// <summary>Materializes the shared recurrence calculation as ordinary sync groups.</summary>
internal sealed class WebRecurrence(ChaosDbContext db, WebReadModel read, ServerChangeWriter clocks)
{
    private const string ScheduleFormat = "yyyy-MM-dd'T'HH:mm:ss";
    private static readonly JsonSerializerOptions SnapshotJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed record Snapshot<T>(int V, T Payload);
    private sealed record Template(TaskFields Task, IReadOnlyList<Child> Subtasks, IReadOnlyList<string>? TagIds,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? SubtaskTagIds, IReadOnlyList<Reminder>? ReminderRules);
    private sealed record TaskFields(string Title, string Notes, TaskPriority Priority, int? EstimateMinutes, CapacityCategory CapacityCategory,
        DateOnly? PlannedDate, TimeOnly? PlannedTime, string? PlannedZoneId, DateOnly? DueDate, TimeOnly? DueTime, string? DueZoneId,
        TaskAssignMode AssignMode);
    private sealed record Child(string Id, string Title, string Notes, long Position);
    private sealed record Reminder(string Id, string ProfileId, int Anchor, int? OffsetMinutes, int? InsistentMinutes, bool Enabled);

    public async Task<PreparedPush> AdvanceAsync(ReadScope scope, Guid stream, WebTask task, WebEntity entity,
        DateTimeOffset now, CancellationToken ct)
    {
        var key = entity.Text("create", "RecurrenceOccurrenceKey");
        if (key is null || await FindAsync(stream, "recurrence_occurrence", key, ct) is not { } current
            || current.IsDeleted || current.Id("task", "TaskId") != task.Id || current.Number("state", "State") != 0
            || current.Text("create", "SeriesId") is not { } seriesId
            || await FindAsync(stream, "recurrence_series", seriesId, ct) is not { IsDeleted: false } series
            || !DateTime.TryParseExact(current.Text("create", "ScheduleKey"), ScheduleFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var prior))
            return new([], "recurrence-unavailable");

        var occurrenceClock = await clocks.NextHlcAsync(stream, "recurrence_occurrence", key, ct);
        var batch = new List<IncomingChange>
        {
            Upsert("recurrence_occurrence", key, new() { ["state"] = Group(occurrenceClock, ("State", 1L), ("CompletedAtUtc", Instant(now))) }),
        };
        if (series.Text("ended", "EndedAtUtc") is not null) return new(batch);

        try
        {
            var rule = ReadSnapshot<RecurrenceRule>(series.Text("rule", "RuleJson"));
            var template = ReadSnapshot<Template>(series.Text("rule", "TemplateJson"));
            if (rule is null || template?.Task is null || template.Subtasks is null || string.IsNullOrWhiteSpace(template.Task.Title))
                return new([], "recurrence-unavailable");
            rule.Validate();
            var occurrences = await SyncService.RecurrenceRowsAsync(db, stream, seriesId, ct);
            var next = RecurrenceCalculator.NextOccurrence(rule, prior, now, occurrences.Count(row => !new WebEntity(row).IsDeleted));
            if (next is null) return new(batch);

            var nominal = next.Value.ToString(ScheduleFormat, CultureInfo.InvariantCulture);
            var existing = occurrences.FirstOrDefault(row => new WebEntity(row).Text("create", "NominalKey") == nominal);
            if (existing is not null && !new WebEntity(existing).IsDeleted) return new([], "recurrence-unavailable");
            var occurrenceId = existing?.EntityKey ?? Key(NameBasedId.Names.Occurrence(seriesId, nominal));
            var taskId = Key(NameBasedId.Names.OccurrenceTask(seriesId, nominal));
            var rotationJson = series.Text("rotation", "RotationJson");
            var rotation = string.IsNullOrWhiteSpace(rotationJson) ? null : JsonSerializer.Deserialize<Rotation>(rotationJson, SnapshotJson);
            rotation?.Validate();
            var rotationIndex = rotation?.NextIndex(checked((int?)current.Number("create", "RotationIndex")));
            await AddSuccessorAsync(batch, scope, stream, task, entity, series, template, rule, next.Value, nominal, seriesId,
                occurrenceId, taskId, rotation, rotationIndex, now, ct);
            return new(batch);
        }
        catch (Exception error) when (error is JsonException or DomainValidationException or ArgumentException or OverflowException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return new([], "recurrence-unavailable");
        }
    }

    private async Task AddSuccessorAsync(List<IncomingChange> batch, ReadScope scope, Guid stream, WebTask task, WebEntity predecessor,
        WebEntity series, Template template, RecurrenceRule rule, DateTime next, string nominal, string seriesId, string occurrenceId,
        string taskId, Rotation? rotation, int? rotationIndex, DateTimeOffset now, CancellationToken ct)
    {
        var fields = template.Task;
        var planned = RecurrenceCalculator.ShiftAnchor(rule, next, fields.PlannedDate, fields.PlannedTime);
        var due = RecurrenceCalculator.ShiftAnchor(rule, next, fields.DueDate, fields.DueTime);
        var useAnchor = fields.PlannedDate is null && fields.DueDate is null && rule.AnchorTime is not null;
        var lastPosition = (await read.TasksInListAsync(scope, task.ListId, ct)).Select(item => item.Position).DefaultIfEmpty(-1024).Max();
        var taskClock = await clocks.NextHlcAsync(stream, "task", taskId, ct);
        var oldTask = await FindAsync(stream, "task", taskId, ct);
        var stamp = Instant(now);
        batch.Add(Upsert("task", taskId, new()
        {
            ["create"] = Group(taskClock, ("SpaceId", task.SpaceId.ToString("D")),
                ("CreatedAtUtc", oldTask?.Text("create", "CreatedAtUtc") ?? stamp), ("RecurrenceOccurrenceKey", occurrenceId)),
            ["title"] = Group(taskClock, ("Title", fields.Title)),
            ["notes"] = Group(taskClock, ("Notes", fields.Notes ?? "")),
            ["place"] = Group(taskClock, ("ContainerId", task.ListId.ToString("D")), ("SectionId", predecessor.Text("place", "SectionId"))),
            ["status"] = Status(taskClock, WebReadModel.NotStarted, now),
            ["assignment"] = Group(taskClock, ("AssignMode", (long)fields.AssignMode)),
            ["priority"] = Group(taskClock, ("Priority", (long)fields.Priority)),
            ["estimate"] = Group(taskClock, ("EstimateMinutes", (long?)fields.EstimateMinutes)),
            ["category"] = Group(taskClock, ("CapacityCategory", (long)fields.CapacityCategory)),
            ["position"] = Group(taskClock, ("Position", NextPosition(lastPosition))),
            ["planned"] = Group(taskClock, ("PlannedDate", DateText(planned.Date ?? (fields.DueDate is null ? DateOnly.FromDateTime(next) : null))),
                ("PlannedTime", TimeText(planned.Time ?? (useAnchor ? TimeOnly.FromDateTime(next) : null))),
                ("PlannedZoneId", useAnchor ? rule.ZoneId : fields.PlannedZoneId)),
            ["due"] = Group(taskClock, ("DueDate", DateText(due.Date)), ("DueTime", TimeText(due.Time)), ("DueZoneId", fields.DueZoneId)),
            ["deleted"] = Group(taskClock, ("DeletedAtUtc", null)),
        }));

        var occurrenceClock = await clocks.NextHlcAsync(stream, "recurrence_occurrence", occurrenceId, ct);
        batch.Add(Upsert("recurrence_occurrence", occurrenceId, new()
        {
            ["create"] = Group(occurrenceClock, ("SeriesId", seriesId), ("NominalKey", nominal), ("ScheduleKey", nominal),
                ("EffectiveLocal", nominal), ("RotationIndex", (long?)rotationIndex), ("CreatedAtUtc", stamp)),
            ["task"] = Group(occurrenceClock, ("TaskId", taskId)),
            ["state"] = Group(occurrenceClock, ("State", 0L), ("CompletedAtUtc", null)),
            ["edit"] = Group(occurrenceClock, ("EditSnapshotJson", null)),
            ["series"] = Group(occurrenceClock, ("SeriesRevision", series.Number("rule", "Revision") ?? 1)),
            ["deleted"] = Group(occurrenceClock, ("DeletedAtUtc", null)),
        }));

        if (rotation is not null && rotationIndex is { } hostIndex && stream != scope.AccountId)
        {
            var live = await db.SpaceMembers.AsNoTracking().Where(member => member.SpaceId == stream && member.RemovedAt == null
                && member.MemberKind == SpaceMember.PersonKind && (member.Role == SpaceMember.OwnerRole || member.Role == SpaceMember.EditorRole))
                .Select(member => member.MemberId).ToListAsync(ct);
            var ids = live.Select(id => id.ToString("D")).ToHashSet(StringComparer.Ordinal);
            if (rotation.HostFor(hostIndex, ids.Contains) is { } host)
            {
                var assignee = taskId + "|" + host;
                var hlc = await clocks.NextHlcAsync(stream, "task_assignee", assignee, ct);
                batch.Add(Upsert("task_assignee", assignee, new()
                {
                    ["create"] = Group(hlc, ("AddedAtUtc", stamp)),
                    ["done"] = Group(hlc, ("CompletedAtUtc", null)),
                    ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
                }));
            }
        }

        await AddTagsAsync(batch, stream, "task_tag", taskId, template.TagIds, ct);
        for (var index = 0; index < template.Subtasks.Count; index++)
        {
            var child = template.Subtasks[index];
            var childId = Key(NameBasedId.Names.OccurrenceSubtask(taskId, index));
            var hlc = await clocks.NextHlcAsync(stream, "subtask", childId, ct);
            var old = await FindAsync(stream, "subtask", childId, ct);
            batch.Add(Upsert("subtask", childId, new()
            {
                ["create"] = Group(hlc, ("TaskId", taskId), ("CreatedAtUtc", old?.Text("create", "CreatedAtUtc") ?? stamp)),
                ["title"] = Group(hlc, ("Title", child.Title)),
                ["notes"] = Group(hlc, ("Notes", child.Notes ?? "")),
                ["status"] = Group(hlc, ("Status", 0L), ("CompletedAtUtc", null), ("CancelledAtUtc", null)),
                ["position"] = Group(hlc, ("Position", child.Position)),
                ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
            }));
            await AddTagsAsync(batch, stream, "subtask_tag", childId, template.SubtaskTagIds?.GetValueOrDefault(child.Id), ct);
        }

        foreach (var reminder in template.ReminderRules ?? [])
        {
            if (reminder.Anchor == 0 || !Guid.TryParse(reminder.ProfileId, out var owner) || owner != scope.Account.ProfileId) continue;
            var id = Key(NameBasedId.Names.OccurrenceReminder(taskId, reminder.Id));
            var hlc = await clocks.NextHlcAsync(scope.AccountId, "reminder_rule", id, ct);
            batch.Add(Upsert("reminder_rule", id, new()
            {
                ["create"] = Group(hlc, ("ProfileId", reminder.ProfileId), ("TaskId", taskId), ("CreatedAtUtc", stamp)),
                ["rule"] = Group(hlc, ("Anchor", (long)reminder.Anchor), ("OffsetMinutes", (long?)reminder.OffsetMinutes),
                    ("AbsoluteAtUtc", null), ("InsistentMinutes", (long?)reminder.InsistentMinutes), ("Enabled", reminder.Enabled ? 1L : 0L)),
                ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
            }));
        }
    }

    private async Task AddTagsAsync(List<IncomingChange> batch, Guid stream, string kind, string id, IReadOnlyList<string>? tags, CancellationToken ct)
    {
        foreach (var tag in tags ?? [])
        {
            if (await FindAsync(stream, "tag", tag, ct) is not { IsDeleted: false }) continue;
            var key = id + "|" + tag;
            var hlc = await clocks.NextHlcAsync(stream, kind, key, ct);
            batch.Add(Upsert(kind, key, new() { ["deleted"] = Group(hlc, ("DeletedAtUtc", null)) }));
        }
    }

    private async Task<WebEntity?> FindAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        await db.SyncEntities.AsNoTracking().SingleOrDefaultAsync(row => row.AccountId == stream && row.Kind == kind
            && row.EntityKey == key && row.PurgedAt == null && row.MovedTo == null, ct) is { } row ? new(row) : null;

    private static string Key(string input) => NameBasedId.Create(input).ToString("D");
    private static string? TimeText(TimeOnly? time) => time?.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static T? ReadSnapshot<T>(string? json) where T : class =>
        json is not null && JsonSerializer.Deserialize<Snapshot<T>>(json, SnapshotJson) is { V: 1 } snapshot ? snapshot.Payload : null;
}
