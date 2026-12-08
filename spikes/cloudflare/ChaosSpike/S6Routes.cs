using SharpFlare;
using SharpFlare.Bindings;
using S6;

namespace ChaosSpike;

/// <summary>S6b: only generated statements (D1Queries.g.cs) touch D1 here.</summary>
internal static class S6Routes
{
    public static async Task<string> Seed(CfEnv env)
    {
        var db = env.GetD1("DB");
        var statements = new List<CfD1PreparedStatement>();
        statements.AddRange(S6.Seed.Streams().Select(e => D1Queries.InsertSyncStreamStatement(db, e)));
        statements.AddRange(S6.Seed.Changes().Select(e => D1Queries.InsertSyncChangeRowStatement(db, e)));
        statements.AddRange(S6.Seed.Members().Select(e => D1Queries.InsertSpaceMemberStatement(db, e)));
        var results = await db.BatchAsync([.. statements]);

        // Generated key-guarded UPDATE: one row matches, an unknown key matches none.
        var stream = S6.Seed.Streams()[0];
        stream.NextSeq = 22;
        var hit = await D1Queries.UpdateSyncStreamStatement(db, stream).RunAsync();
        stream.Id = Guid.Parse("99999999-9999-9999-9999-999999999999");
        var miss = await D1Queries.UpdateSyncStreamStatement(db, stream).RunAsync();
        return "inserted statements=" + results.Count + "; update(existing) changedDb=" + hit.Meta.ChangedDb + " rowsWritten=" + hit.Meta.RowsWritten
            + "; update(unknown key) changedDb=" + miss.Meta.ChangedDb + " rowsWritten=" + miss.Meta.RowsWritten;
    }

    public static async Task<string> Queries(CfEnv env)
    {
        var db = env.GetD1("DB");
        var lines = new List<string>();
        var pull = (await D1Queries.PullChangesStatement(db, S6.Seed.Stream1, 5, 4).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncChangeRowD1);
        lines.Add("PullChanges=" + string.Join("|", pull.Select(r => r.Canonical())));
        var members = (await D1Queries.ActiveMembersStatement(db, S6.Seed.Space1).AllAsync()).DeserializeResults(D1JsonContext.Default.SpaceMemberD1);
        lines.Add("ActiveMembers=" + string.Join("|", members.Select(r => r.Canonical())));
        var kinds = (await D1Queries.CountByKindStatement(db, S6.Seed.Stream1).AllAsync()).DeserializeResults(D1JsonContext.Default.KindCountRow);
        lines.Add("CountByKind=" + string.Join("|", kinds.Select(r => r.Canonical())));
        return string.Join("\n", lines);
    }
}
