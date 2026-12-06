using Chaos.Application.Activity;
using Chaos.Application.Abstractions;
using Chaos.Application.Planning;
using NeoAstra.Rpc;

namespace Chaos.Desktop.Services;

/// <summary>The profile's local today; the frontend reloads its views when it changes.</summary>
public sealed record DayClockResponse(string Today, string NextDayStartsAtUtc, string ZoneId);
public sealed record DayClockRequest();
public sealed record DayClockResult(bool Ok, DayClockResponse? Clock, TaskErrorResponse? Error);
public sealed record DaySectionDto(string Id, string Name);
public sealed record DayTaskSectionDto(string TaskId, string SectionId);
public sealed record DayDiaryUpdateDto(string Id, string TaskId, string TaskTitle, string Category, string EntryAtUtc, string LocalTime, string Markdown);
public sealed record DaySummaryResponse(string Date, DayClockResponse Clock, bool Exists, bool Editable, int OpenCount, int FinishedCount, int RemainingMinutes, int UnknownEstimates,
    int AvailableMinutes = 0, int? WorkAllowanceMinutes = null, int WorkMinutes = 0,
    int BusyMinutes = 0, int FreeMinutes = 0, bool MeetingsDontFit = false, IReadOnlyList<CalendarMeetingDto>? Meetings = null,
    IReadOnlyList<DaySectionDto>? Sections = null, IReadOnlyList<DayTaskSectionDto>? TaskSections = null);
/// <summary>A yyyy-MM-dd local date, or null for today.</summary>
public sealed record DayOpenRequest(string? Date);
public sealed record DayOpenResponse(bool Ok, DaySummaryResponse? Day, TaskErrorResponse? Error, IReadOnlyList<DayDiaryUpdateDto>? DiaryUpdates = null);
public sealed record DaySuggestionsRequest();
public sealed record DaySuggestionResponse(TaskResponse Task, string ContainerName, string Reason);
public sealed record DaySuggestionsResponse(bool Ok, IReadOnlyList<DaySuggestionResponse> Suggestions, TaskErrorResponse? Error);
public sealed record DayItemRequest(string OperationId, string Date, string TaskId);
public sealed record DayMoveRequest(string OperationId, string Date, string TaskId, int Index);
public sealed record DayCarryOverRequest(string OperationId, string FromDate, IReadOnlyList<string>? TaskIds);
/// <summary>The whole section list of one day, in order; sections not listed are removed.</summary>
public sealed record DaySectionsRequest(string OperationId, string Date, IReadOnlyList<DaySectionDto> Sections);
/// <summary>Puts a task under a section of the day; a null section takes it out of any section.</summary>
public sealed record DayAssignSectionRequest(string OperationId, string Date, string TaskId, string? SectionId);
public sealed record DayChangeResponse(bool Ok, DaySummaryResponse? Day, int Changed, bool Replayed, TaskErrorResponse? Error);

/// <summary>My Day membership, suggestions, carry-over and the local-date clock (PLAN §10, WP8).</summary>
[NeoRpcService("myDay", Version = 1)]
public sealed class MyDayRpcService(MyDayCommands days)
{
    [NeoRpcMethod("clock")]
    public ValueTask<DayClockResult> ClockAsync(DayClockRequest request, CancellationToken ct) =>
        Rpc.Run<DayClockResult>("myDay.clock", async () => { return new(true, Map(await days.ClockAsync(ct)), null); },
            error => new(false, null, error));

