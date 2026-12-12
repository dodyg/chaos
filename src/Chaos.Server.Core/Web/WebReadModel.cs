using Chaos.Domain.Time;
using System.Globalization;
using System.Text.Json;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Sync;
using Chaos.Server.Ports;

namespace Chaos.Server.Web;






internal sealed record WebDayMember(string Key, string TaskKey, long Position, WebEntity? Entity)
{
    public bool IsActive => Entity?.Text("removed", "RemovedAtUtc") is null;
}

internal sealed record WebDayPlan(string Key, bool Exists, string? WeekKey, long? WeekRevision, IReadOnlyList<WebDayMember> Members)
{
    /// <summary>The plan's My Day sections, in order. A week-seeded plan that does not exist yet has none.</summary>
    public IReadOnlyList<WebDaySection> Sections { get; init; } = [];
}

/// <summary>A shared space the caller belongs to, with the caller's role there.</summary>
internal sealed record SpaceAccess(Guid Id, string Name, short Role, string? ColorKey, string? Icon)
{
    /// <summary>Owner and Editor roles may change a space's tasks; a Viewer may only read and comment (PLAN3 8.4).</summary>
    public bool CanChange => Role is SpaceMember.OwnerRole or SpaceMember.EditorRole;
}

/// <summary>
/// What a web session may read: its account stream, and the stream of every space where the account is a live member
/// (<see cref="SpaceMembershipCache"/>). It is built for each request from the account's membership version, so a removed
/// member's next request no longer sees the space.
/// </summary>
internal sealed record ReadScope(Account Account, IReadOnlyList<SpaceAccess> Spaces)
{
    private IReadOnlyDictionary<Guid, SpaceAccess> ById { get; } = Spaces.ToDictionary(space => space.Id);

    public Guid AccountId => Account.Id;

    /// <summary>The account stream and every member space stream.</summary>
    public Guid[] StreamIds => [.. Spaces.Select(space => space.Id).Append(Account.Id)];

    public SpaceAccess? Space(Guid id) => ById.GetValueOrDefault(id);

    /// <summary>Task changes need the Editor role in a shared space. The Personal space is the caller's own.</summary>
    public bool CanChange(Guid spaceId) => spaceId == Account.PersonalSpaceId || ById.GetValueOrDefault(spaceId)?.CanChange == true;

    /// <summary>
    /// A row is readable when it sits in one of the member space streams, or in the account stream with the Personal space
    /// as its own. A moved row's account-stream tombstone has no groups, so it fails this like any row without a space.
    /// </summary>
    public bool IsReadable(Guid streamId, WebEntity entity) =>
        streamId != Account.Id || (Account.PersonalSpaceId is { } spaceId && entity.Id("create", "SpaceId") == spaceId);

    /// <summary>The space a list or task stored in <paramref name="streamId"/> belongs to.</summary>
    public Guid SpaceOf(Guid streamId, WebEntity entity) =>
        streamId == Account.Id ? entity.Id("create", "SpaceId") ?? Guid.Empty : streamId;

    /// <summary>The stream that holds a space's entities: the account stream for the Personal space, the space stream otherwise.</summary>
    public Guid StreamOf(Guid spaceId) => spaceId == Account.PersonalSpaceId ? Account.Id : spaceId;
}

/// <summary>Projects the sync groups of the caller's readable streams into the mobile web views.</summary>
internal sealed partial class WebReadModel(IWebReadStore store, SpaceMembershipCache memberships, TimeProvider clock)
{
    internal const int NotStarted = 0;
    internal const int Done = WebStatus.Done;
    internal const int Cancelled = WebStatus.Cancelled;

    /// <summary><c>Tasks.AssignMode</c> 1: each assignee completes the task (0, anyone of them, is the default).</summary>
    internal const long AssignModeEach = 1;

    public Task<Account?> AccountAsync(Guid accountId, CancellationToken ct) =>
        store.FindLiveAccountAsync(accountId, ct);

