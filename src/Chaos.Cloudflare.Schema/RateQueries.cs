using Chaos.Server.Data;

namespace Chaos.Cloudflare.Schema;

/// <summary>The shared fixed-window counters (<c>RateCounters</c>).</summary>
internal static class RateQueries
{
    public static IEnumerable<QueryDef> Define()
    {
        // One statement counts a hit and says how many there have been in the window; the window restarts when it is a full window old.
        yield return new QueryDef
        {
            Name = "RateHit",
            RawSql = "INSERT INTO \"RateCounters\" (\"Key\", \"WindowStart\", \"Count\") VALUES (?1, ?2, 1) ON CONFLICT (\"Key\") DO UPDATE SET "
                + "\"WindowStart\" = CASE WHEN ?2 - \"WindowStart\" >= ?3 THEN ?2 ELSE \"WindowStart\" END, "
                + "\"Count\" = CASE WHEN ?2 - \"WindowStart\" >= ?3 THEN 1 ELSE \"Count\" + 1 END RETURNING \"Count\" AS \"Value\"",
            Parameters = [("key", "string"), ("now", "long"), ("window", "long")],
            RecordName = "ValueRow",
            Columns = [("Value", "long")],
        };
        yield return new QueryDef { Name = "CronDeleteRateCounters", RawSql = "DELETE FROM \"RateCounters\" WHERE \"WindowStart\" < ?1", Parameters = [("before", "long")] };
    }
}
