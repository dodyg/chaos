using System.Globalization;
using System.Text;
#if FEED
using Chaos.Application.Abstractions;
using Chaos.Infrastructure.Feeds;
#endif
using Chaos.Domain.Capture;
using Chaos.Domain.Recurrence;
using Chaos.Sync;

namespace S1;

/// <summary>Shared by the Worker and the net11.0 reference console, so both run identical inputs. Output is hand-built JSON.</summary>
public static class S1Cases
{
    static string Q(string? s) => s is null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\n") + "\"";
    static string Dt(DateTime? d) => d is null ? "null" : Q(d.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));

    public static string QuickAdd(string text, string zone)
    {
        var ctx = new QuickAddContext(new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero), zone, "yyyy-MM-dd", DayOfWeek.Monday,
            new TimeOnly(9, 0), [], [], []);
        var r = QuickAddParser.Parse(text, ctx);
        var d = r.Draft;
        var sb = new StringBuilder("{");
        sb.Append("\"title\":").Append(Q(d.Title));
        sb.Append(",\"plannedDate\":").Append(Q(d.PlannedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        sb.Append(",\"plannedTime\":").Append(Q(d.PlannedTime?.ToString("HH:mm", CultureInfo.InvariantCulture)));
        sb.Append(",\"dueDate\":").Append(Q(d.DueDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        sb.Append(",\"zone\":").Append(Q(d.ZoneId));
        sb.Append(",\"priority\":").Append(Q(d.Priority?.ToString()));
        sb.Append(",\"estimate\":").Append(d.EstimateMinutes?.ToString(CultureInfo.InvariantCulture) ?? "null");
        sb.Append(",\"firstOccurrence\":").Append(Dt(d.FirstOccurrence));
        sb.Append(",\"tags\":[").Append(string.Join(",", d.Tags.Select(t => Q(t.Path)))).Append(']');
        sb.Append(",\"tokens\":[").Append(string.Join(",", r.Tokens.Select(t => Q($"{t.Kind}:{t.Start}-{t.End}:{t.State}")))).Append(']');
        sb.Append(",\"warnings\":[").Append(string.Join(",", r.Warnings.Select(w => Q(w.Code)))).Append(']');
        return sb.Append('}').ToString();
    }

    static RecurrenceRule Rule(RecurrenceFrequency f, DayOfWeek[] weekdays, int? ordinal = null, DayOfWeek? ordinalWeekday = null) =>
        new(RecurrenceMode.FixedSchedule, f, 1, new DateOnly(2026, 3, 1), null, "UTC", weekdays, null, ordinal, ordinalWeekday, null,
            RecurrenceEndKind.Never, null, null);

    public static string Recurrence()
    {
        var rules = new (string Name, RecurrenceRule Rule)[]
        {
            ("daily", Rule(RecurrenceFrequency.Day, [])),
            ("weeklyMonWed", Rule(RecurrenceFrequency.Week, [DayOfWeek.Monday, DayOfWeek.Wednesday])),
            ("monthlyLastFriday", Rule(RecurrenceFrequency.Month, [], -1, DayOfWeek.Friday)),
        };
        var parts = rules.Select(x => Q(x.Name) + ":[" + string.Join(",",
            RecurrenceCalculator.Expand(x.Rule, new DateOnly(2026, 3, 1), new DateOnly(2026, 12, 31), 5)
                .Select(d => Dt(d))) + "]");
        return "{" + string.Join(",", parts) + "}";
    }

    public static string Routing()
    {
        var kinds = new[] { "task", "space", "space_member", "profile", "board_setting" };
        return "{" + string.Join(",", kinds.Select(k =>
        {
            var info = SyncKinds.Find(k);
            var r = info?.Route;
            return Q(k) + ":" + (r is null ? "null" : "{" + $"\"kind\":{Q(r.Kind.ToString())},\"parent\":{Q(r.ParentKind)},\"column\":{Q(r.Column)},\"keyPart\":{r.KeyPart?.ToString(CultureInfo.InvariantCulture) ?? "null"},\"group\":{Q(r.Group)},\"keyParts\":{info!.KeyParts},\"order\":{info.ApplyOrder}" + "}");
        })) + "}";
    }

    const string A = "00000000000000000000000000000001", B = "00000000000000000000000000000002";
    static SyncGroupState G(long wall, int counter, string device, string col, object? v) =>
        new(new Hlc(wall, counter, device), new SyncGroupValues(new Dictionary<string, object?> { [col] = v }));

    static string Result(MergeResult r) =>
        "{" + $"\"purge\":{(r.Purge ? "true" : "false")},\"changed\":{(r.Changed ? "true" : "false")},\"winners\":[{string.Join(",", r.Winners.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(Q))}],\"merged\":[{string.Join(",", r.Merged.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => Q(k.Key + "=" + k.Value.Values.Values.First().Value + "@" + k.Value.Hlc.WallMillis)))}],\"replaced\":[{string.Join(",", r.Replaced.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(Q))}]" + "}";

    public static string MergeCases()
    {
        var newer = Merge.Apply(new Dictionary<string, SyncGroupState> { ["title"] = G(1000, 0, A, "Title", "old") },
            SyncChange.Upsert("c1", "task", "t1", new Dictionary<string, SyncGroupState> { ["title"] = G(2000, 0, B, "Title", "new") }));
        var older = Merge.Apply(new Dictionary<string, SyncGroupState> { ["title"] = G(2000, 0, A, "Title", "mine") },
            SyncChange.Upsert("c1", "task", "t1", new Dictionary<string, SyncGroupState> { ["title"] = G(1000, 0, B, "Title", "theirs") }));
        var purge = Merge.Apply(new Dictionary<string, SyncGroupState> { ["title"] = G(2000, 0, A, "Title", "x") },
            SyncChange.Purge("c2", "task", "t1"));
        return "{\"newerWins\":" + Result(newer) + ",\"olderLoses\":" + Result(older) + ",\"purge\":" + Result(purge) + "}";
    }

#if FEED
    public const string Rss = """
        <?xml version="1.0" encoding="UTF-8"?><rss version="2.0"><channel><title>Spike feed</title><link>https://example.com/</link>
        <item><title>First post</title><link>https://example.com/1</link><guid>g-1</guid><pubDate>Mon, 09 Mar 2026 10:00:00 GMT</pubDate><description>Hello</description></item>
        <item><title>Second post</title><link>https://example.com/2</link><guid>g-2</guid><pubDate>Tue, 10 Mar 2026 10:00:00 GMT</pubDate><description>World</description></item>
        </channel></rss>
        """;

    public static string Feed()
    {
        var f = new RocketFeedParser().Parse(Rss);
        return "{" + $"\"title\":{Q(f.Title)},\"siteUrl\":{Q(f.SiteUrl)},\"items\":[{string.Join(",", f.Items.Select(i => "{" + $"\"id\":{Q(i.ExternalId)},\"title\":{Q(i.Title)},\"link\":{Q(i.Link)},\"published\":{Q(i.PublishedUtc?.UtcDateTime.ToString("o", CultureInfo.InvariantCulture))}" + "}"))}]" + "}";
    }
#endif
}
