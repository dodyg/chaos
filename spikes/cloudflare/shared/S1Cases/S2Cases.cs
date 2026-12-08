using System.Globalization;
using System.Text;

namespace S1;

public static class S2Cases
{
    static readonly string[] Zones = ["UTC", "Africa/Cairo", "America/New_York", "Europe/London", "Asia/Jakarta", "Australia/Lord_Howe"];
    static readonly string[] Instants = ["2026-03-08T07:30:00Z", "2026-03-29T00:30:00Z", "2026-10-25T00:30:00Z", "2026-11-01T05:30:00Z"];

    static string Q(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    public static string Tz(Func<string, TimeZoneInfo> find)
    {
        var parts = new List<string>();
        foreach (var id in Zones)
        {
            try
            {
                var zone = find(id);
                var offsets = Instants.Select(s =>
                {
                    var t = DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                    return Q(zone.GetUtcOffset(t).ToString("c", CultureInfo.InvariantCulture));
                });
                var conv = TimeZoneInfo.ConvertTime(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero), zone);
                parts.Add(Q(id) + ":{\"found\":true,\"offsets\":[" + string.Join(",", offsets) + "],\"convert\":" + Q(conv.ToString("o", CultureInfo.InvariantCulture)) + "}");
            }
            catch (Exception e)
            {
                parts.Add(Q(id) + ":{\"found\":false,\"error\":" + Q(e.GetType().Name + ": " + e.Message) + "}");
            }
        }
        return "{" + string.Join(",", parts) + "}";
    }
}