    /// <summary>The account with its live shared spaces, each with its name and look, ordered by name.</summary>
    public async Task<ReadScope?> ScopeAsync(Guid accountId, CancellationToken ct)
    {
        if (await AccountAsync(accountId, ct) is not { } account)
        {
            return null;
        }

        var membership = await memberships.GetAsync(store, account.Id, ct);
        var ids = membership.Roles.Keys.ToArray();
        var rows = await store.EntitiesAsync([.. ids, account.Id], "space", false, ct);
        var spaces = ids.Select(id =>
        {
            var entity = rows.Where(row => row.AccountId == id && row.EntityKey == id.ToString("D")).Select(row => new WebEntity(row))
                .FirstOrDefault();
            return new SpaceAccess(id, entity?.Text("name", "Name") is { Length: > 0 } name ? name : "Shared space",
                membership.Roles[id], entity?.Text("look", "ColorKey"), entity?.Text("look", "Icon"));
        });
        return new ReadScope(account, [.. spaces.OrderBy(space => space.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(space => space.Id)]);
    }

    public async Task<WebSearchResult> SearchAsync(ReadScope scope, string query, CancellationToken ct)
    {
        var streams = scope.StreamIds;
        var rows = await store.SearchAsync(streams, query, ct);
        var lists = (await ListsAsync(scope, ct)).Spaces.SelectMany(space => space.Lists).ToDictionary(list => list.Id);
        var results = new List<WebSearchItem>();
        foreach (var row in rows)
        {
            var entity = new WebEntity(row);
            if (entity.IsDeleted || !scope.IsReadable(row.AccountId, entity)
                || !Guid.TryParse(row.EntityKey, out var id))
            {
                continue;
            }

            var text = entity.Text("text", "RawMarkdown") ?? "";
            var spaceName = scope.Space(row.AccountId)?.Name;
            if (row.Kind == "task")
            {
                var task = ReadTask(row.AccountId, row.EntityKey, entity, scope, includeNotes: true);
                if (task is null || !lists.TryGetValue(task.ListId, out var list)) continue;
                results.Add(new("task", id, task.Title, SearchSnippet(task.Notes, query), list.Name, task.IsTerminal, spaceName));
            }
            else if (row.Kind == "page")
            {
                // A locked page's body is a password-encrypted envelope (the PWA and desktop lock it before saving). The server cannot read
                // it, so only the title can match, and the envelope is never shown as a snippet.
                var pageTitle = entity.Text("title", "Title") ?? "Untitled";
                var locked = IsLockedText(text);
                if (locked && !pageTitle.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                results.Add(new("page", id, pageTitle, locked ? null : SearchSnippet(text, query),
                    entity.Date("create", "DailyDate") is { } date ? $"Daily page · {date:yyyy-MM-dd}" : "Page", SpaceName: spaceName));
            }
            else if (row.Kind == "pad" && (entity.Number("create", "Kind") ?? 0) == 0 && !IsLockedText(text))
            {
                var first = text.Split('\n').FirstOrDefault(line => !string.IsNullOrWhiteSpace(line))?.Trim() ?? "Empty note";
                results.Add(new("pad", id, first.Length > 100 ? first[..100] : first, SearchSnippet(text, query),
                    entity.Text("archived", "ArchivedAtUtc") is null ? "Pad note" : "Archived note", SpaceName: spaceName));
            }
            if (results.Count > 100) return new(results.Take(100).ToList(), true);
        }
        return new(results, false);
    }

    /// <summary>Text locked with a password starts with this marker; see <c>lock.ts</c> in the desktop frontend for the envelope.</summary>
    internal const string LockedPrefix = "chaos-lock:";

    internal static bool IsLockedText(string? text) => text?.StartsWith(LockedPrefix, StringComparison.Ordinal) == true;

    private static string? SearchSnippet(string? text, string query)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return null;
        var start = Math.Max(0, index - 45);
        var length = Math.Min(text.Length - start, Math.Max(140, query.Length));
        var excerpt = string.Join(" ", text.Substring(start, length).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return (start > 0 ? "…" : "") + excerpt + (start + length < text.Length ? "…" : "");
    }

    public async Task<WebAppearance> AppearanceAsync(Account account, CancellationToken ct)
    {
        if (account.ProfileId is not { } profile) return new(null, null);
        var key = profile.ToString("D");
        var row = await store.EntityAsync([account.Id], "profile", key, true, ct);
        if (row is null) return new(null, null);
        var entity = new WebEntity(row);
        return new(entity.Text("appearance", "AppearanceTheme"), entity.Text("day_background", "DayBackground"));
    }

    public async Task<WebToday> TodayAsync(ReadScope scope, CancellationToken ct)
    {
        var (today, zone) = await LocalDayAsync(scope.Account, clock.GetUtcNow(), ct);
        var meetings = MeetingsOn(await MeetingCachesAsync(scope.Account, ct), today, zone);
        var plan = await DayPlanAsync(scope, today, ct);
        var members = plan is null ? [] : OrderedDayMembers(plan).ToArray();
        var sections = plan?.Sections ?? [];
        var dailyPage = await DailyPageAsync(scope, today, ct);
        var diary = await DiaryOnAsync(scope, today, zone, ct);
        if (members.Length == 0)
        {
            return new WebToday(today, [], meetings) { Sections = sections, DailyPage = dailyPage, Diary = diary };
        }

        var lists = (await ListsAsync(scope, ct)).Spaces.SelectMany(space => space.Lists).Select(list => list.Id).ToHashSet();
        var tasks = (await TasksByKeyAsync(scope, members.Select(member => member.TaskKey).Distinct().ToArray(), ct))
            .Where(task => lists.Contains(task.ListId)).ToDictionary(task => task.Id.ToString("D"));
        var sectionIds = sections.Select(section => section.Id).ToHashSet(StringComparer.Ordinal);
        var sectionOf = new Dictionary<string, string?>();
        foreach (var member in members)
        {
            // The first membership row of a task decides, as the order does; a section that no longer exists leaves the task unsectioned.
            var section = member.Entity?.Text("section", "SectionId");
            sectionOf.TryAdd(member.TaskKey, section is not null && sectionIds.Contains(section) ? section : null);
        }

        var ordered = members.Select(item => item.TaskKey).Distinct().Where(tasks.ContainsKey)
            .Select(key => tasks[key] with { IsOnMyDay = true, DaySectionId = sectionOf.GetValueOrDefault(key) }).ToArray();
        return new WebToday(today, [.. TasksWithAssignees(scope, ordered, await AssigneesAsync(scope, ordered, ct))], meetings)
        {
            Sections = sections,
            DailyPage = dailyPage,
            Diary = diary,
        };
    }

    /// <summary>The day's daily page of the Personal space, when it has text. Its id is the name-based one the desktop derives from the space and date.</summary>
    private async Task<WebDailyPage?> DailyPageAsync(ReadScope scope, DateOnly date, CancellationToken ct)
    {
        if (scope.Account.PersonalSpaceId is not { } space) return null;
        var key = NameBasedId.Create(NameBasedId.Names.DailyPage(space.ToString("D"), date));
        var row = await store.EntityAsync([scope.Account.Id], "page", key.ToString("D"), false, ct);
        if (row is null) return null;
        var entity = new WebEntity(row);
        var text = entity.Text("text", "RawMarkdown");
        return entity.IsDeleted || !InPersonalSpace(entity, scope.Account) || string.IsNullOrWhiteSpace(text) ? null : new WebDailyPage(key, text);
    }

    /// <summary>The diary entries the caller wrote on their own tasks during the local day, oldest first, with each task's title.</summary>
    private async Task<IReadOnlyList<WebDayDiaryUpdate>> DiaryOnAsync(ReadScope scope, DateOnly date, ChaosZone zone, CancellationToken ct)
    {
        if (scope.Account.ProfileId is not { } profile) return [];
        // A zone's offset is at most a day, so entries of the neighbouring UTC dates cover the whole local day; the exact bounds are applied below.
        var from = date.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var before = date.AddDays(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var rows = await store.DiaryBetweenAsync(scope.Account.Id, profile.ToString("D"), from, before, ct);
        if (rows.Count == 0) return [];

        var start = ChaosZone.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone);
        var end = ChaosZone.ConvertTimeToUtc(date.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone);
        var entries = new List<(Guid Id, Guid Task, DateTimeOffset At, string Markdown)>();
        foreach (var row in rows)
        {
            var entity = new WebEntity(row);
            var at = entity.Instant("create", "EntryAtUtc");
            var task = entity.Id("create", "TaskId");
            if (entity.IsDeleted || at is not { } instant || task is not { } taskId || instant.UtcDateTime < start || instant.UtcDateTime >= end) continue;
            if (!Guid.TryParse(row.EntityKey, out var id)) continue;
            if (entity.Text("entry", "RawMarkdown") is { Length: > 0 } markdown) entries.Add((id, taskId, instant, markdown));
        }

        if (entries.Count == 0) return [];
        var titles = (await TasksByKeyAsync(scope, [.. entries.Select(entry => entry.Task.ToString("D")).Distinct()], ct)).ToDictionary(task => task.Id, task => task.Title);
        return [.. entries.Where(entry => titles.ContainsKey(entry.Task)).OrderBy(entry => entry.At).ThenBy(entry => entry.Id)
            .Select(entry => new WebDayDiaryUpdate(entry.Id, entry.Task, titles[entry.Task], entry.At,
                ChaosZone.ConvertTime(entry.At, zone).ToString("HH:mm", CultureInfo.InvariantCulture), entry.Markdown))];
    }

    /// <summary>The sections the day plan row stores, in order; a value that is not a list of {id, name} counts as none.</summary>
    internal static IReadOnlyList<WebDaySection> ReadSections(WebEntity plan)
    {
        if (plan.Text("sections", "SectionsJson") is not { Length: > 0 } json) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            var sections = new List<WebDaySection>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                string? id = null, name = null;
                if (element.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.Value.ValueKind != JsonValueKind.String) continue;
                        if (property.Name.Equals("id", StringComparison.OrdinalIgnoreCase)) id = property.Value.GetString();
                        else if (property.Name.Equals("name", StringComparison.OrdinalIgnoreCase)) name = property.Value.GetString();
                    }
                }

                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name)) sections.Add(new WebDaySection(id, name));
            }

            return sections;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static IOrderedEnumerable<WebDayMember> OrderedDayMembers(WebDayPlan plan) =>
        plan.Members.Where(item => item.IsActive).OrderBy(item => item.Position).ThenBy(item => item.TaskKey, StringComparer.Ordinal);

    public async Task<HashSet<string>> OpenDayTaskKeysAsync(ReadScope scope, string[] keys, CancellationToken ct)
    {
        if (keys.Length == 0) return [];
        var lists = (await ListsAsync(scope, ct)).Spaces.SelectMany(space => space.Lists).Select(list => list.Id).ToHashSet();
        return (await TasksByKeyAsync(scope, keys, ct)).Where(task => !task.IsTerminal && lists.Contains(task.ListId))
            .Select(task => task.Id.ToString("D")).ToHashSet();
    }

    private sealed record MeetingCache(string SourceId, string? Color, bool CountsAsBusy, CalendarCacheSnapshot? Snapshot);

    private async Task<IReadOnlyList<MeetingCache>> MeetingCachesAsync(Account account, CancellationToken ct)
    {
        var sources = (await store.EntitiesAsync([account.Id], "calendar_source", true, ct))
            .Select(row => (row.EntityKey, Entity: new WebEntity(row)))
            .Where(source => !source.Entity.IsDeleted && source.Entity.Number("enabled", "Enabled") == 1)
            .ToArray();
        if (sources.Length == 0) return [];
        var caches = (await store.EntitiesAsync([account.Id], "calendar_cache", true, ct)).ToDictionary(row => row.EntityKey);
        return [.. sources.Select(source => new MeetingCache(source.EntityKey, source.Entity.Text("look", "Color"),
            source.Entity.Number("busy", "CountsAsBusy") == 1,
            caches.TryGetValue(source.EntityKey, out var row) ? JsonSerializer.Deserialize(row.Groups, StoredJson.Default.CalendarCacheSnapshot) : null))];
    }

    /// <summary>The task with its diary, assignees and My Day membership, or null when the caller cannot read it or its list.</summary>
    public async Task<WebTask?> TaskDetailAsync(ReadScope scope, Guid taskId, CancellationToken ct)
    {
        if (await TaskStateAsync(scope, taskId, ct) is not { } state)
        {
            return null;
        }

        var (today, _) = await LocalDayAsync(scope.Account, clock.GetUtcNow(), ct);
        var plan = await DayPlanAsync(scope, today, ct);
        var assignees = state.StreamId == scope.AccountId ? [] :
            (await AssigneesAsync(scope, state.StreamId, [taskId], ct)).GetValueOrDefault(taskId) ?? [];
        return state.Task with
        {
            IsOnMyDay = plan?.Members.Any(item => item.IsActive && item.TaskKey == taskId.ToString("D")) == true,
            Assignees = assignees,
            NextOccurrence = state.Task.IsRecurring && state.Task.IsTerminal ? await NextOccurrenceAsync(scope, state.StreamId, state.Entity, ct) : null,
            Updates = await UpdatesAsync(scope, state.StreamId, taskId, ct),
            Subtasks = await SubtasksAsync(state.StreamId, taskId, ct),
            Delegation = state.StreamId == scope.AccountId ? null : await TaskDelegationAsync(scope, state.StreamId, taskId, ct),
        };
    }

    /// <summary>A live subtask and the state of the task it belongs to, or null when either is missing or unreadable.</summary>
    internal async Task<(WebSubtask Subtask, (WebTask Task, WebEntity Entity, Guid StreamId) Task)?> SubtaskStateAsync(ReadScope scope, Guid subtaskId, CancellationToken ct)
    {
        if (await store.EntityAsync(scope.StreamIds, "subtask", subtaskId.ToString("D"), false, ct) is not { } row) return null;
        var entity = new WebEntity(row);
        if (entity.IsDeleted || entity.Id("create", "TaskId") is not { } taskId || await TaskStateAsync(scope, taskId, ct) is not { } task) return null;
        return (new WebSubtask(subtaskId, entity.Text("title", "Title") ?? "", entity.Text("notes", "Notes"), entity.Number("status", "Status") ?? 0,
            entity.Number("position", "Position") ?? 0), task);
    }

    /// <summary>The task's live subtasks, in the order the desktop shows them.</summary>
    internal async Task<IReadOnlyList<WebSubtask>> SubtasksAsync(Guid streamId, Guid taskId, CancellationToken ct) =>
        [.. (await store.SubtaskRowsAsync(streamId, taskId.ToString("D"), ct))
            .Select(row => (Row: row, Entity: new WebEntity(row)))
            .Where(item => !item.Entity.IsDeleted && Guid.TryParse(item.Row.EntityKey, out _))
            .Select(item => new WebSubtask(Guid.Parse(item.Row.EntityKey), item.Entity.Text("title", "Title") ?? "", item.Entity.Text("notes", "Notes"),
                item.Entity.Number("status", "Status") ?? 0, item.Entity.Number("position", "Position") ?? 0))
            .OrderBy(item => item.Position).ThenBy(item => item.Id)];

    private async Task<WebNextOccurrence?> NextOccurrenceAsync(ReadScope scope, Guid stream, WebEntity task, CancellationToken ct)
    {
        var key = task.Text("create", "RecurrenceOccurrenceKey");
        var row = key is null ? null : await store.EntityAsync([stream], "recurrence_occurrence", key, false, ct);
        if (row is null) return null;
        var current = new WebEntity(row);
        if (current.Text("create", "SeriesId") is not { } seriesId || current.Text("create", "NominalKey") is not { } nominal)
            return null;

        var next = (await store.OccurrencesInSeriesAsync(stream, seriesId, ct))
            .Select(item => new WebEntity(item)).Where(item => !item.IsDeleted && item.Id("task", "TaskId") is not null
                && string.CompareOrdinal(item.Text("create", "NominalKey"), nominal) > 0)
            .OrderBy(item => item.Text("create", "NominalKey"), StringComparer.Ordinal).FirstOrDefault();
        if (next?.Id("task", "TaskId") is not { } id
            || !DateTime.TryParseExact(next.Text("create", "EffectiveLocal"), "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local)
            || await TaskStateAsync(scope, id, ct) is null)
            return null;

        var assignees = stream == scope.AccountId ? [] :
            (await AssigneesAsync(scope, stream, [id], ct)).GetValueOrDefault(id) ?? [];
        return new(id, DateOnly.FromDateTime(local), assignees);
    }

    private async Task<IEnumerable<WebTask>> TasksByKeyAsync(ReadScope scope, string[] keys, CancellationToken ct)
    {
        var streams = scope.StreamIds;
        var rows = await store.TasksByKeysAsync(streams, keys, ct);
        return rows.Select(row => ReadTask(row.AccountId, row.EntityKey, new WebEntity(row), scope, includeNotes: false)).OfType<WebTask>();
    }

    /// <summary>Every list the caller can read, grouped by space: Personal first, then each shared space by name.</summary>
    public async Task<WebLists> ListsAsync(ReadScope scope, CancellationToken ct)
    {
        var rows = await store.EntitiesAsync(scope.StreamIds, "container", false, ct);
        var lists = new Dictionary<Guid, List<WebList>>();
        foreach (var row in rows)
        {
            var list = ReadList(row, scope);
            if (list is null) continue;
            if (!lists.TryGetValue(row.AccountId, out var group)) lists[row.AccountId] = group = [];
            group.Add(list);
        }

        var personalName = scope.Account.PersonalSpaceId is { } personal
            ? new WebSpace(personal, await PersonalSpaceName(scope.Account, personal, ct), false, null, true, null, null,
                Ordered(lists.GetValueOrDefault(scope.AccountId)))
            : null;
        return new WebLists([.. personalName is null ? [] : new[] { personalName },
            .. scope.Spaces.Select(space => new WebSpace(space.Id, space.Name, true, space.Role, space.CanChange, space.ColorKey, space.Icon,
                Ordered(lists.GetValueOrDefault(space.Id))))]);

        static IReadOnlyList<WebList> Ordered(List<WebList>? group) =>
            group is null ? [] : [.. group.OrderByDescending(list => list.IsInbox).ThenBy(list => list.Position).ThenBy(list => list.Id)];
    }

    private async Task<string> PersonalSpaceName(Account account, Guid personal, CancellationToken ct)
    {
        var key = personal.ToString("D");
        var row = await store.EntityAsync([account.Id], "space", key, true, ct);
        var name = row is null ? null : new WebEntity(row).Text("name", "Name");
        return name is { Length: > 0 } ? name : "Personal";
    }

    public async Task<WebList?> ListAsync(ReadScope scope, Guid listId, CancellationToken ct)
    {
        var key = listId.ToString("D");
        var streams = scope.StreamIds;
        var row = await store.EntityAsync(streams, "container", key, false, ct);
        return row is null ? null : ReadList(row, scope);
    }

    public async Task<IReadOnlyList<WebTask>> TasksInListAsync(ReadScope scope, Guid listId, CancellationToken ct)
    {
        var key = listId.ToString("D");
        var streams = scope.StreamIds;
        var rows = await store.TasksInContainerAsync(streams, key, ct);
        var tasks = rows.Select(row => ReadTask(row.AccountId, row.EntityKey, new WebEntity(row), scope, includeNotes: false))
            .OfType<WebTask>().OrderBy(task => task.Position).ThenBy(task => task.Id).ToList();
        return [.. TasksWithAssignees(scope, tasks, await AssigneesAsync(scope, tasks, ct))];
    }

    /// <summary>The task as stored, with its entity and stream, or null when the caller cannot read it or its list.</summary>
    public async Task<(WebTask Task, WebEntity Entity, Guid StreamId)?> TaskStateAsync(ReadScope scope, Guid taskId, CancellationToken ct)
    {
        var key = taskId.ToString("D");
        var streams = scope.StreamIds;
        var row = await store.EntityAsync(streams, "task", key, false, ct);
        if (row is null)
        {
            return null;
        }

        var entity = new WebEntity(row);
        var task = ReadTask(row.AccountId, key, entity, scope, includeNotes: true);
        return task is not null && await ListAsync(scope, task.ListId, ct) is not null ? (task, entity, row.AccountId) : null;
    }

    internal async Task<List<SyncEntityRow>> TaskAssigneeRowsAsync(Guid spaceId, IReadOnlyCollection<Guid> taskIds, CancellationToken ct)
    {
        var keys = taskIds.Select(id => id.ToString("D")).ToArray();
        return await store.AssigneeRowsAsync(spaceId, keys, ct);
    }

    /// <summary>
    /// The live assignees of tasks in a shared space, by task. Personal tasks have none: assignment exists only in shared
    /// spaces (PLAN3 9.3). Names come from the server's member rows, so a member who left still shows by name.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<WebPerson>>> AssigneesAsync(ReadScope scope, Guid spaceId,
        IReadOnlyCollection<Guid> taskIds, CancellationToken ct)
    {
        var rows = await TaskAssigneeRowsAsync(spaceId, taskIds, ct);
        if (rows.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyList<WebPerson>>();
        }

        var members = (await store.MembersAsync([spaceId], ct))
            .ToDictionary(member => member.MemberId);
        var byTask = rows.Select(row => (Parts: row.EntityKey.Split('|'), Entity: new WebEntity(row)))
            .Select(item => (TaskId: Guid.TryParse(item.Parts.ElementAtOrDefault(0), out var taskId) ? taskId : (Guid?)null,
                MemberId: Guid.TryParse(item.Parts.ElementAtOrDefault(1), out var memberId) ? memberId : (Guid?)null, item.Entity))
            .Where(item => item.TaskId is not null && item.MemberId is not null && !item.Entity.IsDeleted)
            .GroupBy(item => item.TaskId!.Value);
        var result = new Dictionary<Guid, IReadOnlyList<WebPerson>>();
        foreach (var group in byTask)
        {
            result[group.Key] = [.. group.Select(item => Person(scope, members.GetValueOrDefault(item.MemberId!.Value))
                    with { CompletedAt = item.Entity.Instant("done", "CompletedAtUtc") })
                .OrderBy(person => members.GetValueOrDefault(person.MemberId)?.JoinedAt ?? DateTimeOffset.MaxValue)
                .ThenBy(person => person.MemberId)];
        }

        return result;
    }

    private async Task<IReadOnlyDictionary<Guid, IReadOnlyList<WebPerson>>> AssigneesAsync(ReadScope scope,
        IReadOnlyCollection<WebTask> tasks, CancellationToken ct)
    {
        var result = new Dictionary<Guid, IReadOnlyList<WebPerson>>();
        foreach (var group in tasks.Where(task => task.SpaceId != scope.Account.PersonalSpaceId).GroupBy(task => task.SpaceId))
        {
            foreach (var pair in await AssigneesAsync(scope, group.Key, [.. group.Select(task => task.Id)], ct))
            {
                result[pair.Key] = pair.Value;
            }
        }

        return result;
    }

    private static IEnumerable<WebTask> TasksWithAssignees(ReadScope scope, IReadOnlyList<WebTask> tasks,
        IReadOnlyDictionary<Guid, IReadOnlyList<WebPerson>> assignees) =>
        tasks.Select(task => assignees.TryGetValue(task.Id, out var people) ? task with { Assignees = people } : task);

    private static WebPerson Person(ReadScope scope, SpaceMember? member) =>
        new(member?.MemberId ?? Guid.Empty, member?.DisplayName is { Length: > 0 } name ? name : "Unknown person",
            member is not null && scope.Account.ProfileId == member.MemberId);

    /// <summary>The task's diary with each entry's author. The author's own deletion removes an entry; an owner's removal keeps a placeholder.</summary>
    private async Task<IReadOnlyList<WebUpdate>> UpdatesAsync(ReadScope scope, Guid streamId, Guid taskId, CancellationToken ct)
    {
        var key = taskId.ToString("D");
        var rows = await store.DiaryRowsAsync(streamId, key, ct);
        if (rows.Count == 0)
        {
            return [];
        }

        var members = streamId == scope.AccountId ? new Dictionary<Guid, SpaceMember>()
            : (await store.MembersAsync([streamId], ct)).ToDictionary(member => member.MemberId);
        var updates = new List<WebUpdate>();
        foreach (var row in rows)
        {
            var entity = new WebEntity(row);
            var author = entity.Id("create", "AuthorProfileId");
            var mine = author is { } authorId && authorId == scope.Account.ProfileId;
            var removed = entity.Text("deleted", "DeletedAtUtc") is not null;
            if (removed && entity.Number("deleted", "RemovedByOwner") != 1) continue;
            var name = mine ? "You" : author is { } id && members.TryGetValue(id, out var member) ? member.DisplayName : null;
            updates.Add(new WebUpdate(Guid.TryParse(row.EntityKey, out var entry) ? entry : Guid.Empty,
                removed ? "" : entity.Text("entry", "RawMarkdown") ?? "", name is { Length: > 0 } ? name : "Unknown person", mine,
                entity.Instant("create", "EntryAtUtc") ?? entity.Instant("create", "CreatedAtUtc") ?? row.UpdatedAt, removed));
        }

        return [.. updates.OrderBy(update => update.At).ThenBy(update => update.Id)];
    }

    public async Task<(DateOnly Date, ChaosZone Zone)> LocalDayAsync(Account account, DateTimeOffset now, CancellationToken ct)
    {
        var key = account.ProfileId?.ToString("D");
        var profile = key is null ? null : await store.EntityAsync([account.Id], "profile", key, true, ct);
        var entity = profile is null ? null : new WebEntity(profile);
        var zone = entity is { IsDeleted: false } ? FindZone(entity.Text("zone", "ZoneId")) : null;
        zone ??= ChaosZone.Utc;
        return (DateOnly.FromDateTime(ChaosZone.ConvertTime(now, zone).DateTime), zone);
    }

    /// <summary>The day plan, or the confirmed week's open assignments for the day before the plan exists. Week assignments are personal overlays that may name a shared task.</summary>
    public async Task<WebDayPlan?> DayPlanAsync(ReadScope scope, DateOnly date, CancellationToken ct)
    {
        var account = scope.Account;
        if (account.ProfileId is not { } profileId)
        {
            return null;
        }

        var profile = profileId.ToString("D");
        var day = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var plan = await store.DayPlanAsync(account.Id, profile, day, ct);

        if (plan is null)
        {
            return await WeekSeedAsync(scope, profile, date, day, ct);
        }

        var rows = await store.DayPlanItemsAsync(account.Id, plan.EntityKey, ct);

        var members = new List<WebDayMember>();
        foreach (var row in rows)
        {
            var entity = new WebEntity(row);
            if (entity.Id("create", "TaskId") is { } taskId)
            {
                members.Add(new WebDayMember(row.EntityKey, taskId.ToString("D"), entity.Number("position", "Position") ?? 0, entity));
            }
        }

        return new WebDayPlan(plan.EntityKey, true, null, null, members) { Sections = ReadSections(new WebEntity(plan)) };
    }

    private async Task<WebDayPlan> WeekSeedAsync(ReadScope scope, string profile, DateOnly date, string day, CancellationToken ct)
    {
        var account = scope.Account;
        var planKey = NameBasedId.Create(NameBasedId.Names.DayPlan(profile, date)).ToString("D");
        var week = await ConfirmedWeekAsync(account.Id, profile, date, day, ct);
        var revision = week is null ? null : new WebEntity(week).Number("state", "ConfirmedRevision");
        if (week is null || revision is not > 0)
        {
            return new WebDayPlan(planKey, false, null, null, []);
        }

        var assignments = await store.WeekAssignmentsAsync(account.Id, week.EntityKey, day, ct);
        var taskKeys = assignments.Select(row => new WebEntity(row)).OrderBy(item => item.Number("placement", "Position") ?? 0)
            .Select(item => item.Id("create", "TaskId")?.ToString("D")).OfType<string>().Distinct().ToArray();
        var open = (await TasksByKeyAsync(scope, taskKeys, ct))
            .Where(task => !task.IsTerminal).Select(task => task.Id.ToString("D")).ToHashSet();
        var members = taskKeys.Where(open.Contains).Select((key, index) =>
            new WebDayMember(NameBasedId.Create(NameBasedId.Names.DayPlanItem(planKey, key)).ToString("D"), key, index * 1024L, null));
        return new WebDayPlan(planKey, false, week.EntityKey, revision, [.. members]);
    }

    private static WebList? ReadList(SyncEntityRow row, ReadScope scope)
    {
        var entity = new WebEntity(row);
        return !entity.IsDeleted && scope.IsReadable(row.AccountId, entity) && Guid.TryParse(row.EntityKey, out var id)
            && entity.Text("name", "Name") is { Length: > 0 } name
            ? new WebList(scope.SpaceOf(row.AccountId, entity), id, name, id == scope.Account.InboxId, entity.Number("position", "Position") ?? 0,
                entity.Text("archived", "ArchivedAtUtc") is not null)
            : null;
    }

    private static WebTask? ReadTask(Guid streamId, string key, WebEntity entity, ReadScope scope, bool includeNotes) =>
        !entity.IsDeleted && scope.IsReadable(streamId, entity) && Guid.TryParse(key, out var id) &&
        entity.Id("place", "ContainerId") is { } listId && entity.Text("title", "Title") is { Length: > 0 } title
            ? new WebTask(id, listId, title, includeNotes ? entity.Text("notes", "Notes") : null,
                entity.Number("status", "Status") ?? NotStarted, entity.Date("planned", "PlannedDate"), entity.Date("due", "DueDate"),
                entity.Text("create", "RecurrenceOccurrenceKey") is not null,
                entity.Number("priority", "Priority") ?? 0, entity.Number("position", "Position") ?? 0,
                entity.Time("planned", "PlannedTime"), entity.Text("planned", "PlannedZoneId"),
                entity.Time("due", "DueTime"), entity.Text("due", "DueZoneId"))
            {
                SpaceId = scope.SpaceOf(streamId, entity),
                CanChange = scope.CanChange(scope.SpaceOf(streamId, entity)),
                EachMustComplete = entity.Number("assignment", "AssignMode") == AssignModeEach,
                PinnedAt = entity.Instant("pin", "PinnedAtUtc"),
            }
            : null;

    private static bool InPersonalSpace(WebEntity entity, Account account) =>
        account.PersonalSpaceId is { } spaceId && entity.Id("create", "SpaceId") == spaceId;

    private static ChaosZone? FindZone(string? id) =>
        id is { Length: > 0 } && ChaosZone.TryFindById(id, out var zone) ? zone : null;
}

internal sealed class WebEntity(SyncEntityRow row)
{
    public Dictionary<string, SyncGroupState> Groups { get; } = SyncJson.ReadGroups(row.Groups);

    public bool IsDeleted => Value("deleted", "DeletedAtUtc") is not null;

    public string? Text(string group, string column) => Value(group, column) as string;

    public long? Number(string group, string column) => Value(group, column) is long number ? number : null;

    public Guid? Id(string group, string column) => Guid.TryParse(Text(group, column), out var id) ? id : null;

    public DateOnly? Date(string group, string column) =>
        DateOnly.TryParseExact(Text(group, column), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public TimeOnly? Time(string group, string column) =>
        TimeOnly.TryParseExact(Text(group, column), "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? time : null;

    public DateTimeOffset? Instant(string group, string column) =>
        DateTimeOffset.TryParse(Text(group, column), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var instant) ? instant : null;

    private object? Value(string group, string column) => Groups.GetValueOrDefault(group)?.Values.Values.GetValueOrDefault(column);
}
