using Chaos.Domain.Time;
using Chaos.Domain.Tasks;
using Chaos.Domain.Views;

namespace Chaos.Server.Web;

internal sealed record WebStandardViewPage(IReadOnlyList<WebTask> Tasks, int Offset, int Total);
internal enum WebStandardView { Today, Upcoming, Overdue, Waiting, RecentlyCompleted, AssignedToMe, DelegatedByMe }

internal sealed partial class WebReadModel
{
    internal static WebStandardView? StandardView(string name) => name switch
    {
        "today" => WebStandardView.Today,
        "upcoming" => WebStandardView.Upcoming,
        "overdue" => WebStandardView.Overdue,
        "waiting" => WebStandardView.Waiting,
        "recently-completed" => WebStandardView.RecentlyCompleted,
        "assigned" => WebStandardView.AssignedToMe,
        "delegated" => WebStandardView.DelegatedByMe,
        _ => null,
    };

    public async Task<WebStandardViewPage> StandardViewAsync(ReadScope scope, WebStandardView view, int offset, CancellationToken ct, int limit = ViewPageSize)
    {
        var streams = view is WebStandardView.AssignedToMe or WebStandardView.DelegatedByMe ? scope.StreamIds : [scope.AccountId];
        var candidates = await ViewCandidatesAsync(scope, streams, ct);
        var now = clock.GetUtcNow();
        var (today, zone) = await LocalDayAsync(scope.Account, now, ct);
        HashSet<string> fields = view switch
        {
            WebStandardView.Waiting => ["waiting", "follow_up"],
            WebStandardView.AssignedToMe => ["assignee"],
            WebStandardView.DelegatedByMe => ["task_delegation"],
            _ => [],
        };
        var related = await SavedViewMatch.LoadAsync(db, scope, streams, fields, view == WebStandardView.Overdue,
            today, zone, DayOfWeek.Monday, now, ct);
        var open = candidates.Where(item => !item.Task.IsTerminal);
        var recentFrom = StandardViewDates.RecentFrom(today, StandardViewDates.RecentDays);
        IEnumerable<ViewCandidate> sorted = view switch
        {
            WebStandardView.Today => open.Where(item => item.Task.PlannedDate == today || item.Task.DueDate == today)
                .OrderByDescending(item => item.Task.Priority).ThenBy(item => item.ListPosition).ThenBy(item => item.Task.Position),
            WebStandardView.Upcoming => open.Select(item => (Item: item, Date: UpcomingDate(item.Task)))
                .Where(item => item.Date is not null).OrderBy(item => item.Date).ThenByDescending(item => item.Item.Task.Priority)
                .ThenBy(item => item.Item.Task.Id).Select(item => item.Item),
            WebStandardView.Overdue => open.Where(related.IsOverdue).OrderBy(item => item.Task.DueDate ?? item.Task.PlannedDate)
                .ThenBy(item => item.Task.DueTime ?? item.Task.PlannedTime ?? TimeOnly.MaxValue),
            WebStandardView.Waiting => open.Where(item => item.Task.Status == (long)TaskItemStatus.Waiting)
                .OrderBy(item => related.WaitingPerson(item) is null).ThenBy(related.WaitingPerson, StringComparer.Ordinal)
                .ThenBy(item => related.FollowUpDue(item) ?? DateTimeOffset.MaxValue),
            WebStandardView.RecentlyCompleted => candidates.Where(item => item.Task.Status == Done && Completed(item) is { } completed
                    && DateOnly.FromDateTime(ChaosZone.ConvertTime(completed, zone).DateTime) >= recentFrom)
                .OrderByDescending(Completed),
            WebStandardView.AssignedToMe => open.Where(related.IsAssignedToMe).OrderBy(item => item.ListPosition).ThenBy(item => item.Task.Position),
            WebStandardView.DelegatedByMe => open.Select(item => (Item: item, Delegation: related.Delegation(item)))
                .Where(item => item.Delegation.IsMine).OrderBy(item => item.Delegation.Recipient, StringComparer.Ordinal)
                .ThenBy(item => item.Item.Task.DueDate ?? DateOnly.MaxValue).ThenBy(item => item.Item.Task.Title, StringComparer.Ordinal)
                .ThenBy(item => item.Item.Task.Id).Select(item => item.Item),
            _ => throw new ArgumentOutOfRangeException(nameof(view)),
        };
        var rows = (sorted is IOrderedEnumerable<ViewCandidate> ordered ? ordered.ThenBy(item => item.Task.Id) : sorted).ToArray();
        offset = Math.Max(0, offset);
        return new(await ViewPageAsync(scope, rows, offset, limit, ct), offset, rows.Length);

        static DateTimeOffset? Completed(ViewCandidate item) => item.Entity.Instant("status", "CompletedAtUtc");

        DateOnly? UpcomingDate(WebTask task)
        {
            var end = today.AddDays(StandardViewDates.UpcomingDays);
            var planned = task.PlannedDate > today && task.PlannedDate <= end ? task.PlannedDate : null;
            var due = task.DueDate > today && task.DueDate <= end ? task.DueDate : null;
            return planned is not null && (due is null || planned <= due) ? planned : due;
        }
    }
}
