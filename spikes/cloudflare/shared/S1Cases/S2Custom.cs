namespace S1;

/// <summary>F2b probe: a TimeZoneInfo built from rule data (America/New_York US rules for 2026 only) with CreateCustomTimeZone.</summary>
public static class S2Custom
{
    public static TimeZoneInfo NewYork()
    {
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 2, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2007, 1, 1), DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
        return TimeZoneInfo.CreateCustomTimeZone("America/New_York", TimeSpan.FromHours(-5), "New York", "EST", "EDT", [rule]);
    }

    public static string Probe(Func<string, TimeZoneInfo> _)
    {
        try { return S2Cases.Tz(id => id == "America/New_York" ? NewYork() : TimeZoneInfo.FindSystemTimeZoneById(id)); }
        catch (Exception e) { return e.GetType().FullName + ": " + e.Message; }
    }
}
