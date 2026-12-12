namespace Chaos.Sync;

/// <summary>The one pinned-task rule every host shares: how many tasks a list or project can hold at the top of its page.</summary>
public static class TaskPins
{
    public const int MaxPerList = 6;

    public static string LimitMessage => $"A list can pin at most {MaxPerList} tasks. Unpin one first.";
}
