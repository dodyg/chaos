using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Chaos.Application.Tasks;
using Chaos.Sync;

namespace Chaos.Application.Planning;

/// <summary>
/// Day plan writes shared by My Day and My Week (PLAN §10 "Day initialization"): creating a
/// day once, seeding it from the confirmed week in the same transaction, and placing tasks.
/// </summary>
internal static class DayPlanning
{
    /// <summary>
    /// Creates the plan for one date once. When a confirmed week covers the date, its
    /// assignments for that date seed the new day (origin Week) and the revision is recorded;
    /// an existing day is never reseeded, so a task the person removed stays removed.
    /// </summary>
    public static async Task<DayPlanRecord> EnsurePlanAsync(IDataSession session, string profileId, DateOnly date, DateTimeOffset now, CancellationToken token)
    {
        if (await session.DayPlans.FindAsync(profileId, date, token) is { } existing)
        {
            return existing;
        }

        var week = await WeekResolution.ConfirmedContainingAsync(session, profileId, date, token);
        // A new day starts with the section names of the latest recent day that had some, so "Morning" and
        // "Afternoon" do not have to be typed again each day. Which task sits where is never inherited.
        var inherited = (await session.DayPlans.ListRangeAsync(profileId, date.AddDays(-14), date.AddDays(-1), token))
            .LastOrDefault(plan => plan.SectionsJson is not null)?.SectionsJson;
        var created = await session.DayPlans.TryAddAsync(new DayPlanRecord
        {
            // §7.5: the id is the day's natural key, so two devices opening the same day make one row.
            Id = StorageFormats.NameBasedId(NameBasedId.Names.DayPlan(profileId, date)),
            ProfileId = profileId,
            LocalDate = date,
            SeededWeekPlanId = week?.Id,
            SeededWeekRevision = week?.ConfirmedRevision,
            SectionsJson = inherited,
            InitializedAtUtc = now,
            Version = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        }, token);
        var plan = await session.DayPlans.FindAsync(profileId, date, token)
            ?? throw new AppException(AppErrorKind.StorageUnavailable, "My Day could not be prepared. Try again.");

        if (created && week is not null)
        {
            foreach (var taskId in await AssignedOpenTaskIdsAsync(session, week.Id, date, token))
            {
                await PlaceAsync(session, plan, taskId, DayPlanItemOrigin.Week, now, token);
            }
        }

        return plan;
    }

    /// <summary>Open, nondeleted tasks a confirmed week assigns to <paramref name="date"/>, in day order.</summary>
    public static async Task<IReadOnlyList<string>> AssignedOpenTaskIdsAsync(IDataSession session, string weekPlanId, DateOnly date, CancellationToken token)
    {
        var taskIds = new List<string>();
        foreach (var assignment in await session.Weeks.ListAssignmentsAsync(weekPlanId, token))
        {
            if (assignment.LocalDate == date && await session.Tasks.GetAsync(assignment.TaskId, token) is { IsTerminal: false })
            {
                taskIds.Add(assignment.TaskId);
            }
        }

        return taskIds;
    }

    /// <returns>True when the task was added or brought back; false when it was already on the day.</returns>
    public static async Task<bool> PlaceAsync(IDataSession session, DayPlanRecord plan, string taskId, DayPlanItemOrigin origin, DateTimeOffset now, CancellationToken token, string? sectionId = null)
    {
        var existing = await session.DayPlans.FindItemAsync(plan.Id, taskId, token);
        if (existing is { RemovedAtUtc: null })
        {
            return false;
        }

        var active = await session.DayPlans.ListItemsAsync(plan.Id, includeRemoved: false, token);
        var position = active.Count == 0 ? 0 : active.Max(item => item.Position) + RankOrdering.Gap;
        if (existing is not null)
        {
            await UpdateItemAsync(session, existing with
            {
                RemovedAtUtc = null,
                Origin = origin,
                AddedAtUtc = now,
                Position = position,
                SectionId = sectionId,
                UpdatedAtUtc = now,
                Version = existing.Version + 1,
            }, existing.Version, token);
            return true;
        }

        await session.DayPlans.AddItemAsync(new DayPlanItemRecord
        {
            // §7.5: dayplanitem:{dayPlanId}:{taskId}; re-adding a removed task revives the same row id.
            Id = StorageFormats.NameBasedId(NameBasedId.Names.DayPlanItem(plan.Id, taskId)),
            DayPlanId = plan.Id,
            TaskId = taskId,
            Position = position,
            Origin = origin,
            AddedAtUtc = now,
            SectionId = sectionId,
            Version = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        }, token);
        return true;
    }

    /// <summary>Takes a task off a day, keeping its row so it is never silently put back.</summary>
    public static async Task<bool> RemoveAsync(IDataSession session, DayPlanRecord plan, string taskId, DateTimeOffset now, CancellationToken token)
    {
        var item = await session.DayPlans.FindItemAsync(plan.Id, taskId, token);
        if (item is null || item.RemovedAtUtc is not null)
        {
            return false;
        }

        await UpdateItemAsync(session, item with { RemovedAtUtc = now, UpdatedAtUtc = now, Version = item.Version + 1 }, item.Version, token);
        return true;
    }

    /// <summary>The day's sections in order; an unreadable value counts as none.</summary>
    public static IReadOnlyList<DaySection> ReadSections(DayPlanRecord? plan)
    {
        if (plan?.SectionsJson is not { Length: > 0 } json)
        {
            return [];
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<DaySection>>(json, StoredJsonFormats.Options) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    public static string? WriteSections(IReadOnlyList<DaySection> sections) =>
        sections.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(sections, StoredJsonFormats.Options);

    /// <summary>Stores the day's section list and returns the updated plan.</summary>
    public static async Task<DayPlanRecord> SetSectionsAsync(IDataSession session, DayPlanRecord plan, IReadOnlyList<DaySection> sections, DateTimeOffset now, CancellationToken token)
    {
        var updated = plan with { SectionsJson = WriteSections(sections), UpdatedAtUtc = now, Version = plan.Version + 1 };
        return await session.DayPlans.UpdateSectionsAsync(updated, plan.Version, token)
            ?? throw AppException.VersionConflict("My Day changed in the meantime. Refresh and try again.");
    }

    public static async Task UpdateItemAsync(IDataSession session, DayPlanItemRecord item, long expectedVersion, CancellationToken token)
    {
        if (await session.DayPlans.UpdateItemAsync(item, expectedVersion, token) is null)
        {
            throw AppException.VersionConflict("My Day changed in the meantime. Refresh and try again.");
        }
    }
}
