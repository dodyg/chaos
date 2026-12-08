using Chaos.Domain.Time;
using System.Globalization;
using Chaos.Domain.Planning;
using Microsoft.EntityFrameworkCore;
using static Chaos.Server.Web.WebTaskWrites;

namespace Chaos.Server.Web;

internal sealed record WebCalendarEntry(Guid TaskId, string Title, Guid SpaceId, string Kind, TimeOnly? Time, long? EstimateMinutes);
internal sealed record WebCalendarDay(DateOnly Date, IReadOnlyList<WebCalendarEntry> Entries, IReadOnlyList<WebMeeting> Meetings);
internal sealed record WebCalendar(DateOnly Start, DateOnly Today, DateOnly? Previous, DateOnly? Next,
    DateTimeOffset? MeetingsAsOf, bool MeetingsPending, bool MeetingsStale, IReadOnlyList<WebCalendarDay> Days);

internal sealed partial class WebReadModel
{
    private const int CalendarDays = 14;
    // Keep a day at either end for local midnights and their UTC offsets.
    internal static readonly DateOnly FirstCalendarStart = DateOnly.MinValue.AddDays(1);
    internal static readonly DateOnly LastCalendarStart = DateOnly.MaxValue.AddDays(-CalendarDays);

    public async Task<WebCalendar> CalendarAsync(ReadScope scope, DateOnly? requestedStart, Guid? space, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (today, zone) = await LocalDayAsync(scope.Account, now, ct);
        var start = requestedStart ?? today;
        var end = start.AddDays(CalendarDays - 1);
        var entries = await CalendarEntriesAsync(scope, space, start, end, ct);
        var calendars = space is null || space == scope.Account.PersonalSpaceId ? await MeetingCachesAsync(scope.Account, ct) : [];
        var oldest = calendars.Min(cache => cache.Snapshot?.FetchedAt);
        var days = new List<WebCalendarDay>(CalendarDays);
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            days.Add(new(day, [.. entries[day].OrderBy(entry => entry.Time).ThenBy(entry => entry.Kind)
                .ThenBy(entry => entry.Title, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.TaskId)],
                MeetingsOn(calendars, day, zone, clipToDay: true)));
        }

        return new(start, today,
            start.DayNumber - CalendarDays >= FirstCalendarStart.DayNumber ? start.AddDays(-CalendarDays) : null,
            start.DayNumber + CalendarDays <= LastCalendarStart.DayNumber ? start.AddDays(CalendarDays) : null,
            oldest, calendars.Any(cache => cache.Snapshot is null), oldest < now.AddMinutes(-30), days);
    }

    private async Task<ILookup<DateOnly, WebCalendarEntry>> CalendarEntriesAsync(
        ReadScope scope, Guid? space, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var streams = space is { } id ? new[] { scope.StreamOf(id) } : scope.StreamIds;
        var first = DateText(start);
        var last = DateText(end);
        var tasks = await db.SyncEntities.FromSqlInterpolated($"""
            SELECT "StreamId", "Kind", "EntityKey", "Groups" - 'notes' AS "Groups", "PurgedAt", "MovedTo", "LastSeq", "UpdatedAt"
            FROM "SyncEntities" WHERE "StreamId" = ANY({streams}) AND "Kind" = 'task'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL
              AND ("Groups" -> 'planned' -> 'values' ->> 'PlannedDate' BETWEEN {first} AND {last}
                OR "Groups" -> 'due' -> 'values' ->> 'DueDate' BETWEEN {first} AND {last})
            """).AsNoTracking().ToListAsync(ct);
        var openLists = (await Rows(streams, "container").ToListAsync(ct)).Select(row => ReadList(row, scope))
            .OfType<WebList>().Where(list => !list.IsArchived).Select(list => (list.SpaceId, list.Id)).ToHashSet();
        var entries = new List<(DateOnly Date, WebCalendarEntry Entry)>();
        foreach (var row in tasks)
        {
            var entity = new WebEntity(row);
            var task = ReadTask(row.AccountId, row.EntityKey, entity, scope, includeNotes: false);
            if (task is null || task.IsTerminal || !openLists.Contains((task.SpaceId, task.ListId))) continue;
            if (task.PlannedDate is { } planned && planned >= start && planned <= end)
                entries.Add((planned, new(task.Id, task.Title, task.SpaceId, "planned", task.PlannedTime, entity.Number("estimate", "EstimateMinutes"))));
            if (task.DueDate is { } due && due >= start && due <= end)
                entries.Add((due, new(task.Id, task.Title, task.SpaceId, "due", task.DueTime, null)));
        }
        return entries.ToLookup(item => item.Date, item => item.Entry);
    }

    private static IReadOnlyList<WebMeeting> MeetingsOn(
        IReadOnlyList<MeetingCache> calendars, DateOnly day, ChaosZone zone, bool clipToDay = false)
    {
        if (calendars.Count == 0) return [];
        var (start, end) = MeetingTime.DayBounds(day, zone);
        string LocalTime(DateTimeOffset instant) => ChaosZone.ConvertTime(instant, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        return [.. calendars.SelectMany(cache => (cache.Snapshot?.Events ?? [])
            .Where(item => item.AllDay ? item.StartDate <= day && item.EndDate > day : item.StartUtc < end && item.EndUtc > start)
            .Select(item => new WebMeeting(cache.SourceId + ":" + item.ExternalId, item.Title, item.AllDay, item.StartUtc, item.EndUtc,
                LocalTime(clipToDay && !item.AllDay && item.StartUtc < start ? start : item.StartUtc),
                clipToDay && !item.AllDay && item.EndUtc >= end ? "24:00" : LocalTime(item.EndUtc),
                item.VideoUrl, item.WebUrl, cache.Color, item.Busy && cache.CountsAsBusy)))
            .OrderByDescending(meeting => meeting.AllDay).ThenBy(meeting => meeting.StartUtc).ThenBy(meeting => meeting.Title)];
    }
}
