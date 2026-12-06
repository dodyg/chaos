using System.Globalization;
using System.Text.Json;
using Chaos.Domain.Tasks;
using Chaos.Domain.Views;
using Chaos.Server.Data;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;
using static Chaos.Server.Web.WebReadModel;

namespace Chaos.Server.Web;

/// <summary>Evaluates the shared saved-view definition against task groups and related synced records.</summary>
internal sealed class SavedViewMatch(ReadScope scope, DateOnly today, TimeZoneInfo zone, DayOfWeek first, DateTimeOffset now,
    ILookup<(string Kind, string Parent), SavedViewMatch.Related> related, ILookup<Guid, SpaceMember> members, HashSet<string> tagRoots, HashSet<string> overdueZones)
{
    internal sealed record Related(string Kind, string Key, WebEntity Entity)
    {
        public string? Parent => Kind switch
        {
            "task_history" => Entity.Text("record", "TaskId"),
            "waiting_detail" or "follow_up" or "task_delegation" or "subtask" => Entity.Text("create", "TaskId"),
            "github_issue_link" => Entity.Text("state", "TaskId"),
            "recurrence_occurrence" => Entity.Text("task", "TaskId"),
            "tag" => Entity.Text("parent", "ParentTagId"),
            "recurrence_series" => Key,
            "scratch_task_link" or "page_task_link" => Key.Split('|').Last(),
            _ => Key.Split('|')[0],
        };
    }

    public static async Task<SavedViewMatch> LoadAsync(ChaosDbContext db, ReadScope scope, Guid[] streams, HashSet<string> fields, bool overdue,
        DateOnly today, TimeZoneInfo zone, DayOfWeek first, DateTimeOffset now, CancellationToken ct)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        if (fields.Contains("tag")) kinds.UnionWith(["tag", "task_tag", "subtask", "subtask_tag"]);
        if (fields.Contains("assignee")) kinds.Add("task_assignee");
        if (fields.Contains("waiting")) kinds.Add("waiting_detail");
        if (fields.Contains("follow_up")) kinds.Add("follow_up");
        if (fields.Contains("task_delegation")) kinds.Add("task_delegation");
        if (fields.Contains("hasPadLink")) kinds.Add("scratch_task_link");
        if (fields.Contains("hasPageMention")) kinds.Add("page_task_link");
        if (fields.Contains("recurring") || overdue) kinds.Add("recurrence_occurrence");
        if (overdue) kinds.Add("recurrence_series");
        if (fields.Contains("source")) kinds.UnionWith(["github_issue_link", "task_history"]);
        if (fields.Any(field => field.StartsWith("github", StringComparison.Ordinal)))
            kinds.UnionWith(["github_issue_link", "github_pull_request_link", "github_label_tag", "github_milestone_project"]);
        var readable = streams.Append(scope.AccountId).Distinct().ToArray();
        var rows = kinds.Count == 0 ? [] : await db.SyncEntities.AsNoTracking().Where(row => readable.Contains(row.AccountId)
            && kinds.Contains(row.Kind) && row.PurgedAt == null && row.MovedTo == null).ToListAsync(ct);
        var people = !fields.Contains("assignee") && !fields.Contains("task_delegation") ? [] : await db.SpaceMembers.AsNoTracking()
            .Where(member => streams.Contains(member.SpaceId)).ToListAsync(ct);
        var entities = rows.Select(row => new Related(row.Kind, row.EntityKey, new WebEntity(row)))
            .Where(row => !row.Entity.IsDeleted).ToArray();
        var roots = entities.Where(row => row.Kind == "tag" && row.Entity.Id("create", "OwnerProfileId") is { } owner && owner == scope.Account.ProfileId)
            .Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        var lookup = entities.Where(row => row.Parent is not null).ToLookup(row => (row.Kind, row.Parent!));
        var zones = overdue ? await OverdueZonesAsync(db, scope, lookup, ct) : [];
        return new(scope, today, zone, first, now, lookup, people.ToLookup(member => member.SpaceId), roots, zones);
    }

    // The desktop seeds its overdue cutoffs from the profile's open Personal work.
    private static async Task<HashSet<string>> OverdueZonesAsync(ChaosDbContext db, ReadScope scope,
        ILookup<(string Kind, string Parent), Related> related, CancellationToken ct)
    {
        var rows = await db.SyncEntities.AsNoTracking().Where(row => row.AccountId == scope.AccountId && row.Kind == "task"
            && row.PurgedAt == null && row.MovedTo == null).ToListAsync(ct);
        var zones = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var task = new WebEntity(row);
            if (task.IsDeleted || !scope.IsReadable(row.AccountId, task) || task.Number("status", "Status") is Done or Cancelled)
                continue;
            if (task.Text("due", "DueTime") is not null && task.Text("due", "DueZoneId") is { } dueZone)
                zones.Add(dueZone);
            if (task.Text("due", "DueDate") is null && RecurrenceRule(related, row.EntityKey) is { } occurrence
                && JsonText(occurrence.Rule, "zoneId") is { } repeatZone)
                zones.Add(repeatZone);
        }
        return zones;
    }

    private static (WebEntity Occurrence, JsonElement Rule)? RecurrenceRule(
        ILookup<(string Kind, string Parent), Related> related, string task)
    {
        var occurrence = related[("recurrence_occurrence", task)].FirstOrDefault(row => row.Entity.Number("state", "State") == 0)?.Entity;
        return occurrence?.Text("create", "SeriesId") is { } id
            ? (occurrence, Payload(related[("recurrence_series", id)].FirstOrDefault()?.Entity.Text("rule", "RuleJson"))) : null;
    }

    public bool Matches(ViewCandidate task, ViewGroup group) => group.Items.Count == 0 ||
        (group.Match == ViewMatch.All ? group.Items.All(node => Match(task, node)) : group.Items.Any(node => Match(task, node)));

    private bool MatchTask(ViewCandidate task, ViewCondition c)
    {
        var row = task.Entity;
        return c.Field switch
        {
            "space" => In(c, task.Task.SpaceId.ToString("D")),
            "container" => In(c, task.Task.ListId.ToString("D")),
            "section" => In(c, row.Text("place", "SectionId")),
            "customState" => In(c, row.Text("status", "CustomStateId")),
            "status" => In(c, ((TaskItemStatus)task.Task.Status).ToString()),
            "priority" => Compare(c.Operator, task.Task.Priority, (long)Enum.Parse<TaskPriority>(c.Values[0])),
            "category" => row.Number("category", "CapacityCategory") == (long)Enum.Parse<CapacityCategory>(c.Values[0]),
            "estimate" => c.Operator == "isEmpty" ? row.Number("estimate", "EstimateMinutes") is null
                : row.Number("estimate", "EstimateMinutes") is { } quantity && Compare(c.Operator, quantity, c.Number!.Value),
            "planned" => DateMatches(c, task.Task.PlannedDate),
            "due" => c.Date?.Relative == ViewRelative.Overdue ? IsOverdue(task) : DateMatches(c, task.Task.DueDate),
            "created" => DateMatches(c, LocalDay(task.Created)),
            "changed" => DateMatches(c, LocalDay(task.Changed)),
            "completed" => DateMatches(c, LocalDay(row.Instant("status", "CompletedAtUtc"))),
            "assignee" => Assignee(task, c),
            "tag" => Tag(task, c),
            "text" => Text(c.Text!, task.Task.Title, row.Text("notes", "Notes")),
            "waiting" => Waiting(task, c),
            "source" => Source(task, c.Values[0]),
            "hasPadLink" => related[("scratch_task_link", task.Key)].Any() == c.Flag,
            "hasPageMention" => related[("page_task_link", task.Key)].Any() == c.Flag,
            "recurring" => related[("recurrence_occurrence", task.Key)].Any() == c.Flag,
            _ when c.Field.StartsWith("github", StringComparison.Ordinal) => GitHub(task, c),
            _ => false,
        };
    }

    private bool Match(ViewCandidate task, ViewNode node) =>
        node is ViewGroup child ? Matches(task, child) : MatchTask(task, (ViewCondition)node);

    private IEnumerable<Guid> AssignedMembers(ViewCandidate task) =>
        from assignee in related[("task_assignee", task.Key)]
        join member in members[task.Task.SpaceId] on assignee.Key.Split('|').Last() equals member.MemberId.ToString("D")
        where member.RemovedAt == null
        select member.MemberId;

    public bool IsAssignedToMe(ViewCandidate task) => task.Task.SpaceId == scope.Account.PersonalSpaceId
        || AssignedMembers(task).Any(member => member == scope.Account.ProfileId);

    private bool Assignee(ViewCandidate task, ViewCondition c)
    {
        var personal = task.Task.SpaceId == scope.Account.PersonalSpaceId;
        return c.Operator switch
        {
            "isMe" => IsAssignedToMe(task),
            "isEmpty" => !personal && !AssignedMembers(task).Any(),
            _ => AssignedMembers(task).Any(id => c.Values.Contains(id.ToString("D"))),
        };
    }

    public string? WaitingPerson(ViewCandidate task) =>
        related[("waiting_detail", task.Key)].FirstOrDefault()?.Entity.Text("person", "PersonNormalized");

    public DateTimeOffset? FollowUpDue(ViewCandidate task) => related[("follow_up", task.Key)]
        .Where(row => row.Entity.Instant("resolved", "ResolvedAtUtc") is null)
        .Select(row => row.Entity.Instant("schedule", "DueAtUtc")).Min();

    public (bool IsMine, string Recipient) Delegation(ViewCandidate task)
    {
        var active = related[("task_delegation", task.Key)].FirstOrDefault(row =>
            row.Entity.Id("create", "FromMemberId") == scope.Account.ProfileId
            && row.Entity.Number("state", "State") is { } state && DelegationTransitions.IsActive((DelegationState)state));
        if (active is null) return (false, "");
        var recipient = active.Entity.Id("create", "ToMemberId");
        return (true, members[task.Task.SpaceId].FirstOrDefault(member => member.MemberId == recipient)?.DisplayName ?? "");
    }

    private bool Tag(ViewCandidate task, ViewCondition c)
    {
        var tags = related[("task_tag", task.Key)].Concat(related[("subtask", task.Key)]
            .SelectMany(child => related[("subtask_tag", child.Key)])).Select(row => row.Key.Split('|').Last()).ToHashSet();
        bool Has(string tag) => tagRoots.Contains(tag) && (tags.Contains(tag) || c.Descendants && Descendant(tag, 0));
        bool Descendant(string root, int depth) => depth < 16 && related[("tag", root)]
            .Any(child => tags.Contains(child.Key) || Descendant(child.Key, depth + 1));
        return c.Operator switch { "hasAllOf" => c.Values.All(Has), "hasNone" => !c.Values.Any(Has), _ => c.Values.Any(Has) };
    }

    private bool Waiting(ViewCandidate task, ViewCondition c)
    {
        var waiting = WaitingPerson(task);
        if (c.Operator == "isEmpty") return waiting is null;
        var words = ViewSearchText.Terms(ViewSearchText.Normalize(c.Text).ToLowerInvariant());
        return waiting is not null && words.Count > 0 && words.All(word => waiting.Contains(word, StringComparison.Ordinal));
    }

    private bool Source(ViewCandidate task, string source)
    {
        var github = related[("github_issue_link", task.Key)].Any();
        var agent = related[("task_history", task.Key)].Any(row => row.Entity.Text("record", "EventKind") == "task.created"
            && row.Entity.Text("record", "Actor")?.StartsWith("agent:", StringComparison.Ordinal) == true);
        return source switch { "GitHub" => github, "Agent" => agent, _ => !github && !agent };
    }

    public bool IsOverdue(ViewCandidate task)
    {
        if (task.Task.DueDate is { } due)
            return task.Task.DueTime is not { } time ? due < today
                : task.Task.DueZoneId is { } dueZone && overdueZones.Contains(dueZone) && due.ToDateTime(time) < InZone(dueZone);
        if (RecurrenceRule(related, task.Key) is not { } repeat || JsonText(repeat.Rule, "zoneId") is not { } ruleZone
            || !overdueZones.Contains(ruleZone)
            || !DateTime.TryParseExact(repeat.Occurrence.Text("create", "EffectiveLocal"), "yyyy-MM-dd'T'HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var effective))
            return false;
        var local = InZone(ruleZone);
        return JsonText(repeat.Rule, "anchorTime") is null ? effective.Date < local.Date : effective < local;
    }

    private DateTime InZone(string id)
    {
        var local = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.TryFindSystemTimeZoneById(id, out var found) ? found : zone).DateTime;
        return local.AddTicks(-(local.Ticks % TimeSpan.TicksPerSecond));
    }

    private bool GitHub(ViewCandidate task, ViewCondition c)
    {
        var link = related[("github_issue_link", task.Key)].FirstOrDefault();
        var repo = link?.Entity.Text("create", "RepositorySubscriptionId");
        if (c.Field == "githubRepository") return In(c, repo);
        if (link is null) return false;
        var data = Payload(link.Entity.Text("base", "BaseJson"));
        var prs = related[("github_pull_request_link", link.Key)];
        return c.Field switch
        {
            "githubState" => Property(data, "open").ValueKind == (c.Values[0] == "Open" ? JsonValueKind.True : JsonValueKind.False),
            "githubLabel" => c.Operator == "isEmpty" ? !Labels().Any() : Labels().Any(label => Substring(c, label)),
            "githubMilestone" => c.Operator == "isEmpty" ? Property(data, "milestoneNumber").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                : related[("github_milestone_project", repo ?? "")].Any(row => row.Key.Split('|').Last() == Property(data, "milestoneNumber").ToString()
                    && Substring(c, row.Entity.Text("mapping", "BaseTitle"))),
            "githubAssignee" => c.Operator == "isEmpty" ? !Array(data, "assigneeIds").Any()
                : Array(data, "assigneeLogins").Any(id => Substring(c, id.ToString())),
            "githubAuthor" => Substring(c, JsonText(data, "authorLogin")),
            "githubIssueType" => Substring(c, JsonText(data, "issueType")),
            "githubLinkedPr" => prs.Any() == c.Flag,
            "githubPrReview" => c.Values[0] == "None" ? !prs.Any(pr => pr.Entity.Number("state", "ReviewState") is > 0)
                : prs.Any(pr => pr.Entity.Number("state", "ReviewState") == ReviewLevel(c.Values[0])),
            _ => false,
        };

        IEnumerable<string?> Labels()
        {
            var ids = Array(data, "labelIds").Select(id => id.ToString()).ToHashSet();
            return related[("github_label_tag", repo ?? "")].Where(row => ids.Contains(row.Key.Split('|').Last()))
                .Select(row => row.Entity.Text("mapping", "LabelName"));
        }
    }

    private static int ReviewLevel(string choice) => choice switch { "Approved" => 1, "Changes requested" => 2, "Review required" => 3, _ => 0 };
    private static bool Substring(ViewCondition c, string? value) => c.Operator == "isEmpty"
        ? string.IsNullOrEmpty(value) : value?.Contains(c.Text!, StringComparison.OrdinalIgnoreCase) == true;

    private static JsonElement Payload(string? text)
    {
        if (text is null) return default;
        try
        {
            using var document = JsonDocument.Parse(text);
            var payload = Property(document.RootElement, "payload");
            return payload.ValueKind == JsonValueKind.Undefined ? default : payload.Clone();
        }
        catch (JsonException) { return default; }
    }

    private static JsonElement Property(JsonElement element, string field) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var value) ? value : default;

    private static string? JsonText(JsonElement element, string field) =>
        Property(element, field) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static IEnumerable<JsonElement> Array(JsonElement element, string field) =>
        Property(element, field) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    private static bool In(ViewCondition c, string? value) =>
        c.Operator is "isNot" or "notIn" ? !c.Values.Contains(value) : c.Values.Contains(value);

    private static bool Compare(string op, long a, long b) =>
        op switch { "lessThan" => a < b, "moreThan" => a > b, "atLeast" => a >= b, "atMost" => a <= b, _ => a == b };

    private DateOnly? LocalDay(DateTimeOffset? instant) =>
        instant is { } at ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime) : null;

    private bool DateMatches(ViewCondition c, DateOnly? value)
    {
        if (c.Operator is "isEmpty" or "isNotEmpty") return (value is null) == (c.Operator == "isEmpty");
        if (value is null) return false;
        var (from, to) = ViewDates.Resolve(c.Date!, today, first);
        return c.Operator switch
        {
            "before" => value < from,
            "after" => value > to,
            _ => (from is null || value >= from) && (to is null || value <= to),
        };
    }

    private static bool Text(string query, string title, string? notes)
    {
        var words = ViewSearchText.Terms(ViewSearchText.Normalize(query));
        var content = ViewSearchText.Terms(ViewSearchText.Normalize(title + " " + notes));
        return words.Count > 0 && words.All(word => content.Any(term => term.StartsWith(word, StringComparison.OrdinalIgnoreCase)));
    }
}
