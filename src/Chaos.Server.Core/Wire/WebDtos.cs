using Chaos.Server.Data;
using Chaos.Sync;

namespace Chaos.Server.Web;

// Wire types moved from Chaos.Server (CLOUDFLARE.md CF3). Serialized by ServerJsonContext.

public sealed record WebCalendarEntry(Guid TaskId, string Title, Guid SpaceId, string Kind, TimeOnly? Time, long? EstimateMinutes);
public sealed record WebCalendarDay(DateOnly Date, IReadOnlyList<WebCalendarEntry> Entries, IReadOnlyList<WebMeeting> Meetings);
public sealed record WebCalendar(DateOnly Start, DateOnly Today, DateOnly? Previous, DateOnly? Next,
    DateTimeOffset? MeetingsAsOf, bool MeetingsPending, bool MeetingsStale, IReadOnlyList<WebCalendarDay> Days);
public sealed record WebFeed(Guid Id, string Title, string Url);
public sealed record WebFeedArticles(IReadOnlyList<WebFeedArticle> Articles);
public sealed record WebFollowFeed(string? Url);
public sealed record WebFeedArticle(string Id, string Title, string? Link, DateTimeOffset? PublishedAt, string? Excerpt);
public sealed record WebWeekEntry(WebTask Task, DateOnly? PlannedDate, DateOnly? DueDate);
public sealed record WebWeek(DateOnly? Start, IReadOnlyList<WebWeekEntry> Entries);
public sealed record WebAssigned(IReadOnlyList<WebTask> Tasks);
public sealed record WebDelegation(Guid Id, int State, string? Message, string? DoneDefinition, string? Response, bool CanRespond);
public sealed record WebList(Guid SpaceId, Guid Id, string Name, bool IsInbox, long Position, bool IsArchived);
/// <summary>
/// The lists of one space, as the picker groups them: Personal first, then each shared space the caller belongs to.
/// <see cref="Role"/> is the caller's role there (1 owner, 2 editor, 3 viewer); Personal has none.
/// </summary>
public sealed record WebSpace(Guid Id, string Name, bool IsShared, short? Role, bool CanChange, string? ColorKey, string? Icon,
    IReadOnlyList<WebList> Lists);
public sealed record WebLists(IReadOnlyList<WebSpace> Spaces);
/// <summary>A member named on a task, as an assignee. <see cref="IsMe"/> is the signed-in person.</summary>
public sealed record WebPerson(Guid MemberId, string Name, bool IsMe, DateTimeOffset? CompletedAt = null);
public sealed record WebNextOccurrence(Guid Id, DateOnly Date, IReadOnlyList<WebPerson> Assignees);
/// <summary>
/// A diary entry of a task: an update or a comment, and who wrote it. An entry an owner removed keeps its place with
/// no text (<see cref="RemovedByOwner"/>); the author's own deletion removes it.
/// </summary>
/// <summary>A subtask of a task. Status is the task status numbering: 0 open, 4 done, 5 cancelled.</summary>
public sealed record WebSubtask(Guid Id, string Title, string? Notes, long Status, long Position);
public sealed record WebAddSubtaskRequest(string? Title, Guid RequestId);
public sealed record WebEditSubtaskRequest(string? Title, string? Notes);
public sealed record WebUpdate(Guid Id, string Markdown, string Author, bool IsMine, DateTimeOffset At, bool RemovedByOwner);
public sealed record WebTask(Guid Id, Guid ListId, string Title, string? Notes, long Status, DateOnly? PlannedDate,
    DateOnly? DueDate, bool IsRecurring, long Priority, long Position, TimeOnly? PlannedTime, string? PlannedZoneId,
    TimeOnly? DueTime, string? DueZoneId)
{
    /// <summary>The space the task belongs to: the Personal space, or a shared space.</summary>
    public Guid SpaceId { get; init; }

    public bool IsOnMyDay { get; init; }

    /// <summary>The My Day section the task sits in on the day shown, or null (My Day responses only).</summary>
    public string? DaySectionId { get; init; }

    /// <summary>False in a space where the caller is a viewer: the service refuses changes to the task there.</summary>
    public bool CanChange { get; init; }

    /// <summary>Every live assignee must complete their own part before the task is Done.</summary>
    public bool EachMustComplete { get; init; }

    /// <summary>When the task was pinned to the top of its list's page, or null. A list pins at most six tasks.</summary>
    public DateTimeOffset? PinnedAt { get; init; }

    public WebNextOccurrence? NextOccurrence { get; init; }

    public WebDelegation? Delegation { get; init; }

    public IReadOnlyList<WebPerson> Assignees { get; init; } = [];

    /// <summary>The task's diary. Only <c>GET /tasks/{id}</c> fills it; rows in list and My Day responses leave it empty.</summary>
    public IReadOnlyList<WebUpdate> Updates { get; init; } = [];

    /// <summary>The task's subtasks in order. Only <c>GET /tasks/{id}</c> fills it.</summary>
    public IReadOnlyList<WebSubtask> Subtasks { get; init; } = [];

    public bool IsTerminal => Status is WebStatus.Done or WebStatus.Cancelled;
}
public sealed record WebNote(Guid Id, string Markdown, long Kind, long Position, bool IsArchived)
{
    /// <summary>For a drawing item (Kind 1): the stored strokes JSON and the canvas size it was drawn on.</summary>
    public Guid? SpaceId { get; init; }
    public IReadOnlyList<WebReferenceFile>? Attachments { get; init; }
    public string? Strokes { get; init; }
    public long? DrawingWidth { get; init; }
    public long? DrawingHeight { get; init; }
    public bool CanChange { get; init; }

