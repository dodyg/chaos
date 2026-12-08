using System.Text;
using System.Text.Json;
using Chaos.Server.Blobs;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Chaos.Server.Sync;

public sealed record PullPage(string Json);
public sealed class AccountUnavailableException() : InvalidOperationException("The account is gone.");

/// <summary>Stream-aware merge service. Protocol v1 remains account-only; v2 enforces sharing roles.</summary>
public sealed class SyncService(
    ChaosDbContext db,
    TimeProvider clock,
    IOptions<SyncOptions> options,
    SyncBroadcaster broadcaster,
    SyncKindCatalog kinds,
    SpaceMembershipCache memberships) : ISyncPush
{
    private readonly SyncPushEngine _engine = new(new EfSyncPushStore(db), new EfStreamNotifier(db, broadcaster), clock, options.Value, kinds, memberships);

    internal Task<(PushOutcome? Outcome, string? Refusal)> PushCoreAsync(Guid accountId, Guid deviceId, int clientSchema,
        int protocolVersion, Guid? agentId, Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct) =>
        _engine.PushCoreAsync(accountId, deviceId, clientSchema, protocolVersion, agentId, prepare, ct);

    internal static Task BindAttachmentAsync(ChaosDbContext db, Guid streamId, string attachmentId, SyncGroupState file, Guid custodian, CancellationToken ct) =>
        AttachmentBinding.BindAsync(new EfAttachmentStore(db), streamId, attachmentId, file, custodian, ct);

    internal static Task CopyBlobReferenceAsync(ChaosDbContext db, Guid sourceStream, Guid targetStream, string sha, CancellationToken ct) =>
        AttachmentBinding.CopyBlobReferenceAsync(new EfAttachmentStore(db), sourceStream, targetStream, sha, ct);

    Task<(PushOutcome? Outcome, string? Refusal)> ISyncPush.PushPreparedAsync(Guid accountId, Guid deviceId, int clientSchema, int protocolVersion,
        Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct) =>
        PushPreparedAsync(accountId, deviceId, clientSchema, protocolVersion, prepare, ct);

    public static IReadOnlyList<IncomingChange> ParsePush(ReadOnlyMemory<byte> body)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("changes", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("The push has no list of changes.");
        }

        var changes = new List<IncomingChange>();
        foreach (var element in array.EnumerateArray())
        {
            var id = element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty("changeId", out var idElement)
                && idElement.ValueKind == JsonValueKind.String
                    ? idElement.GetString() ?? string.Empty
                    : string.Empty;
            try
            {
                changes.Add(new IncomingChange(id, SyncJson.ParseChange(element), null));
            }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
            {
                changes.Add(new IncomingChange(id, null, SyncRejection.Invalid));
            }
        }

        return changes;
    }

    public Task<PushOutcome> PushAsync(Guid accountId, Guid deviceId, int clientSchema, IReadOnlyList<IncomingChange> incoming, CancellationToken ct) =>
        PushAsync(accountId, deviceId, clientSchema, SyncProtocol.Version1, incoming, ct);

    public async Task<PushOutcome> PushAsync(Guid accountId, Guid deviceId, int clientSchema, int protocolVersion,
        IReadOnlyList<IncomingChange> incoming, CancellationToken ct)
    {
        var result = await PushPreparedAsync(accountId, deviceId, clientSchema, protocolVersion, (_, _) =>
            Task.FromResult(new PreparedPush(incoming)), ct);
        return result.Outcome ?? throw new AccountUnavailableException();
    }

    internal Task<(PushOutcome? Outcome, string? Refusal)> PushPreparedAsync(Guid accountId, Guid deviceId, int clientSchema,
        Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct) =>
        PushPreparedAsync(accountId, deviceId, clientSchema, SyncProtocol.Version1, prepare, ct);

    internal Task<(PushOutcome? Outcome, string? Refusal)> PushPreparedAsync(Guid accountId, Guid deviceId, int clientSchema,
        int protocolVersion, Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct) =>
        PushCoreAsync(accountId, deviceId, clientSchema, protocolVersion, agentId: null, prepare, ct);

    /// <summary>
    /// An agent's writes (PLAN3 §5 decision 10, 12.3): the merge path of a device's push under the agent's identity. Its
    /// live agent memberships decide what it may write (<see cref="AgentPermissionAsync"/>), its ID is the actor, its
    /// counters apply (E8) and the groups it replaces are kept for revert (12.7). The service MCP endpoint (Q19) calls
    /// this once it has authenticated the agent; the identity seam is what the matrix tests exercise.
    /// </summary>
    internal async Task<PushOutcome> PushAsAgentAsync(Guid agentId, IReadOnlyList<IncomingChange> incoming, CancellationToken ct)
    {
        var result = await PushCoreAsync(Guid.Empty, Guid.Empty, LatestClientSchema, SyncProtocol.Version2, agentId,
            (_, _) => Task.FromResult(new PreparedPush(incoming)), ct);
        return result.Outcome ?? throw new AgentUnavailableException(result.Refusal);
    }

    /// <summary>Why the service could not act for an agent: gone, paused, or not a member of any live space.</summary>
    public sealed class AgentUnavailableException(string? reason) : InvalidOperationException($"The agent cannot act: {reason}.")
    {
        /// <summary>The refusal code: <see cref="AgentToolStatus.Paused"/>, or <see cref="SyncRejection.NotMember"/> for a removed agent.</summary>
        public string? Reason { get; } = reason;
    }

    private const int LatestClientSchema = 99;

    public Task<PullPage> PullAsync(Guid accountId, Guid streamId, int clientSchema, long after, int limit, CancellationToken ct) =>
        PullAsync(accountId, streamId, clientSchema, SyncProtocol.Version2, after, limit, ct);

    private async Task<PullPage> PullAsync(Guid accountId, Guid streamId, int clientSchema, int protocolVersion, long after, int limit,
        CancellationToken ct)
    {
        await EnsureReadableAsync(accountId, streamId, ct);
        limit = Math.Clamp(limit, 1, SyncProtocol.MaxPullChanges);
        var pruned = await db.SyncStreams.AsNoTracking().Where(s => s.Id == streamId)
            .Select(s => s.ChangesPrunedThroughSeq).FirstAsync(ct);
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
                var rows = await db.SyncChanges.AsNoTracking().Where(c => c.AccountId == streamId && c.Seq > after)
                    .OrderBy(c => c.Seq).Take(limit + 1).ToListAsync(ct);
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
        var nextSeq = await db.SyncStreams.AsNoTracking().Where(s => s.Id == streamId).Select(s => s.NextSeq).FirstAsync(ct);
        var query = db.SyncEntities.AsNoTracking()
            .Where(e => e.AccountId == streamId && e.Kind == kind && e.PurgedAt == null && e.MovedTo == null);
        if (!string.IsNullOrEmpty(after))
        {
            query = query.Where(e => e.EntityKey.CompareTo(after) > 0);
        }
        var rows = await query.OrderBy(e => e.EntityKey).Take(limit + 1).ToListAsync(ct);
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
        var rows = await db.SyncStreams.AsNoTracking().Where(s => ids.Contains(s.Id) && s.DeletedAt == null)
            .Select(s => new { s.Id, s.Kind, s.SpaceId, s.NextSeq, s.ChangesPrunedThroughSeq })
            .ToListAsync(ct);
        return rows.Select(row => new SyncStreamDto(row.Id, row.Kind, row.SpaceId,
            row.Id == accountId ? null : membership.Roles[row.Id], row.NextSeq - 1, row.ChangesPrunedThroughSeq)).ToList();
    }

    public async Task<long> PruneAsync(CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow() - options.Value.ChangeLogHorizon;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH gone AS (
                DELETE FROM "SyncChanges" WHERE "CreatedAt" < {cutoff} RETURNING "StreamId", "Seq"
            ), top AS (
                SELECT "StreamId", max("Seq") AS "Seq" FROM gone GROUP BY "StreamId"
            )
            UPDATE "SyncStreams" SET "ChangesPrunedThroughSeq" = GREATEST("ChangesPrunedThroughSeq", top."Seq")
            FROM top WHERE "SyncStreams"."Id" = top."StreamId"
            """, ct);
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
