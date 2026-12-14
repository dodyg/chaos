using System.Text.Json;
using Chaos.Application.Abstractions;
using Chaos.Domain.GitHub;

namespace Chaos.Application.GitHub;

/// <summary>
/// Versioned remote baseline. Arrays make the persisted representation independent of set implementations.
/// <see cref="AuthorLogin"/> and <see cref="IssueType"/> arrived with client schema 12; older baselines read them as null.
/// </summary>
public sealed record GitHubIssueSnapshot(string Title, string Body, bool Open, string? Reason, long[] LabelIds, long[] AssigneeIds, long? MilestoneNumber, DateOnly? MilestoneDue, int Comments = 0, string? RepositorySubscriptionId = null, string[]? AssigneeLogins = null,
    string? AuthorLogin = null, string? IssueType = null)
{
    /// <summary>
    /// The baseline as logins. A baseline written before logins were kept (ids only) yields placeholders, so the
    /// local projection equals the base and the next pass simply takes GitHub's values.
    /// </summary>
    public IssueProjection Projection() => new(Title, Body, new(Open, Reason), LabelIds.ToHashSet(), Logins());

    private HashSet<string> Logins() => AssigneeLogins is { } known ? IssueProjection.Logins([.. known])
        : new HashSet<string>(AssigneeIds.Select(id => "id:" + id.ToString(System.Globalization.CultureInfo.InvariantCulture)), IssueProjection.LoginComparer);

    public static GitHubIssueSnapshot From(GitHubIssue issue) => new(issue.Title, issue.Body ?? "", issue.State == "open", issue.State == "closed" ? issue.StateReason ?? "completed" : issue.StateReason,
        issue.Labels.Select(l => l.Id).Order().ToArray(), issue.Assignees.Select(a => a.Id).Order().ToArray(), issue.Milestone?.Number,
        issue.Milestone?.DueOn is { } due ? DateOnly.FromDateTime(due.UtcDateTime) : null, issue.Comments,
        AssigneeLogins: issue.Assignees.OrderBy(a => a.Id).Select(a => a.Login).ToArray(), AuthorLogin: issue.User.Login, IssueType: issue.Type?.Name);

    /// <summary>Assignee logins for display, or null when an older baseline stored only ids.</summary>
    public IReadOnlyList<string>? DisplayAssignees() => AssigneeLogins ?? (AssigneeIds.Length == 0 ? [] : null);
}

public static class GitHubIssueScope
{
    public static GitHubFilter Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!r.TryGetProperty("v", out var version) || version.GetInt32() != 1) throw AppException.Validation("filter", "Unsupported GitHub filter version.");
            var milestone = r.GetProperty("milestone");
            var numbers = new List<long>();
            if (milestone.ValueKind == JsonValueKind.Number) numbers.Add(milestone.GetInt64());
            if (r.TryGetProperty("milestones", out var list) && list.ValueKind == JsonValueKind.Array) numbers.AddRange(list.EnumerateArray().Select(n => n.GetInt64()));
            var none = milestone.ValueKind == JsonValueKind.String && milestone.GetString() == "none";
            var result = new GitHubFilter(r.GetProperty("labels").EnumerateArray().Select(l => l.GetString()!).ToArray(), r.GetProperty("labelMode").GetString()!, r.GetProperty("assignee").GetString()!,
                numbers.Distinct().ToArray(), none, r.GetProperty("includeClosedDays").GetInt32());
            if (milestone.ValueKind is not (JsonValueKind.Number or JsonValueKind.Null) && !(milestone.ValueKind == JsonValueKind.String && none)) throw AppException.Validation("filter", "Invalid milestone filter.");
            result.ToJson();
            return result;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        { throw AppException.Validation("filter", "The GitHub subscription filter could not be read. Edit its settings."); }
    }

    public static bool Matches(GitHubFilter filter, GitHubIssue issue, long accountId, DateTimeOffset now, bool alreadyLinked)
    {
        if (issue.PullRequest is not null) return false;
        if (!alreadyLinked && issue.State != "open" && (filter.IncludeClosedDays == 0 || issue.ClosedAt is null || issue.ClosedAt < now.AddDays(-filter.IncludeClosedDays))) return false;
        if (filter.Labels.Count > 0)
        {
            var names = issue.Labels.Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (filter.LabelMode == "all" ? filter.Labels.Any(l => !names.Contains(l)) : !filter.Labels.Any(names.Contains)) return false;
        }
        if (filter.Assignee == "me" && !issue.Assignees.Any(a => a.Id == accountId)) return false;
        if (filter.Assignee == "none" && issue.Assignees.Count != 0) return false;
        return (!filter.NoMilestone || issue.Milestone is null) && (filter.Milestones is not { Count: > 0 } || (issue.Milestone is { } found && filter.Milestones.Contains(found.Number)));
    }
}
