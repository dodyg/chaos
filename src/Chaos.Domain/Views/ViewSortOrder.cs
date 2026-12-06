namespace Chaos.Domain.Views;

public enum ViewSortValue { DueEmpty, DueDate, DueTime, PlannedEmpty, PlannedDate, PlannedTime, Priority, Created, Changed, Title, ListPosition, TaskPosition }

public static class ViewSortOrder
{
    /// <summary>Ordered keys with missing dates last in either direction. Callers append the task ID.</summary>
    public static IReadOnlyList<(ViewSortValue Value, bool Descending)> Keys(string? field, bool descending)
    {
        static (ViewSortValue, bool)[] Due(bool desc) =>
            [(ViewSortValue.DueEmpty, false), (ViewSortValue.DueDate, desc), (ViewSortValue.DueTime, desc)];

        return field switch
        {
            "planned" => [(ViewSortValue.PlannedEmpty, false), (ViewSortValue.PlannedDate, descending),
                (ViewSortValue.PlannedTime, descending), (ViewSortValue.Priority, true)],
            "priority" => [(ViewSortValue.Priority, descending), .. Due(false)],
            "created" => [(ViewSortValue.Created, descending)],
            "changed" => [(ViewSortValue.Changed, descending)],
            "title" => [(ViewSortValue.Title, descending)],
            "manual" => [(ViewSortValue.ListPosition, descending), (ViewSortValue.TaskPosition, descending)],
            _ => [.. Due(descending), (ViewSortValue.Priority, true)],
        };
    }
}