    [NeoRpcMethod("open")]
    public ValueTask<DayOpenResponse> OpenAsync(DayOpenRequest request, CancellationToken ct) =>
        Rpc.Run<DayOpenResponse>("myDay.open", async () =>
        {
            var day = await days.OpenAsync(OptionalDate(request.Date, "date"), ct);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(day.Clock.ZoneId);
            return new(true, Map(day), null, [.. (day.DiaryUpdates ?? []).Select(entry => new DayDiaryUpdateDto(
                entry.Id, entry.TaskId, entry.TaskTitle, entry.Category.ToString(), StorageFormats.Instant(entry.EntryAtUtc),
                StorageFormats.Time(TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(entry.EntryAtUtc, zone).DateTime)), entry.Markdown))]);
        }, error => new(false, null, error));

    [NeoRpcMethod("suggestions")]
    public ValueTask<DaySuggestionsResponse> SuggestionsAsync(DaySuggestionsRequest request, CancellationToken ct) =>
        Rpc.Run<DaySuggestionsResponse>("myDay.suggestions", async () => {
            var suggestions = await days.SuggestAsync(ct);
            return new(true, [.. suggestions.Select(item => new DaySuggestionResponse(TaskRpcService.ToResponse(item.Task), item.ContainerName, item.Reason.ToString()))], null);
        },
            error => new(false, [], error));

    [NeoRpcMethod("add")]
    public ValueTask<DayChangeResponse> AddAsync(DayItemRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("myDay.add");
        return Change(() => days.AddAsync(new(request.OperationId, Date(request.Date, "date"), request.TaskId), ct));
    }

    [NeoRpcMethod("remove")]
    public ValueTask<DayChangeResponse> RemoveAsync(DayItemRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("myDay.remove");
        return Change(() => days.RemoveAsync(new(request.OperationId, Date(request.Date, "date"), request.TaskId), ct));
    }

    [NeoRpcMethod("move")]
    public ValueTask<DayChangeResponse> MoveAsync(DayMoveRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("myDay.move");
        return Change(() => days.MoveAsync(new(request.OperationId, Date(request.Date, "date"), request.TaskId, request.Index), ct));
    }

    [NeoRpcMethod("sections")]
    public ValueTask<DayChangeResponse> SectionsAsync(DaySectionsRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("myDay.sections");
        return Change(() => days.SetSectionsAsync(new(request.OperationId, Date(request.Date, "date"), [.. (request.Sections ?? []).Select(section => new DaySection(section.Id, section.Name))]), ct));
    }

    [NeoRpcMethod("assignSection")]
    public ValueTask<DayChangeResponse> AssignSectionAsync(DayAssignSectionRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("myDay.assignSection");
        return Change(() => days.AssignSectionAsync(new(request.OperationId, Date(request.Date, "date"), request.TaskId, request.SectionId), ct));
    }

    [NeoRpcMethod("carryOver")]
    public ValueTask<DayChangeResponse> CarryOverAsync(DayCarryOverRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("myDay.carryOver");
        return Change(() => days.CarryOverAsync(new(request.OperationId, Date(request.FromDate, "fromDate"), request.TaskIds), ct));
    }

    private static async ValueTask<DayChangeResponse> Change(Func<Task<DayChangeResult>> run)
    {
        try
        {
            var result = await run();
            return new(true, Map(result.Summary), result.Changed, result.Replayed, null);
        }
        catch (AppException error) { return new(false, null, 0, false, TaskRpcService.ToErrorResponse(error)); }
    }

    private static DayClockResponse Map(DayClock clock) =>
        new(StorageFormats.Date(clock.Today), StorageFormats.Instant(clock.NextDayStartsAtUtc), clock.ZoneId);

    private static DaySummaryResponse Map(DaySummary day) => new(
        StorageFormats.Date(day.Date),
        Map(day.Clock),
        day.Exists,
        day.Date >= day.Clock.Today,
        day.OpenCount,
        day.FinishedCount,
        day.RemainingMinutes,
        day.UnknownEstimates,
        day.AvailableMinutes,
        day.WorkAllowanceMinutes,
        day.WorkMinutes,
        day.BusyMinutes,
        day.FreeMinutes,
        day.MeetingsDontFit,
        [.. (day.Meetings ?? []).Select(CalendarRpcService.Map)],
        [.. (day.Sections ?? []).Select(section => new DaySectionDto(section.Id, section.Name))],
        [.. (day.SectionOf ?? new Dictionary<string, string>()).Select(pair => new DayTaskSectionDto(pair.Key, pair.Value))]);

    private static DateOnly Date(string? value, string field) =>
        OptionalDate(value, field) ?? throw AppException.Validation(field, "Choose a date.");

    private static DateOnly? OptionalDate(string? value, string field) => RpcParse.OptionalDate(value, field);
}
