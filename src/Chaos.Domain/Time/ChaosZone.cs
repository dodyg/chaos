using System.Diagnostics.CodeAnalysis;

namespace Chaos.Domain.Time;

/// <summary>
/// An IANA time zone backed by generated transition data (<c>ZoneTable.g.cs</c>, 1970-2100), so it works where
/// <see cref="TimeZoneInfo"/> cannot load zones (the NetWasm Worker). It mirrors the <see cref="TimeZoneInfo"/>
/// members Chaos uses; <c>ChaosZoneParityTests</c> compares the two over a fixed grid of instants.
/// Outside 1970-2100 the first or last known offset applies.
/// </summary>
public sealed class ChaosZone
{
    private static readonly Dictionary<string, int> DataByZone = ZoneTable.Ids.ToDictionary(z => z.Id, z => z.Data, StringComparer.Ordinal);
    private static readonly Dictionary<string, string> AliasToId = ZoneTable.Aliases.ToDictionary(a => a.Alias, a => a.Id, StringComparer.Ordinal);
    private static readonly Dictionary<string, ChaosZone> Cache = new(StringComparer.Ordinal);
    private static readonly Dictionary<int, Rules> RulesCache = [];

    private readonly Rules _rules;

    private ChaosZone(string id, Rules rules)
    {
        Id = id;
        _rules = rules;
    }

    public static ChaosZone Utc { get; } = FindById("UTC");

    /// <summary>The canonical IANA ID (a stored Windows ID resolves to its primary IANA zone).</summary>
    public string Id { get; }

    /// <summary>Every IANA ID this build knows, sorted.</summary>
    public static IReadOnlyList<string> SupportedIds { get; } = [.. DataByZone.Keys.Order(StringComparer.Ordinal)];

    public static ChaosZone FindById(string id) =>
        TryFindById(id, out var zone) ? zone : throw new TimeZoneNotFoundException($"The time zone ID '{id}' was not found.");

    public static bool TryFindById(string? id, [NotNullWhen(true)] out ChaosZone? zone)
    {
        zone = null;
        if (string.IsNullOrEmpty(id))
        {
            return false;
        }

        lock (Cache)
        {
            if (Cache.TryGetValue(id, out zone))
            {
                return true;
            }

            var canonical = DataByZone.ContainsKey(id) ? id : AliasToId.GetValueOrDefault(id);
            if (canonical is null)
            {
                return false;
            }

            zone = Cache.TryGetValue(canonical, out var known) ? known : new ChaosZone(canonical, FindRules(canonical));
            Cache[canonical] = zone;
            Cache[id] = zone;
            return true;
        }
    }

    /// <summary>For desktop code that still holds a <see cref="TimeZoneInfo"/>; not used in the Worker.</summary>
    public static ChaosZone From(TimeZoneInfo zone) => FindById(zone.Id);

    public static implicit operator ChaosZone(TimeZoneInfo zone) => From(zone);

    /// <summary>The offset in force at <paramref name="utc"/>.</summary>
    public TimeSpan GetUtcOffset(DateTimeOffset utc) => TimeSpan.FromSeconds(_rules.At(utc.ToUnixTimeSeconds()).Offset);

    /// <summary>The instants at which the offset changes (1970-2100), for tests and diagnostics.</summary>
    public IReadOnlyList<DateTimeOffset> Transitions => [.. _rules.Starts.Select(s => DateTimeOffset.FromUnixTimeSeconds(s))];

    public bool IsDaylightSavingTime(DateTimeOffset utc) => _rules.At(utc.ToUnixTimeSeconds()).Dst;

    /// <summary>
    /// The offset for a wall time (or for the instant when <paramref name="time"/> is UTC). A skipped or repeated
    /// wall time returns the standard offset, as <see cref="TimeZoneInfo.GetUtcOffset(DateTime)"/> does.
    /// </summary>
    public TimeSpan GetUtcOffset(DateTime time)
    {
        if (time.Kind == DateTimeKind.Utc)
        {
            return GetUtcOffset(new DateTimeOffset(time, TimeSpan.Zero));
        }

        var solutions = Solve(time);
        return solutions.Count == 1
            ? TimeSpan.FromSeconds(solutions[0].Offset)
            : TimeSpan.FromSeconds(StandardOf(time, solutions));
    }

    /// <summary>A wall time in a spring-forward gap.</summary>
    public bool IsInvalidTime(DateTime time) => time.Kind != DateTimeKind.Utc && Solve(time).Count == 0;