    /// <summary>Set while the note is public: <c>pad/{stream}/{id}/{secret}</c>, the path of its public link. Null when it is not shared.</summary>
    public string? PublicPath { get; init; }
}
public sealed record WebPage(Guid Id, string Title, string Markdown, Guid? ParentId, DateOnly? DailyDate, long Position, Guid? SpaceId = null, IReadOnlyList<WebReferenceFile>? Attachments = null, bool CanChange = false, string? PublicPath = null);
/// <summary>What anyone with a public link sees: the title (empty for a pad note) and the text, which is the encrypted envelope for locked text.</summary>
public sealed record WebPublicItem(string Kind, string Title, string Markdown);

/// <summary>A publicly shared item with its secret, as the Worker keeps it in KV; <see cref="Matches"/> compares a link's secret in constant time.</summary>
public sealed record WebPublicShare(string Token, WebPublicItem Item)
{
    public bool Matches(string secret) =>
        secret.Length is > 0 and <= 64
        && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(Token), System.Text.Encoding.UTF8.GetBytes(secret));
}
public sealed record WebShareRequest(Guid RequestId, bool Enabled);
public sealed record WebPinRequest(bool Enabled);
public sealed record WebReferenceFile(Guid Id, string Name);
public sealed record WebAttachment(Guid StreamId, string Sha256, string MediaType, string FileName, bool Inline);
public sealed record WebSearchItem(string Kind, Guid Id, string Title, string? Snippet, string? Detail, bool? IsTerminal = null, string? SpaceName = null);
public sealed record WebSearchResult(IReadOnlyList<WebSearchItem> Items, bool Truncated);
public sealed record WebAppearance(string? Theme, string? Background);
public sealed record WebMeeting(string Id, string Title, bool AllDay, DateTimeOffset StartUtc, DateTimeOffset EndUtc, string Start, string End, string? VideoUrl, string? WebUrl, string? Color, bool Busy);
/// <summary>A named group of the day's tasks on My Day ("Morning", "Deep work"). Sections belong to one day plan and never change a task.</summary>
public sealed record WebDaySection(string Id, string Name);

/// <summary>The day's daily page: its id (to open it) and its Markdown text.</summary>
public sealed record WebDailyPage(Guid Id, string Markdown);

/// <summary>A diary entry the signed-in person wrote on a task during the day, with the local time it was written.</summary>
public sealed record WebDayDiaryUpdate(Guid Id, Guid TaskId, string TaskTitle, DateTimeOffset At, string LocalTime, string Markdown);

public sealed record WebToday(DateOnly Date, IReadOnlyList<WebTask> Tasks, IReadOnlyList<WebMeeting> Meetings)
{
    /// <summary>The day plan's sections in order; each open task names its section in <see cref="WebTask.DaySectionId"/>.</summary>
    public IReadOnlyList<WebDaySection> Sections { get; init; } = [];

    /// <summary>The day's daily page, or null when none has text.</summary>
    public WebDailyPage? DailyPage { get; init; }

    /// <summary>The diary entries written during the day, oldest first.</summary>
    public IReadOnlyList<WebDayDiaryUpdate> Diary { get; init; } = [];
}
public sealed record WebSavedView(Guid Id, Guid SpaceId, string Name);
public sealed record WebSavedViewPage(WebSavedView View, IReadOnlyList<WebTask> Tasks, int Offset, int Total);
public sealed record WebStandardViewPage(IReadOnlyList<WebTask> Tasks, int Offset, int Total);
public enum WebStandardView { Today, Upcoming, Overdue, Waiting, RecentlyCompleted, AssignedToMe, DelegatedByMe }
public sealed record WebCaptureRequest(string? Title, Guid? ListId, DateOnly? PlannedDate, Guid? RequestId);
public sealed record WebEditTaskRequest(string? Title, string? Notes, int? Status, bool SetPlannedDate,
    DateOnly? PlannedDate, bool SetDueDate, DateOnly? DueDate, int? PlanOffset);
public sealed record WebMoveDayTaskRequest(DateOnly Date, Guid TaskId, Guid RelativeTo, bool Before);
public sealed record WebCarryDayRequest(DateOnly Date, DateOnly FromDate);
public enum WebTaskAction
{
    Complete,
    Reopen,
    PlanToday,
    AddToMyDay,
    RemoveFromMyDay,
}
public sealed record WebTextCapture(string? Markdown, Guid RequestId);
/// <summary>Edits a page: the title, the Markdown, or both. A field left out is kept.</summary>
/// <summary>Creates a page in the Personal space. <c>RequestId</c> becomes the page ID, so a retry cannot create it twice.</summary>
public sealed record WebCreatePageRequest(string? Title, string? Markdown, Guid? ParentId, Guid RequestId);
/// <summary>Moves a page under another page of its space, or to the top level (no parent), after its new siblings.</summary>
public sealed record WebMovePageRequest(Guid? ParentId, Guid RequestId);
/// <summary>Deletes a page and the pages under it. The desktop lists them under Deleted pages, where they can be restored.</summary>
public sealed record WebDeletePageRequest(Guid RequestId);
/// <summary>Deletes a pad note. The desktop lists it under Deleted notes, where it can be restored.</summary>
public sealed record WebDeletePadRequest(Guid RequestId);
public sealed record WebEditPageRequest(string? Title, string? Markdown, Guid RequestId);
public sealed record WebDelegationResponse(bool Accept, string? Reason, Guid RequestId);

/// <summary>The task status values the read model needs to name.</summary>
public static class WebStatus
{
    public const int Done = 4;
    public const int Cancelled = 5;
}

public sealed record ListTasksResponse(WebList List, IReadOnlyList<WebTask> Tasks);

public sealed record SessionInfoResponse(Guid DeviceId, DateTimeOffset? ExpiresAt, string? AntiforgeryToken, string? AntiforgeryHeader);
