using System.Text;
using Chaos.Domain.Tasks;
using Chaos.Domain.Validation;
using Chaos.Domain.Views;
using Chaos.Server.Data;

namespace Chaos.Server.Web;


/// <summary>The outcome of running a saved view: the page, a missing view, or a definition this server cannot read (neither flag set).</summary>
internal sealed record SavedViewRun(WebSavedViewPage? Page, bool NotFound = false);

internal sealed partial class WebReadModel
{
    internal static string? DateText(DateOnly? date) => date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private const int ViewPageSize = 100;

    public async Task<IReadOnlyList<WebSavedView>> SavedViewsAsync(ReadScope scope, CancellationToken ct) =>
        [.. (await store.EntitiesAsync(scope.StreamIds, "saved_view", false, ct))
            .Select(row => (View: SavedView(scope, row), Position: new WebEntity(row).Number("position", "Position") ?? 0))
            .Where(item => item.View is not null)
            .OrderBy(item => item.View!.SpaceId != scope.Account.PersonalSpaceId)
            .ThenBy(item => scope.Space(item.View!.SpaceId)?.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Position).ThenBy(item => item.View!.Id).Select(item => item.View!)];

    public async Task<SavedViewRun> RunSavedViewAsync(ReadScope scope, Guid id, int offset, CancellationToken ct)
    {
        var key = id.ToString("D");
        var row = await store.EntityAsync(scope.StreamIds, "saved_view", key, false, ct);
        if (row is null || SavedView(scope, row) is not { } view) return new SavedViewRun(null, NotFound: true);

        var stored = new WebEntity(row);
        ViewDefinition definition;
        ViewLayout layout;
        try
        {
            definition = ViewDefinition.Parse(stored.Text("definition", "DefinitionJson") ?? "");
            layout = ViewLayout.Parse(stored.Text("layout", "LayoutJson") ?? "");
        }
        catch (DomainValidationException)
        {
            return new SavedViewRun(null);
        }

        var streams = row.AccountId == scope.AccountId ? scope.StreamIds : new[] { row.AccountId };
        var conditions = ViewNodes(definition.Root).ToArray();
        var fields = conditions.Select(condition => condition.Field).ToHashSet(StringComparer.Ordinal);
        var overdue = conditions.Any(condition => condition.Date?.Relative == ViewRelative.Overdue);
        var (today, zone) = await LocalDayAsync(scope.Account, clock.GetUtcNow(), ct);
        var profile = scope.Account.ProfileId?.ToString("D");
        var first = profile is not null && await store.EntityAsync([scope.AccountId], "profile", profile, true, ct) is { } profileRow
            ? new WebEntity(profileRow).Number("dates", "FirstWeekday") ?? 1L : 1L;
        var evaluator = await SavedViewMatch.LoadAsync(store, scope, streams, fields, overdue, today, zone, (DayOfWeek)first, clock.GetUtcNow(), ct);
        var candidates = (await ViewCandidatesAsync(scope, streams, ct)).Where(candidate => evaluator.Matches(candidate, definition.Root)).ToArray();
        var keys = ViewSortOrder.Keys(layout.SortField, layout.SortDescending);
        var sorted = candidates.OrderBy(candidate => candidate,
            Comparer<ViewCandidate>.Create((left, right) => CompareSaved(left, right, keys)));
        offset = Math.Max(0, offset);
        return new SavedViewRun(new WebSavedViewPage(view, await ViewPageAsync(scope, sorted, offset, ViewPageSize, ct), offset, candidates.Length));
    }

    private async Task<IReadOnlyList<ViewCandidate>> ViewCandidatesAsync(ReadScope scope, Guid[] streams, CancellationToken ct)
    {
        var lists = (await ListsAsync(scope, ct)).Spaces.SelectMany(space => space.Lists)
            .Where(list => !list.IsArchived).ToDictionary(list => list.Id);
        var candidates = new List<ViewCandidate>();
        foreach (var taskRow in await store.EntitiesAsync(streams, "task", false, ct))
        {
            var entity = new WebEntity(taskRow);
            var task = ReadTask(taskRow.AccountId, taskRow.EntityKey, entity, scope, includeNotes: false);
            if (task is not null && lists.TryGetValue(task.ListId, out var list))
                candidates.Add(new(task, entity, list.Position));
        }
        return candidates;
    }