    /// <summary>A wall time repeated by a fall-back.</summary>
    public bool IsAmbiguousTime(DateTime time) => time.Kind != DateTimeKind.Utc && Solve(time).Count > 1;

    public TimeSpan[] GetAmbiguousTimeOffsets(DateTime time)
    {
        var solutions = Solve(time);
        if (solutions.Count < 2)
        {
            throw new ArgumentException("The supplied DateTime is not in an ambiguous time range.", nameof(time));
        }

        return [.. solutions.Select(s => TimeSpan.FromSeconds(s.Offset)).Distinct().OrderByDescending(o => o)];
    }

    public static DateTimeOffset ConvertTime(DateTimeOffset instant, ChaosZone zone)
    {
        var offset = zone.GetUtcOffset(instant);
        return new DateTimeOffset(instant.UtcDateTime.Ticks + offset.Ticks, offset);
    }

    /// <summary>
    /// A wall time to UTC. Throws <see cref="ArgumentException"/> for a skipped time; a repeated time uses the
    /// standard offset.
    /// </summary>
    public static DateTime ConvertTimeToUtc(DateTime local, ChaosZone zone)
    {
        if (local.Kind == DateTimeKind.Utc)
        {
            return local;
        }

        if (zone.IsInvalidTime(local))
        {
            throw new ArgumentException("The supplied DateTime represents an invalid time.", nameof(local));
        }

        return DateTime.SpecifyKind(local - zone.GetUtcOffset(local), DateTimeKind.Utc);
    }

    public override string ToString() => Id;

    private readonly record struct Solution(long Seconds, int Offset, bool Dst);

    /// <summary>Instants whose local wall time equals <paramref name="time"/>: none (gap), one, or two (overlap).</summary>
    private List<Solution> Solve(DateTime time)
    {
        var wall = WallSeconds(time);
        var found = new List<Solution>(2);
        var candidates = new HashSet<(int Offset, bool Dst)>
        {
            _rules.At(wall - 86400),
            _rules.At(wall),
            _rules.At(wall + 86400),
        };
        foreach (var candidate in candidates)
        {
            var utc = wall - candidate.Offset;
            var actual = _rules.At(utc);
            if (actual.Offset == candidate.Offset)
            {
                found.Add(new Solution(utc, actual.Offset, actual.Dst));
            }
        }

        return [.. found.DistinctBy(s => s.Seconds)];
    }

    private static long WallSeconds(DateTime time) =>
        (time.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerSecond;

    private int StandardOf(DateTime time, List<Solution> solutions)
    {
        if (solutions.Count > 1)
        {
            // Overlap: the offset that is not daylight saving, else the smaller.
            var standard = solutions.Where(s => !s.Dst).Select(s => s.Offset).ToList();
            return standard.Count > 0 ? standard.Min() : solutions.Min(s => s.Offset);
        }

        // Gap: the standard offset of the two sides.
        var wall = WallSeconds(time);
        var before = _rules.At(wall - 86400);
        var after = _rules.At(wall + 86400);
        if (!before.Dst)
        {
            return before.Offset;
        }

        return !after.Dst ? after.Offset : Math.Min(before.Offset, after.Offset);
    }

    private static Rules FindRules(string id)
    {
        var index = DataByZone[id];
        lock (RulesCache)
        {
            if (!RulesCache.TryGetValue(index, out var rules))
            {
                rules = Rules.Decode(Convert.FromBase64String(ZoneTable.Data[index]));
                RulesCache[index] = rules;
            }

            return rules;
        }
    }

    private sealed class Rules((int Offset, bool Dst) initial, uint[] starts, (int Offset, bool Dst)[] states)
    {
        public uint[] Starts => starts;

        public (int Offset, bool Dst) At(long unixSeconds)
        {
            if (starts.Length == 0 || unixSeconds < starts[0])
            {
                return initial;
            }

            var lo = 0;
            var hi = starts.Length - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (starts[mid] <= unixSeconds)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            return states[lo];
        }

        public static Rules Decode(byte[] data)
        {
            static (int, bool) State(int packed) => (packed >> 1, (packed & 1) == 1);
            var initial = State(BitConverter.ToInt32(data, 0));
            var count = (data.Length - 4) / 8;
            var starts = new uint[count];
            var states = new (int Offset, bool Dst)[count];
            for (var i = 0; i < count; i++)
            {
                starts[i] = BitConverter.ToUInt32(data, 4 + (i * 8));
                states[i] = State(BitConverter.ToInt32(data, 8 + (i * 8)));
            }

            return new Rules(initial, starts, states);
        }
    }
}
