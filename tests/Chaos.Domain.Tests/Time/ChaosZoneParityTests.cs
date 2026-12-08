using Chaos.Domain.Time;

namespace Chaos.Domain.Tests.Time;

/// <summary>ChaosZone must give the same answers as TimeZoneInfo for every supported zone (CLOUDFLARE.md section 1.4).</summary>
public sealed class ChaosZoneParityTests
{
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(15);

    [Test]
    public async Task EverySupportedZone_MatchesTimeZoneInfo_OverInstantsAndWallTimes()
    {
        var failures = new List<string>();
        foreach (var id in ChaosZone.SupportedIds)
        {
            var expected = TimeZoneInfo.FindSystemTimeZoneById(id);
            var actual = ChaosZone.FindById(id);

            var instants = new SortedSet<DateTimeOffset>();
            for (var t = new DateTimeOffset(1970, 1, 1, 3, 17, 0, TimeSpan.Zero); t.Year < 2101; t = t.AddDays(5))
            {
                instants.Add(t);
            }

            var walls = new SortedSet<DateTime>();
            foreach (var transition in actual.Transitions)
            {
                foreach (var shift in new[] { -1L, 0L, 1L, 3599L, -3599L })
                {
                    instants.Add(transition.AddSeconds(shift));
                }

                var local = ChaosZone.ConvertTime(transition, actual).DateTime;
                for (var w = local.AddHours(-3); w <= local.AddHours(3); w += Step)
                {
                    walls.Add(DateTime.SpecifyKind(w, DateTimeKind.Unspecified));
                }
            }

            foreach (var instant in instants)
            {
                var want = TimeZoneInfo.ConvertTime(instant, expected);
                var got = ChaosZone.ConvertTime(instant, actual);
                if (want != got || want.Offset != got.Offset || expected.IsDaylightSavingTime(instant) != actual.IsDaylightSavingTime(instant))
                {
                    failures.Add($"{id} instant {instant:O}: expected {want:O}, got {got:O}");
                    break;
                }
            }

            var boundaryTransitions = actual.Transitions
                .Select(t => ChaosZone.ConvertTime(t, actual).DateTime)
                .Where(local => (local.Month == 12 && local.Day == 31) || (local.Month == 1 && local.Day == 1))
                .ToList();
            foreach (var wall in walls)
            {
                // TimeZoneInfo's adjustment rules end at 23:59:59.999 on 31 December, so it misses a repeated hour (or
                // gap) that straddles the new year (America/Cuiaba 1973 and similar). ChaosZone follows the real rules.
                if (boundaryTransitions.Any(b => Math.Abs((b - wall).TotalHours) <= 3))
                {
                    continue;
                }

                var mismatch = Compare(expected, actual, wall);
                if (mismatch is not null)
                {
                    failures.Add($"{id} wall {wall:O}: {mismatch}");
                    break;
                }
            }
        }

        await Assert.That(failures.Take(20).ToList()).IsEmpty();
    }

    [Test]
    public async Task WindowsIds_ResolveToTheirPrimaryIanaZone()
    {
        var zone = ChaosZone.FindById("Egypt Standard Time");
        await Assert.That(zone.Id).IsEqualTo("Africa/Cairo");
    }

    [Test]
    public async Task UnknownZone_IsNotFound()
    {
        await Assert.That(ChaosZone.TryFindById("Mars/Olympus", out _)).IsFalse();
    }

    private static string? Compare(TimeZoneInfo expected, ChaosZone actual, DateTime wall)
    {
        if (expected.IsInvalidTime(wall) != actual.IsInvalidTime(wall))
        {
            return $"IsInvalidTime {expected.IsInvalidTime(wall)} vs {actual.IsInvalidTime(wall)}";
        }

        if (expected.IsAmbiguousTime(wall) != actual.IsAmbiguousTime(wall))
        {
            return $"IsAmbiguousTime {expected.IsAmbiguousTime(wall)} vs {actual.IsAmbiguousTime(wall)}";
        }

        if (expected.GetUtcOffset(wall) != actual.GetUtcOffset(wall))
        {
            return $"GetUtcOffset {expected.GetUtcOffset(wall)} vs {actual.GetUtcOffset(wall)}";
        }

        if (expected.IsAmbiguousTime(wall)
            && !expected.GetAmbiguousTimeOffsets(wall).Order().SequenceEqual(actual.GetAmbiguousTimeOffsets(wall).Order()))
        {
            return "GetAmbiguousTimeOffsets";
        }

        if (!expected.IsInvalidTime(wall) && TimeZoneInfo.ConvertTimeToUtc(wall, expected) != ChaosZone.ConvertTimeToUtc(wall, actual))
        {
            return "ConvertTimeToUtc";
        }

        return null;
    }
}
