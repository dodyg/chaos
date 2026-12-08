using System.Text;
using System.Text.Json;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Sync;

/// <summary>Reads of the change log: pull pages, snapshot pages, the account's streams, and pruning old changes.</summary>
public sealed class SyncReadService(ISyncReadStore db, TimeProvider clock, SyncOptions options, SyncKindCatalog kinds, SpaceMembershipCache memberships)
{
    public Task<PullPage> PullAsync(Guid accountId, Guid streamId, int clientSchema, long after, int limit, CancellationToken ct) =>
        PullAsync(accountId, streamId, clientSchema, SyncProtocol.Version2, after, limit, ct);

    private async Task<PullPage> PullAsync(Guid accountId, Guid streamId, int clientSchema, int protocolVersion, long after, int limit,
        CancellationToken ct)
    {
        await EnsureReadableAsync(accountId, streamId, ct);
        limit = Math.Clamp(limit, 1, SyncProtocol.MaxPullChanges);
        var pruned = await db.PrunedThroughAsync(streamId, ct);
        using var bytes = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(bytes))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("changes");
            writer.WriteStartArray();
            long next = after;
            var snapshotRequired = after < pruned;
            var more = false;
            if (!snapshotRequired)
            {
                var rows = await db.ChangesAfterAsync(streamId, after, limit + 1, ct);
                more = rows.Count > limit;
                foreach (var row in rows.Take(limit))
                {
                    next = row.Seq;
                    WriteRow(writer, row, clientSchema, protocolVersion);
                }
            }
            writer.WriteEndArray();
            writer.WriteNumber("next", next);
            writer.WriteBoolean("more", more);
            writer.WriteBoolean("snapshotRequired", snapshotRequired);
            writer.WriteEndObject();
        }
        return new PullPage(Encoding.UTF8.GetString(bytes.ToArray()));
    }

    /// <summary>The protocol 1 pull: the account stream only, with <c>moved</c> rows shown as purges (see <see cref="WriteRow"/>).</summary>
    public Task<PullPage> PullAsync(Guid accountId, int clientSchema, long after, int limit, CancellationToken ct) =>
        PullAsync(accountId, accountId, clientSchema, SyncProtocol.Version1, after, limit, ct);

    public async Task<PullPage?> SnapshotAsync(Guid accountId, Guid streamId, int clientSchema, string kind, string? after,
        int limit, CancellationToken ct)
    {
        await EnsureReadableAsync(accountId, streamId, ct);
        if (kinds.Find(kind) is null)
        {
            return null;
        }

        limit = Math.Clamp(limit, 1, SyncProtocol.MaxPullChanges);
        var nextSeq = await db.NextSeqAsync(streamId, ct);
        var rows = await db.SnapshotRowsAsync(streamId, kind, after, limit + 1, ct);
        var more = rows.Count > limit;
        using var bytes = new MemoryStream();
        await using (var writer = new Utf8JsonWriter(bytes))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("changes");
            writer.WriteStartArray();
            string? last = null;
            foreach (var row in rows.Take(limit))
            {
                last = row.EntityKey;
                var groups = KnownGroups(kind, SyncJson.ReadGroups(row.Groups), clientSchema);
                if (groups.Count > 0)
                {
                    SyncJson.WriteChange(writer, $"snapshot:{kind}:{row.EntityKey}:{row.LastSeq}",
                        kind, row.EntityKey, SyncOp.Upsert, groups, row.LastSeq);
                }
            }
            writer.WriteEndArray();
            writer.WriteStringOrNull("next", last);
            writer.WriteBoolean("more", more);
            writer.WriteNumber("cursor", nextSeq - 1);
            writer.WriteEndObject();
        }
        return new PullPage(Encoding.UTF8.GetString(bytes.ToArray()));
    }

    public Task<PullPage?> SnapshotAsync(Guid accountId, int clientSchema, string kind, string? after, int limit, CancellationToken ct) =>
        SnapshotAsync(accountId, accountId, clientSchema, kind, after, limit, ct);

    private async Task EnsureReadableAsync(Guid accountId, Guid streamId, CancellationToken ct)
    {
        if (streamId == accountId)
        {
            return;
        }
        var membership = await memberships.GetAsync(db, accountId, ct);
        if (!membership.Roles.ContainsKey(streamId))
        {
            throw new UnauthorizedAccessException("The account cannot read this stream.");
        }
    }

    /// <remarks>
    /// A protocol 1 client predates sharing and cannot parse <c>moved</c>. It gets a purge with the same change ID instead,
    /// so the moved work leaves that desktop and it stays personal-only; editing the work later is refused with
    /// <c>schema-too-old</c>, which it shows as "Update Chaos" (PLAN3 Q4, option C in docs/decisions.md).
    /// </remarks>
    private void WriteRow(Utf8JsonWriter writer, SyncChangeRow row, int clientSchema, int protocolVersion = SyncProtocol.Version2)
    {
        if (row.Op == "moved" && protocolVersion == SyncProtocol.Version1)
        {
            SyncJson.WriteChange(writer, row.ChangeId.ToString("D"), row.Kind, row.EntityKey, SyncOp.Purge,
                new Dictionary<string, SyncGroupState>(), row.Seq);
            return;
        }

        if (row.Op == "moved")
        {
            writer.WriteStartObject();
            writer.WriteString("changeId", row.ChangeId.ToString("D"));
            writer.WriteString("kind", row.Kind);
            writer.WriteString("key", row.EntityKey);
            writer.WriteString("op", "moved");
            writer.WriteNumber("seq", row.Seq);
            using var moved = JsonDocument.Parse(row.Groups);
            writer.WriteString("to", moved.RootElement.GetProperty("to").GetGuid());
            writer.WriteEndObject();
            return;
        }

        var op = row.Op == "purge" ? SyncOp.Purge : SyncOp.Upsert;
        var groups = op == SyncOp.Purge ? new Dictionary<string, SyncGroupState>()
            : KnownGroups(row.Kind, SyncJson.ReadGroups(row.Groups), clientSchema);
        if (op == SyncOp.Upsert && groups.Count == 0)
        {
            return;
        }
        SyncJson.WriteChange(writer, row.ChangeId.ToString("D"), row.Kind, row.EntityKey, op, groups, row.Seq,
            protocolVersion == SyncProtocol.Version2 ? row.ActorId : null);
    }

    private Dictionary<string, SyncGroupState> KnownGroups(string kind, Dictionary<string, SyncGroupState> groups, int clientSchema)
    {
        var info = kinds.Find(kind);
        return info is null ? [] : groups
            .Where(pair => info.Group(pair.Key) is { } group && group.Since <= clientSchema)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
    }

    public async Task<IReadOnlyList<SyncStreamDto>> StreamsAsync(Guid accountId, CancellationToken ct)
    {
        var membership = await memberships.GetAsync(db, accountId, ct);
        var ids = membership.Roles.Keys.Append(accountId).ToArray();
        var rows = await db.LiveStreamsAsync(ids, ct);
        return rows.Select(row => new SyncStreamDto(row.Id, row.Kind, row.SpaceId,
            row.Id == accountId ? null : membership.Roles[row.Id], row.NextSeq - 1, row.ChangesPrunedThroughSeq)).ToList();
    }

    public async Task<long> PruneAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow() - options.ChangeLogHorizon;
        return await db.PruneChangesAsync(cutoff, ct);
    }
}

file static class Utf8JsonWriterExtensions
{
    public static void WriteStringOrNull(this Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }
}