    private async Task<IReadOnlyList<WebTask>> ViewPageAsync(ReadScope scope, IEnumerable<ViewCandidate> sorted, int offset, int limit, CancellationToken ct)
    {
        var tasks = sorted.Skip(offset).Take(limit).Select(candidate => candidate.Task).ToArray();
        return [.. TasksWithAssignees(scope, tasks, await AssigneesAsync(scope, tasks, ct))];
    }

    private static WebSavedView? SavedView(ReadScope scope, SyncEntityRow row)
    {
        var entity = new WebEntity(row);
        return !entity.IsDeleted && scope.IsReadable(row.AccountId, entity) && Guid.TryParse(row.EntityKey, out var id)
            ? new(id, scope.SpaceOf(row.AccountId, entity), entity.Text("name", "Name") ?? "Untitled") : null;
    }

    private static IEnumerable<ViewCondition> ViewNodes(ViewGroup group) =>
        group.Items.SelectMany(node => node is ViewGroup child ? ViewNodes(child) : [(ViewCondition)node]);

    private static int CompareSaved(ViewCandidate a, ViewCandidate b, IReadOnlyList<(ViewSortValue Value, bool Descending)> keys)
    {
        foreach (var (key, descending) in keys)
        {
            var compare = key switch
            {
                ViewSortValue.DueEmpty => (a.Task.DueDate is null).CompareTo(b.Task.DueDate is null),
                ViewSortValue.DueDate => Nullable.Compare(a.Task.DueDate, b.Task.DueDate),
                ViewSortValue.DueTime => (a.Task.DueTime?.Ticks ?? TimeSpan.TicksPerDay).CompareTo(b.Task.DueTime?.Ticks ?? TimeSpan.TicksPerDay),
                ViewSortValue.PlannedEmpty => (a.Task.PlannedDate is null).CompareTo(b.Task.PlannedDate is null),
                ViewSortValue.PlannedDate => Nullable.Compare(a.Task.PlannedDate, b.Task.PlannedDate),
                ViewSortValue.PlannedTime => (a.Task.PlannedTime?.Ticks ?? TimeSpan.TicksPerDay).CompareTo(b.Task.PlannedTime?.Ticks ?? TimeSpan.TicksPerDay),
                ViewSortValue.Priority => a.Task.Priority.CompareTo(b.Task.Priority),
                ViewSortValue.Created => Nullable.Compare(a.Created, b.Created),
                ViewSortValue.Changed => Nullable.Compare(a.Changed, b.Changed),
                ViewSortValue.Title => a.SortTitle.AsSpan().SequenceCompareTo(b.SortTitle),
                ViewSortValue.ListPosition => a.ListPosition.CompareTo(b.ListPosition),
                ViewSortValue.TaskPosition => a.Task.Position.CompareTo(b.Task.Position),
                _ => throw new ArgumentOutOfRangeException(nameof(keys)),
            };
            if (compare != 0) return descending ? -compare : compare;
        }
        return a.Task.Id.CompareTo(b.Task.Id);
    }

    internal sealed record ViewCandidate(WebTask Task, WebEntity Entity, long ListPosition)
    {
        public string Key { get; } = Task.Id.ToString("D");
        public DateTimeOffset? Created { get; } = Entity.Instant("create", "CreatedAtUtc");
        // Desktop sync uses the winning group clocks for the updated timestamp.
        public DateTimeOffset? Changed { get; } = Entity.Groups.Values.MaxBy(group => group.Hlc) is { } last
            ? DateTimeOffset.FromUnixTimeMilliseconds(last.Hlc.WallMillis) : null;
        // SQLite lower() folds ASCII, then sorts UTF-8 bytes with BINARY collation.
        public byte[] SortTitle { get; } = Encoding.UTF8.GetBytes(string.Concat(Task.Title.Select(c => c is >= 'A' and <= 'Z' ? char.ToLowerInvariant(c) : c)));
    }
}
