using System.Globalization;
using System.Text.Json;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Sync;

/// <summary>
/// The service surface's work tools of PLAN3 12.2 without the tool plumbing: reads come from the space streams the agent is a
/// live member of, limited to its allowed lists; every write is a change pushed through <see cref="IAgentPush"/>, so the Agent
/// column of 8.4, the hourly counters (E8), the labelled history and the revert of 12.7 apply to it exactly as they do to any
/// other push. Results carry user text only in the fields named in <see cref="AgentWorkToolNames"/>, and a refused call
/// answers a status code, never a message. The host binds these methods to its tool framework (names, descriptions, schemas).
/// </summary>
public sealed class AgentWorkService(IAgentWorkReads reads, IAgentPush push, AgentService agents, ServerChangeWriter changes, TimeProvider clock)
{
    private const int PageSize = 100;
    private const int MaxText = 20_000;
    private const int MaxTitleRunes = 500;
    private const int MaxSubtasks = 50;

    private static readonly string[] PriorityNames = ["none", "low", "normal", "high", "urgent"];

    private static readonly Dictionary<string, long> Statuses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["not-started"] = TaskStatuses.NotStarted,
        ["in-progress"] = TaskStatuses.InProgress,
        ["waiting"] = TaskStatuses.Waiting,
        ["needs-review"] = TaskStatuses.NeedsReview,
        ["done"] = TaskStatuses.Done,
        ["cancelled"] = TaskStatuses.Cancelled,
    };

    private static string StatusName(long status) => Statuses.FirstOrDefault(pair => pair.Value == status).Key ?? "not-started";

    private sealed record ListReach(Guid Id, string Name);

    private sealed record SpaceReach(Guid Id, string Name, bool AllowClose, IReadOnlyList<ListReach> Lists);

    private sealed record Reach(AgentRow Agent, IReadOnlyList<SpaceReach> Spaces)
    {
        public SpaceReach? SpaceOf(Guid id) => Spaces.FirstOrDefault(space => space.Id == id);
    }

    /// <summary>The agent, and the spaces and lists it may use: live memberships of spaces that allow agents, narrowed to the allowed lists.</summary>
    private async Task<(string? Refusal, Reach? Reach)> ReachAsync(Guid agentId, CancellationToken ct)
    {
        var agent = await reads.ReadAgentAsync(agentId, ct);
        if (agent is null || agent.RemovedAt is not null)
        {
            return (AgentToolStatus.NotFound, null);
        }

        if (agent.PausedAt is not null)
        {
            return (AgentToolStatus.Paused, null);
        }

        var members = await reads.LiveAgentMembersAsync(agentId, ct);
        var spaces = new List<SpaceReach>();
        foreach (var member in members)
        {
            var space = await reads.LiveSpaceAsync(member.SpaceId, ct);
            if (space is null)
            {
                continue;
            }

            var entity = new WebEntity(space);
            if (entity.Number("settings", "AgentsAllowed") != 1)
            {
                continue;
            }

            var allowed = member.AllowedContainers is null ? null : JsonSerializer.Deserialize(member.AllowedContainers, StoredJson.Default.StringArray);
            var lists = new List<ListReach>();
            var rows = await reads.ContainersAsync(member.SpaceId, ct);
            foreach (var row in rows)
            {
                var list = new WebEntity(row);
                if (list.IsDeleted || list.Text("archived", "ArchivedAtUtc") is not null || list.Text("name", "Name") is not { Length: > 0 } name
                    || !Guid.TryParse(row.EntityKey, out var id)
                    || (allowed is { Length: > 0 } && !allowed.Contains(row.EntityKey, StringComparer.OrdinalIgnoreCase)))
                {
                    continue;
                }

                lists.Add(new ListReach(id, name));
            }

            spaces.Add(new SpaceReach(member.SpaceId, entity.Text("name", "Name") ?? "Shared space", entity.Number("settings", "AllowAgentsToClose") == 1,
                [.. lists.OrderBy(list => list.Name, StringComparer.OrdinalIgnoreCase).ThenBy(list => list.Id)]));
        }

        return (null, new Reach(agent, [.. spaces.OrderBy(space => space.Name, StringComparer.OrdinalIgnoreCase).ThenBy(space => space.Id)]));
    }

    /// <summary>A task the agent may read: in a reachable list, not trashed, and not pointed at another agent.</summary>
    private sealed record Located(Guid StreamId, SpaceReach Space, string Key, WebEntity Entity);

    private async Task<(string? Refusal, Located? Task)> LocateAsync(Reach reach, string taskId, CancellationToken ct)
    {
        if (!Guid.TryParseExact(taskId, "D", out _))
        {
            return (AgentToolStatus.NotFound, null);
        }

        var streams = reach.Spaces.Select(space => space.Id).ToArray();
        var rows = await reads.TasksByKeyAsync(streams, taskId, ct);
        if (rows.Count != 1)
        {
            return (AgentToolStatus.NotFound, null);
        }

        var entity = new WebEntity(rows[0]);
        if (entity.IsDeleted)
        {
            return (AgentToolStatus.NotFound, null);
        }

        var space = reach.SpaceOf(rows[0].AccountId)!;
        if (entity.Id("place", "ContainerId") is not { } list || !space.Lists.Any(known => known.Id == list)
            || (entity.Text("agent", "AgentAssigneeId") is { Length: > 0 } assigned
                && !string.Equals(assigned, reach.Agent.Id.ToString("D"), StringComparison.OrdinalIgnoreCase)))
        {
            return (AgentToolStatus.Forbidden, null);
        }

        return (null, new Located(space.Id, space, taskId, entity));
    }

    private static string Me(Guid agentId) => new ActorId(ActorKind.Agent, agentId).ToString();

    private static string Instant(DateTimeOffset at) => at.UtcDateTime.ToString("o", CultureInfo.InvariantCulture);

    private static string? Date(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static bool Live(WebEntity task, DateTimeOffset now) =>
        task.Text("claim", "ClaimedById") is not null && task.Instant("claim", "ClaimExpiresAtUtc") > now;

    private static SyncGroupState Group(Hlc hlc, params (string Column, object? Value)[] fields) =>
        new(hlc, new SyncGroupValues(fields.ToDictionary(field => field.Column, field => field.Value)));

    private static IncomingChange Upsert(string kind, string key, Dictionary<string, SyncGroupState> groups)
    {
        var id = Guid.NewGuid().ToString("D");
        return new IncomingChange(id, SyncChange.Upsert(id, kind, key, groups), null);
    }

    /// <summary>The status group as an agent writes it: the base status only, so a custom state never outlives a change it does not match.</summary>
    private static SyncGroupState StatusGroup(Hlc hlc, long status, DateTimeOffset now) =>
        Group(hlc, ("Status", status), ("CustomStateId", null), ("CompletedAtUtc", status == TaskStatuses.Done ? Instant(now) : null),
            ("CancelledAtUtc", status == TaskStatuses.Cancelled ? Instant(now) : null));

    /// <summary>Pushes as the agent. Null is success; otherwise the status code of the first refusal (never its text).</summary>
    private async Task<TaskToolResult?> PushAsync(Guid agentId, string taskId, IReadOnlyList<IncomingChange> incoming, string? field, CancellationToken ct)
    {
        var (outcome, unavailable) = await push.PushAsAgentAsync(agentId, incoming, ct);
        if (outcome is null)
        {
            return new TaskToolResult(unavailable == AgentToolStatus.Paused ? AgentToolStatus.Paused : AgentToolStatus.NotFound, taskId);
        }

        if (outcome.Rejected.Count == 0)
        {
            return null;
        }

        switch (outcome.Rejected[0].Reason)
        {
            case SyncRejection.RateLimited:
                var agent = await reads.ReadAgentAsync(agentId, ct) ?? throw new InvalidOperationException("The agent vanished during a push.");
                return new TaskToolResult(AgentToolStatus.RateLimited, taskId, AgentService.RetryAfter(agent, clock.GetUtcNow()));
            case SyncRejection.Forbidden or SyncRejection.NotMember or SyncRejection.ServerOnly or SyncRejection.NotOwner:
                return new TaskToolResult(AgentToolStatus.Forbidden, taskId, Field: field);
            case SyncRejection.Invalid or SyncRejection.TooLarge or SyncRejection.ParentUnknown or SyncRejection.UnknownKind:
                return new TaskToolResult(AgentToolStatus.Invalid, taskId, Field: field);
            case SyncRejection.Purged or SyncRejection.Moved:
                return new TaskToolResult(AgentToolStatus.NotFound, taskId);
            default:
                return new TaskToolResult(AgentToolStatus.Conflict, taskId);
        }
    }

    /// <summary>Whether the agent created the task: its own change carried the task's create group.</summary>
    private async Task<bool> CreatedByAsync(Guid agentId, Located task, CancellationToken ct) =>
        await reads.TaskCreatedByAsync(task.StreamId, task.Key, agentId, ct);

    private sealed record WriteGate(string? Refusal, Located? Task, bool Claimant);

    /// <summary>
    /// Writes (12.2): a live claim by someone else refuses; with <paramref name="requireOwnership"/> the agent must hold the live
    /// claim, or (unless <paramref name="claimOnly"/>) have created the task.
    /// </summary>
    private async Task<WriteGate> AuthorizeWriteAsync(Guid agentId, string taskId, bool claimOnly, bool requireOwnership, CancellationToken ct)
    {
        var (refusal, reach) = await ReachAsync(agentId, ct);
        if (reach is null)
        {
            return new WriteGate(refusal, null, false);
        }

        var (denied, task) = await LocateAsync(reach, taskId, ct);
        if (task is null)
        {
            return new WriteGate(denied, null, false);
        }

        var live = Live(task.Entity, clock.GetUtcNow());
        var claimant = live && string.Equals(task.Entity.Text("claim", "ClaimedById"), Me(agentId), StringComparison.OrdinalIgnoreCase);
        if (live && !claimant)
        {
            return new WriteGate(AgentToolStatus.AlreadyClaimed, null, false);
        }

        if (requireOwnership && !claimant && (claimOnly || !await CreatedByAsync(agentId, task, ct)))
        {
            return new WriteGate(AgentToolStatus.NotClaimant, null, false);
        }

        return new WriteGate(null, task, claimant);
    }

    private const int MaxProposals = 20;
    private const int MaxProposalTitleRunes = 500;

    public async Task<ListSpacesResult> ListSpacesAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var (refusal, reach) = await ReachAsync(agentId, cancellationToken);
        if (reach is null)
        {
            return new ListSpacesResult(refusal!, [], []);
        }

        var spaces = reach.Spaces.Where(space => space.Lists.Count > 0).ToList();
        return new ListSpacesResult(AgentToolStatus.Ok,
            [.. spaces.Select(space => new AgentSpaceInfo(space.Id.ToString("D"), space.Name, "shared"))],
            [.. spaces.SelectMany(space => space.Lists.Select(list => new AgentListInfo(list.Id.ToString("D"), list.Name, space.Id.ToString("D"))))]);
    }

    public async Task<ListTasksResult> ListTasksAsync(Guid agentId, string? listId = null,
        string? status = null,
        bool? readyForAgent = null,
        bool? claimedByMe = null,
        string? text = null,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var (refusal, reach) = await ReachAsync(agentId, cancellationToken);
        if (reach is null)
        {
            return new ListTasksResult(refusal!, [], false);
        }

        long? wanted = null;
        if (status is { Length: > 0 })
        {
            if (!Statuses.TryGetValue(status, out var parsed))
            {
                return new ListTasksResult(AgentToolStatus.Invalid, [], false);
            }

            wanted = parsed;
        }

        var now = clock.GetUtcNow();
        var me = Me(agentId);
        var matches = new List<(string Key, AgentTaskSummary Summary)>();
        foreach (var space in reach.Spaces)
        {
            var lists = space.Lists.Where(list => listId is not { Length: > 0 } || string.Equals(list.Id.ToString("D"), listId, StringComparison.OrdinalIgnoreCase))
                .Select(list => list.Id.ToString("D")).ToArray();
            if (lists.Length == 0)
            {
                continue;
            }

            var rows = await reads.TasksInListsAsync(space.Id, lists, cancellationToken);
            foreach (var row in rows)
            {
                var task = new WebEntity(row);
                var live = Live(task, now);
                var title = task.Text("title", "Title");
                var notes = task.Text("notes", "Notes") ?? string.Empty;
                if (task.IsDeleted || title is null
                    || (wanted is { } only && (task.Number("status", "Status") ?? 0) != only)
                    || (readyForAgent is { } ready && (task.Number("agent", "AgentReady") == 1) != ready)
                    || (claimedByMe is true && !(live && string.Equals(task.Text("claim", "ClaimedById"), me, StringComparison.OrdinalIgnoreCase)))
                    || (text is { Length: > 0 } && !(title.Contains(text, StringComparison.OrdinalIgnoreCase) || notes.Contains(text, StringComparison.OrdinalIgnoreCase)))
                    || (task.Text("agent", "AgentAssigneeId") is { Length: > 0 } assigned && !string.Equals(assigned, agentId.ToString("D"), StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                matches.Add((row.EntityKey, new AgentTaskSummary(row.EntityKey, task.Text("place", "ContainerId") ?? string.Empty, title,
                    StatusName(task.Number("status", "Status") ?? 0), Date(task.Date("planned", "PlannedDate")), Date(task.Date("due", "DueDate")),
                    PriorityName(task.Number("priority", "Priority")), live ? task.Text("claim", "ClaimedById") : null,
                    live && task.Instant("claim", "ClaimExpiresAtUtc") is { } until ? Instant(until) : null, task.Number("agent", "AgentReady") == 1,
                    notes.Length > 200 ? notes[..200] : notes)));
            }
        }

        var page = matches.OrderBy(match => match.Key, StringComparer.Ordinal).Skip(Math.Max(0, offset)).Take(PageSize + 1).Select(match => match.Summary).ToList();
        return new ListTasksResult(AgentToolStatus.Ok, [.. page.Take(PageSize)], page.Count > PageSize);
    }

    private static string PriorityName(long? priority) =>
        priority is { } value && value >= 0 && value < PriorityNames.Length ? char.ToUpperInvariant(PriorityNames[value][0]) + PriorityNames[value][1..] : "Normal";

    public async Task<GetTaskResult> GetTaskAsync(Guid agentId, string taskId, CancellationToken cancellationToken)
    {
        var (refusal, reach) = await ReachAsync(agentId, cancellationToken);
        if (reach is null)
        {
            return new GetTaskResult(refusal!, taskId);
        }

        var (denied, located) = await LocateAsync(reach, taskId, cancellationToken);
        if (located is null)
        {
            return new GetTaskResult(denied!, taskId);
        }

        var key = located.Key;
        var subtaskRows = await reads.ChildrenOfTaskAsync(located.StreamId, "subtask", key, cancellationToken);
        var subtasks = subtaskRows.Select(row => (Row: row, Entity: new WebEntity(row))).Where(pair => !pair.Entity.IsDeleted && pair.Entity.Text("title", "Title") is not null)
            .OrderBy(pair => pair.Entity.Number("position", "Position") ?? 0).ThenBy(pair => pair.Row.EntityKey, StringComparer.Ordinal)
            .Select(pair => new AgentSubtaskInfo(pair.Row.EntityKey, pair.Entity.Text("title", "Title")!, StatusName(pair.Entity.Number("status", "Status") ?? 0))).ToList();
        var diaryRows = await reads.ChildrenOfTaskAsync(located.StreamId, "diary_entry", key, cancellationToken);
        var diary = diaryRows.Select(row => (Row: row, Entity: new WebEntity(row))).Where(pair => !pair.Entity.IsDeleted)
            .Select(pair => (pair.Row.EntityKey, At: pair.Entity.Instant("create", "EntryAtUtc") ?? pair.Entity.Instant("create", "CreatedAtUtc") ?? pair.Row.UpdatedAt,
                Author: pair.Entity.Text("create", "AuthorProfileId") ?? string.Empty, Text: pair.Entity.Text("entry", "RawMarkdown") ?? string.Empty))
            .OrderBy(entry => entry.At).ThenBy(entry => entry.EntityKey, StringComparer.Ordinal).TakeLast(50)
            .Select(entry => new AgentDiaryInfo(entry.EntityKey, Instant(entry.At), entry.Author, entry.Text)).ToList();

        var task = located.Entity;
        var live = Live(task, clock.GetUtcNow());
        return new GetTaskResult(AgentToolStatus.Ok, key, task.Text("place", "ContainerId"), StatusName(task.Number("status", "Status") ?? 0),
            Date(task.Date("planned", "PlannedDate")), Date(task.Date("due", "DueDate")), PriorityName(task.Number("priority", "Priority")),
            task.Number("estimate", "EstimateMinutes") is { } estimate ? (int)estimate : null,
            live ? task.Text("claim", "ClaimedById") : null, live && task.Instant("claim", "ClaimExpiresAtUtc") is { } until ? Instant(until) : null,
            task.Number("agent", "AgentReady") == 1,
            new TaskDataBlock(task.Text("title", "Title") ?? string.Empty, task.Text("notes", "Notes") ?? string.Empty, subtasks, diary));
    }

    public async Task<TaskToolResult> CreateTaskAsync(Guid agentId, string listId,
        string title,
        string? notes = null,
        string? plannedDate = null,
        string? dueDate = null,
        int? estimateMinutes = null,
        string? priority = null,
        string[]? subtasks = null,
        CancellationToken cancellationToken = default)
    {
        var (refusal, reach) = await ReachAsync(agentId, cancellationToken);
        if (reach is null)
        {
            return new TaskToolResult(refusal!, listId);
        }

        var space = Guid.TryParseExact(listId, "D", out var list) ? reach.Spaces.FirstOrDefault(s => s.Lists.Any(known => known.Id == list)) : null;
        if (space is null)
        {
            return new TaskToolResult(AgentToolStatus.Forbidden, listId);
        }

        var trimmed = title?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.EnumerateRunes().Count() > MaxTitleRunes)
        {
            return new TaskToolResult(AgentToolStatus.Invalid, listId, Field: "title");
        }

        if ((notes?.Length ?? 0) > MaxText)
        {
            return new TaskToolResult(AgentToolStatus.Invalid, listId, Field: "notes");
        }

        if (!TryDate(plannedDate, out var planned))
        {
            return new TaskToolResult(AgentToolStatus.Invalid, listId, Field: "plannedDate");
        }

        if (!TryDate(dueDate, out var due))
        {
            return new TaskToolResult(AgentToolStatus.Invalid, listId, Field: "dueDate");
        }

        if (!TryPriority(priority, out var parsedPriority))
        {
            return new TaskToolResult(AgentToolStatus.Invalid, listId, Field: "priority");
        }

        if (estimateMinutes is < 0 or > 1_000_000)
        {
            return new TaskToolResult(AgentToolStatus.Invalid, listId, Field: "estimateMinutes");
        }

        var titles = new List<string>();
        foreach (var subtask in (subtasks ?? []).Take(MaxSubtasks))
        {
            if (subtask?.Trim() is not { Length: > 0 } name || name.EnumerateRunes().Count() > MaxTitleRunes)
            {
                return new TaskToolResult(AgentToolStatus.Invalid, listId, Field: "subtasks");
            }

            titles.Add(name);
        }

        var taskKey = Guid.NewGuid().ToString("D");
        var now = clock.GetUtcNow();
        var siblings = await reads.TasksInListsAsync(space.Id, [listId.ToLowerInvariant()], cancellationToken);
        var last = siblings.Select(row => new WebEntity(row).Number("position", "Position") ?? 0).DefaultIfEmpty(-1024).Max();
        var position = last <= long.MaxValue - 1024 ? Math.Max(0, last + 1024) : last;
        var hlc = await changes.NextHlcAsync(space.Id, "task", taskKey, cancellationToken);
        var pushes = new List<IncomingChange>
        {
            Upsert("task", taskKey, new Dictionary<string, SyncGroupState>
            {
                ["create"] = Group(hlc, ("SpaceId", space.Id.ToString("D")), ("CreatedAtUtc", Instant(now)), ("RecurrenceOccurrenceKey", null)),
                ["title"] = Group(hlc, ("Title", trimmed)),
                ["notes"] = Group(hlc, ("Notes", notes ?? string.Empty)),
                ["place"] = Group(hlc, ("ContainerId", list.ToString("D")), ("SectionId", null)),
                ["status"] = StatusGroup(hlc, TaskStatuses.NotStarted, now),
                ["position"] = Group(hlc, ("Position", position)),
                ["priority"] = Group(hlc, ("Priority", (long)(parsedPriority ?? 2))),
                ["estimate"] = Group(hlc, ("EstimateMinutes", estimateMinutes is { } minutes ? (long)minutes : null)),
                ["category"] = Group(hlc, ("CapacityCategory", 0L)),
                ["planned"] = Group(hlc, ("PlannedDate", Date(planned)), ("PlannedTime", null), ("PlannedZoneId", null)),
                ["due"] = Group(hlc, ("DueDate", Date(due)), ("DueTime", null), ("DueZoneId", null)),
                ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
            }),
        };
        // The task is pushed first: a subtask is checked against its parent's list, and the parent exists only once its push commits.
        if (await PushAsync(agentId, taskKey, pushes, null, cancellationToken) is { } refusedTask)
        {
            return refusedTask;
        }

        pushes.Clear();
        var offset = 0L;
        foreach (var name in titles)
        {
            var key = Guid.NewGuid().ToString("D");
            var subtaskClock = await changes.NextHlcAsync(space.Id, "subtask", key, cancellationToken);
            pushes.Add(Upsert("subtask", key, new Dictionary<string, SyncGroupState>
            {
                ["create"] = Group(subtaskClock, ("TaskId", taskKey), ("CreatedAtUtc", Instant(now))),
                ["title"] = Group(subtaskClock, ("Title", name)),
                ["notes"] = Group(subtaskClock, ("Notes", string.Empty)),
                ["status"] = Group(subtaskClock, ("Status", 0L), ("CompletedAtUtc", null), ("CancelledAtUtc", null)),
                ["position"] = Group(subtaskClock, ("Position", offset += 1024)),
                ["deleted"] = Group(subtaskClock, ("DeletedAtUtc", null)),
            }));
        }

        if (pushes.Count > 0 && await PushAsync(agentId, taskKey, pushes, "subtasks", cancellationToken) is { } refusedSubtasks)
        {
            return refusedSubtasks;
        }

        return new TaskToolResult(AgentToolStatus.Created, taskKey);
    }

    public async Task<TaskToolResult> UpdateTaskAsync(Guid agentId, string taskId,
        string? title = null,
        string? notes = null,
        string? status = null,
        string? plannedDate = null,
        string? dueDate = null,
        int? estimateMinutes = null,
        string? priority = null,
        CancellationToken cancellationToken = default)
    {
        var gate = await AuthorizeWriteAsync(agentId, taskId, claimOnly: false, requireOwnership: true, cancellationToken);
        if (gate.Task is not { } task)
        {
            return new TaskToolResult(gate.Refusal!, taskId);
        }

        long? newStatus = null;
        if (status is { Length: > 0 })
        {
            if (!Statuses.TryGetValue(status, out var parsedStatus))
            {
                return new TaskToolResult(AgentToolStatus.Invalid, taskId, Field: "status");
            }

            // Only Done can be allowed: the service refuses an agent's Cancelled whatever the space says (8.4).
            if (TaskStatuses.IsTerminal(parsedStatus) && !(parsedStatus == TaskStatuses.Done && task.Space.AllowClose))
            {
                return new TaskToolResult(AgentToolStatus.Forbidden, taskId, Field: "status");
            }

            newStatus = parsedStatus;
        }

        var trimmed = title?.Trim();
        if (title is not null && (string.IsNullOrEmpty(trimmed) || trimmed.EnumerateRunes().Count() > MaxTitleRunes))
        {
            return new TaskToolResult(AgentToolStatus.Invalid, taskId, Field: "title");
        }

        if ((notes?.Length ?? 0) > MaxText)
        {
            return new TaskToolResult(AgentToolStatus.Invalid, taskId, Field: "notes");
        }

        if (!TryDate(plannedDate, out var planned))
        {
            return new TaskToolResult(AgentToolStatus.Invalid, taskId, Field: "plannedDate");
        }

        if (!TryDate(dueDate, out var due))
        {
            return new TaskToolResult(AgentToolStatus.Invalid, taskId, Field: "dueDate");
        }

        if (!TryPriority(priority, out var parsedPriority))
        {
            return new TaskToolResult(AgentToolStatus.Invalid, taskId, Field: "priority");
        }

        if (estimateMinutes is < 0 or > 1_000_000)
        {
            return new TaskToolResult(AgentToolStatus.Invalid, taskId, Field: "estimateMinutes");
        }

        var now = clock.GetUtcNow();
        var hlc = await changes.NextHlcAsync(task.StreamId, "task", taskId, cancellationToken);
        var groups = new Dictionary<string, SyncGroupState>(StringComparer.Ordinal);
        var entity = task.Entity;
        if (trimmed is not null)
        {
            groups["title"] = Group(hlc, ("Title", trimmed));
        }

        if (notes is not null)
        {
            groups["notes"] = Group(hlc, ("Notes", notes));
        }

        if (planned is not null)
        {
            groups["planned"] = Group(hlc, ("PlannedDate", Date(planned)), ("PlannedTime", null), ("PlannedZoneId", null));
        }

        if (due is not null)
        {
            groups["due"] = Group(hlc, ("DueDate", Date(due)), ("DueTime", entity.Text("due", "DueTime")), ("DueZoneId", entity.Text("due", "DueZoneId")));
        }

        if (estimateMinutes is { } minutes)
        {
            groups["estimate"] = Group(hlc, ("EstimateMinutes", (long)minutes));
        }

        if (parsedPriority is { } level)
        {
            groups["priority"] = Group(hlc, ("Priority", (long)level));
        }

        if (newStatus is { } target && target != (entity.Number("status", "Status") ?? 0))
        {
            groups["status"] = StatusGroup(hlc, target, now);
        }

        if (groups.Count > 0)
        {
            // A write by the claimant extends the claim inside the push itself.
            if (await PushAsync(agentId, taskId, [Upsert("task", taskId, groups)], newStatus is null ? null : "status", cancellationToken) is { } refused)
            {
                return refused;
            }
        }
        else if (gate.Claimant)
        {
            await agents.AgentClaimAsync(agentId, taskId, ClaimAction.Heartbeat, cancellationToken);
        }

        return new TaskToolResult(AgentToolStatus.Ok, taskId);
    }

    public async Task<TaskToolResult> AddUpdateAsync(Guid agentId, string taskId,
        string markdown,
        CancellationToken cancellationToken)
    {
        var gate = await AuthorizeWriteAsync(agentId, taskId, claimOnly: false, requireOwnership: false, cancellationToken);
        if (gate.Task is not { } task)
        {
            return new TaskToolResult(gate.Refusal!, taskId);
        }

        if (await DiaryAsync(agentId, task, markdown, cancellationToken) is { } refused)
        {
            return refused;
        }

        if (gate.Claimant)
        {
            await agents.AgentClaimAsync(agentId, taskId, ClaimAction.Heartbeat, cancellationToken);
        }

        return new TaskToolResult(AgentToolStatus.Ok, taskId);
    }

    public async Task<TaskToolResult> AskForHelpAsync(Guid agentId, string taskId,
        string question,
        CancellationToken cancellationToken)
    {
        var gate = await AuthorizeWriteAsync(agentId, taskId, claimOnly: true, requireOwnership: true, cancellationToken);
        if (gate.Task is not { } task)
        {
            return new TaskToolResult(gate.Refusal!, taskId);
        }

        var refused = await DiaryAsync(agentId, task, question, cancellationToken) ?? await SetStatusAsync(agentId, task, TaskStatuses.Waiting, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        await agents.MoveDelegationAsync(agentId, task.StreamId, task.Key, DelegationState.Question, question.Length > 4_000 ? question[..4_000] : question, cancellationToken);

        await agents.AgentClaimAsync(agentId, taskId, ClaimAction.Heartbeat, cancellationToken);
        return new TaskToolResult(AgentToolStatus.Ok, taskId);
    }

    public async Task<TaskToolResult> HandBackAsync(Guid agentId, string taskId,
        string summary,
        CancellationToken cancellationToken)
    {
        var gate = await AuthorizeWriteAsync(agentId, taskId, claimOnly: true, requireOwnership: true, cancellationToken);
        if (gate.Task is not { } task)
        {
            return new TaskToolResult(gate.Refusal!, taskId);
        }

        // A task delegated without a review, in a space that lets agents close, is done when handed back; otherwise a person reviews (12.8).
        var review = await agents.DelegationReviewRequiredAsync(agentId, task.StreamId, task.Key, cancellationToken);
        var finish = review == false && task.Space.AllowClose ? TaskStatuses.Done : TaskStatuses.NeedsReview;
        var refused = await DiaryAsync(agentId, task, summary, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        // A finished task cannot be released, so a closing hand-back gives the claim up first.
        ClaimOperation? early = null;
        if (finish == TaskStatuses.Done)
        {
            early = await agents.AgentClaimAsync(agentId, taskId, ClaimAction.Release, cancellationToken);
            if (early.Error is { } earlyError)
            {
                return new TaskToolResult(earlyError, taskId, early.RetryAfterSeconds);
            }
        }

        refused = await SetStatusAsync(agentId, task, finish, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        await agents.MoveDelegationAsync(agentId, task.StreamId, task.Key, DelegationState.Done, null, cancellationToken);
        if (early is not null)
        {
            return new TaskToolResult(AgentToolStatus.Ok, taskId);
        }

        var released = await agents.AgentClaimAsync(agentId, taskId, ClaimAction.Release, cancellationToken);
        return released.Error is { } error ? new TaskToolResult(error, taskId, released.RetryAfterSeconds) : new TaskToolResult(AgentToolStatus.Ok, taskId);
    }

    /// <summary>A diary entry written as this agent: its create group names it as the author, which the permission check requires.</summary>
    private async Task<TaskToolResult?> DiaryAsync(Guid agentId, Located task, string? markdown, CancellationToken ct)
    {
        if ((markdown?.Length ?? 0) > MaxText)
        {
            return new TaskToolResult(AgentToolStatus.Invalid, task.Key, Field: "markdown");
        }

        var key = Guid.NewGuid().ToString("D");
        var now = clock.GetUtcNow();
        var hlc = await changes.NextHlcAsync(task.StreamId, "diary_entry", key, ct);
        var refused = await PushAsync(agentId, task.Key, [Upsert("diary_entry", key, new Dictionary<string, SyncGroupState>
        {
            ["create"] = Group(hlc, ("TaskId", task.Key), ("AuthorProfileId", agentId.ToString("D")), ("EntryAtUtc", Instant(now)), ("CreatedAtUtc", Instant(now))),
            ["entry"] = Group(hlc, ("RawMarkdown", markdown ?? string.Empty), ("EditedAtUtc", null)),
            ["deleted"] = Group(hlc, ("DeletedAtUtc", null), ("RemovedByOwner", 0L)),
        })], "markdown", ct);
        if (refused is null)
        {
            // On a task linked to a GitHub issue the update flows to the issue through the runner, signed with the agent's name (12.8).
            await agents.QueueGitHubCommentAsync(agentId, task.StreamId, task.Key, key, ct);
        }

        return refused;
    }

    private async Task<TaskToolResult?> SetStatusAsync(Guid agentId, Located task, long status, CancellationToken ct)
    {
        var hlc = await changes.NextHlcAsync(task.StreamId, "task", task.Key, ct);
        return await PushAsync(agentId, task.Key, [Upsert("task", task.Key, new Dictionary<string, SyncGroupState>
        {
            ["status"] = StatusGroup(hlc, status, clock.GetUtcNow()),
        })], "status", ct);
    }

    private static bool TryDate(string? value, out DateOnly? date)
    {
        date = null;
        if (value is not { Length: > 0 })
        {
            return true;
        }

        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return false;
        }

        date = parsed;
        return true;
    }

    private static bool TryPriority(string? value, out int? priority)
    {
        priority = null;
        if (value is not { Length: > 0 })
        {
            return true;
        }

        var index = Array.FindIndex(PriorityNames, name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        priority = index;
        return true;
    }

    /// <summary>The spaces a call may touch: the named one, or all the agent can reach when none is named. Only spaces with a list are the agent's.</summary>
    private static (string? Refusal, IReadOnlyList<SpaceReach> Spaces) Choose(Reach reach, string? spaceId)
    {
        var usable = reach.Spaces.Where(space => space.Lists.Count > 0).ToList();
        if (spaceId is not { Length: > 0 })
        {
            return (null, usable);
        }

        return Guid.TryParseExact(spaceId, "D", out var id) && usable.FirstOrDefault(space => space.Id == id) is { } chosen
            ? (null, [chosen])
            : (AgentToolStatus.Forbidden, []);
    }

    private async Task<List<(SpaceReach Space, WebEntity Entity, string Key, DateTimeOffset UpdatedAt)>> EntitiesAsync(IReadOnlyList<SpaceReach> spaces, string kind, CancellationToken ct)
    {
        var found = new List<(SpaceReach, WebEntity, string, DateTimeOffset)>();
        foreach (var space in spaces)
        {
            var rows = await reads.EntitiesOfKindAsync(space.Id, kind, ct);
            foreach (var row in rows)
            {
                var entity = new WebEntity(row);
                if (!entity.IsDeleted)
                {
                    found.Add((space, entity, row.EntityKey, row.UpdatedAt));
                }
            }
        }

        return found;
    }

    public async Task<ReadPadResult> ReadPadAsync(Guid agentId, string? spaceId = null,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var (refusal, reach) = await ReachAsync(agentId, cancellationToken);
        if (reach is null)
        {
            return new ReadPadResult(refusal!, [], false);
        }

        var (denied, spaces) = Choose(reach, spaceId);
        if (denied is not null)
        {
            return new ReadPadResult(denied, [], false);
        }

        var notes = (await EntitiesAsync(spaces, "pad", cancellationToken))
            .Where(pad => pad.Entity.Text("archived", "ArchivedAtUtc") is null && (pad.Entity.Number("create", "Kind") ?? 0) == 0)
            .OrderByDescending(pad => pad.UpdatedAt).ThenBy(pad => pad.Key, StringComparer.Ordinal)
            .Skip(Math.Max(0, offset)).Take(PageSize + 1).ToList();
        return new ReadPadResult(AgentToolStatus.Ok,
            [.. notes.Take(PageSize).Select(pad => new AgentPadNote(pad.Key, pad.Space.Id.ToString("D"), pad.Entity.Text("text", "RawMarkdown") ?? string.Empty, Instant(pad.UpdatedAt)))],
            notes.Count > PageSize);
    }

    public async Task<ProposeToolResult> ProposeTasksAsync(Guid agentId, ProposedTaskArgument[] tasks,
        string? padItemId = null,
        string? spaceId = null,
        CancellationToken cancellationToken = default)
    {
        var (refusal, reach) = await ReachAsync(agentId, cancellationToken);
        if (reach is null)
        {
            return new ProposeToolResult(refusal!, []);
        }

        var (denied, spaces) = Choose(reach, spaceId);
        if (denied is not null)
        {
            return new ProposeToolResult(denied, []);
        }

        SpaceReach? space = null;
        if (padItemId is { Length: > 0 })
        {
            var pad = (await EntitiesAsync(spaces, "pad", cancellationToken)).FirstOrDefault(item => string.Equals(item.Key, padItemId, StringComparison.OrdinalIgnoreCase));
            if (pad.Entity is null)
            {
                return new ProposeToolResult(AgentToolStatus.NotFound, []);
            }

            space = pad.Space;
        }
        else if (spaces.Count == 1)
        {
            space = spaces[0];
        }

        if (space is null)
        {
            return new ProposeToolResult(spaces.Count == 0 ? AgentToolStatus.Forbidden : AgentToolStatus.Invalid, [], Field: spaces.Count == 0 ? null : "spaceId");
        }

        var list = (tasks ?? []).ToList();
        if (list.Count is 0 or > MaxProposals || list.Any(task => task is null || task.Title is not { Length: > 0 } || task.Title.Trim().Length is 0 || task.Title.Trim().EnumerateRunes().Count() > MaxProposalTitleRunes))
        {
            return new ProposeToolResult(AgentToolStatus.Invalid, [], Field: "tasks");
        }

        if (list.Any(task => (task.Notes?.Length ?? 0) > MaxText || (task.QuickAddText?.Length ?? 0) > 2_000))
        {
            return new ProposeToolResult(AgentToolStatus.Invalid, [], Field: "tasks");
        }

        var now = clock.GetUtcNow();
        var pending = (await EntitiesAsync([space], "task_proposal", cancellationToken)).Count(row => (row.Entity.Number("state", "State") ?? 0) == 0);
        if (pending + list.Count > 100)
        {
            return new ProposeToolResult(AgentToolStatus.Invalid, [], Field: "tasks");
        }

        var ids = new List<string>();
        var pushes = new List<IncomingChange>();
        foreach (var task in list)
        {
            var key = Guid.NewGuid().ToString("D");
            var hlc = await changes.NextHlcAsync(space.Id, "task_proposal", key, cancellationToken);
            // Only the create group: the decision groups are a person's to write (permission matrix), and a missing one is "pending".
            pushes.Add(Upsert("task_proposal", key, new Dictionary<string, SyncGroupState>
            {
                ["create"] = Group(hlc, ("SpaceId", space.Id.ToString("D")), ("AgentId", agentId.ToString("D")),
                    ("SourcePadItemId", padItemId is { Length: > 0 } ? padItemId.ToLowerInvariant() : null), ("Title", task.Title.Trim()),
                    ("NotesMarkdown", task.Notes ?? string.Empty), ("QuickAddText", string.IsNullOrWhiteSpace(task.QuickAddText) ? null : task.QuickAddText.Trim()),
                    ("CreatedAtUtc", Instant(now))),
            }));
            ids.Add(key);
        }

        return await PushKindAsync(agentId, pushes, "tasks", failure => new ProposeToolResult(failure.Status, [], failure.RetryAfterSeconds, failure.Field),
            () => new ProposeToolResult(AgentToolStatus.Created, ids), cancellationToken);
    }

    /// <summary>Pushes and turns a refusal into the result's own type; only the code leaves, never text.</summary>
    private async Task<T> PushKindAsync<T>(Guid agentId, IReadOnlyList<IncomingChange> pushes, string field, Func<TaskToolResult, T> failed, Func<T> success, CancellationToken ct)
    {
        var refused = await PushAsync(agentId, string.Empty, pushes, field, ct);
        return refused is null ? success() : failed(refused);
    }

    public async Task<ReadPageResult> ReadPageAsync(Guid agentId, string? pageId = null,
        string? spaceId = null,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var (refusal, reach) = await ReachAsync(agentId, cancellationToken);
        if (reach is null)
        {
            return new ReadPageResult(refusal!, [], false);
        }

        var (denied, spaces) = Choose(reach, spaceId);
        if (denied is not null)
        {
            return new ReadPageResult(denied, [], false);
        }

        var pages = (await EntitiesAsync(spaces, "page", cancellationToken)).Where(page => page.Entity.Text("create", "DailyDate") is null).ToList();
        if (pageId is { Length: > 0 })
        {
            var page = pages.FirstOrDefault(item => string.Equals(item.Key, pageId, StringComparison.OrdinalIgnoreCase));
            return page.Entity is null
                ? new ReadPageResult(AgentToolStatus.NotFound, [], false, pageId)
                : new ReadPageResult(AgentToolStatus.Ok, [], false, page.Key, new PageDataBlock(page.Entity.Text("title", "Title") ?? string.Empty, page.Entity.Text("text", "RawMarkdown") ?? string.Empty));
        }

        var listed = pages.OrderBy(page => page.Entity.Text("title", "Title") ?? string.Empty, StringComparer.OrdinalIgnoreCase).ThenBy(page => page.Key, StringComparer.Ordinal)
            .Skip(Math.Max(0, offset)).Take(PageSize + 1).ToList();
        return new ReadPageResult(AgentToolStatus.Ok,
            [.. listed.Take(PageSize).Select(page => new AgentPageInfo(page.Key, page.Space.Id.ToString("D"), page.Entity.Text("tree", "ParentPageId"), page.Entity.Text("title", "Title") ?? string.Empty, Instant(page.UpdatedAt)))],
            listed.Count > PageSize);
    }

    public async Task<PageToolResult> WritePageAsync(Guid agentId, string title,
        string markdown,
        string? pageId = null,
        string? parentPageId = null,
        string? spaceId = null,
        CancellationToken cancellationToken = default)
    {
        var (refusal, reach) = await ReachAsync(agentId, cancellationToken);
        if (reach is null)
        {
            return new PageToolResult(refusal!, pageId);
        }

        var (denied, spaces) = Choose(reach, spaceId);
        if (denied is not null)
        {
            return new PageToolResult(denied, pageId);
        }

        var cleanTitle = (title ?? string.Empty).Trim();
        if (cleanTitle.Length is 0 || cleanTitle.EnumerateRunes().Count() > 200)
        {
            return new PageToolResult(AgentToolStatus.Invalid, pageId, Field: "title");
        }

        if ((markdown?.Length ?? 0) > 200_000)
        {
            return new PageToolResult(AgentToolStatus.Invalid, pageId, Field: "markdown");
        }

        var pages = await EntitiesAsync(spaces, "page", cancellationToken);
        if (pageId is { Length: > 0 })
        {
            var page = pages.FirstOrDefault(item => string.Equals(item.Key, pageId, StringComparison.OrdinalIgnoreCase));
            if (page.Entity is null || page.Entity.Text("create", "DailyDate") is not null)
            {
                return new PageToolResult(AgentToolStatus.NotFound, pageId);
            }

            var existing = page.Space.Id;
            var hlc = await changes.NextHlcAsync(existing, "page", page.Key, cancellationToken);
            return await PushKindAsync(agentId, [Upsert("page", page.Key, new Dictionary<string, SyncGroupState>
            {
                ["title"] = Group(hlc, ("Title", cleanTitle)),
                ["text"] = Group(hlc, ("RawMarkdown", markdown ?? string.Empty)),
            })], "markdown", failure => new PageToolResult(failure.Status, pageId, failure.RetryAfterSeconds, failure.Field), () => new PageToolResult(AgentToolStatus.Ok, page.Key), cancellationToken);
        }

        if (spaces.Count != 1)
        {
            return new PageToolResult(spaces.Count == 0 ? AgentToolStatus.Forbidden : AgentToolStatus.Invalid, null, Field: spaces.Count == 0 ? null : "spaceId");
        }

        var space = spaces[0];
        string? parent = null;
        if (parentPageId is { Length: > 0 })
        {
            var found = pages.FirstOrDefault(item => item.Space.Id == space.Id && string.Equals(item.Key, parentPageId, StringComparison.OrdinalIgnoreCase));
            if (found.Entity is null)
            {
                return new PageToolResult(AgentToolStatus.NotFound, null, Field: "parentPageId");
            }

            parent = found.Key;
        }

        var key = Guid.NewGuid().ToString("D");
        var now = clock.GetUtcNow();
        var last = pages.Where(item => item.Space.Id == space.Id && item.Entity.Text("tree", "ParentPageId") == parent)
            .Select(item => item.Entity.Number("position", "Position") ?? 0).DefaultIfEmpty(-1024).Max();
        var createdHlc = await changes.NextHlcAsync(space.Id, "page", key, cancellationToken);
        return await PushKindAsync(agentId, [Upsert("page", key, new Dictionary<string, SyncGroupState>
        {
            ["create"] = Group(createdHlc, ("SpaceId", space.Id.ToString("D")), ("DailyDate", null), ("CreatedAtUtc", Instant(now))),
            ["title"] = Group(createdHlc, ("Title", cleanTitle)),
            ["text"] = Group(createdHlc, ("RawMarkdown", markdown ?? string.Empty)),
            ["tree"] = Group(createdHlc, ("ParentPageId", parent)),
            ["position"] = Group(createdHlc, ("Position", Math.Max(0, last + 1024))),
            ["deleted"] = Group(createdHlc, ("DeletedAtUtc", null)),
        })], "markdown", failure => new PageToolResult(failure.Status, null, failure.RetryAfterSeconds, failure.Field), () => new PageToolResult(AgentToolStatus.Created, key), cancellationToken);
    }
}
