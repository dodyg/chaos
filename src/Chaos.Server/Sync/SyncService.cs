using System.Text;
using System.Text.Json;
using Chaos.Server.Blobs;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Chaos.Server.Sync;

public sealed class AccountUnavailableException() : InvalidOperationException("The account is gone.");

/// <summary>Stream-aware merge service. Protocol v1 remains account-only; v2 enforces sharing roles.</summary>
public sealed class SyncService(
    ChaosDbContext db,
    TimeProvider clock,
    IOptions<SyncOptions> options,
    SyncBroadcaster broadcaster,
    SyncKindCatalog kinds,
    SpaceMembershipCache memberships) : ISyncPush, IAgentPush
{
    private readonly SyncPushEngine _engine = new(new EfSyncPushStore(db), new EfStreamNotifier(db, broadcaster), clock, options.Value, kinds, memberships);

    internal Task<(PushOutcome? Outcome, string? Refusal)> PushCoreAsync(Guid accountId, Guid deviceId, int clientSchema,
        int protocolVersion, Guid? agentId, Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct) =>
        _engine.PushCoreAsync(accountId, deviceId, clientSchema, protocolVersion, agentId, prepare, ct);

    internal static bool AllowsOwnerWrite(short role) => SyncPushEngine.AllowsOwnerWrite(role);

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

    Task<(PushOutcome? Outcome, string? Refusal)> IAgentPush.PushAsAgentAsync(Guid agentId, IReadOnlyList<IncomingChange> incoming, CancellationToken ct) =>
        PushCoreAsync(Guid.Empty, Guid.Empty, LatestClientSchema, SyncProtocol.Version2, agentId,
            (_, _) => Task.FromResult(new PreparedPush(incoming)), ct);

    /// <summary>Why the service could not act for an agent: gone, paused, or not a member of any live space.</summary>
    public sealed class AgentUnavailableException(string? reason) : InvalidOperationException($"The agent cannot act: {reason}.")
    {
        /// <summary>The refusal code: <see cref="AgentToolStatus.Paused"/>, or <see cref="SyncRejection.NotMember"/> for a removed agent.</summary>
        public string? Reason { get; } = reason;
    }

    private const int LatestClientSchema = 99;

    private SyncReadService Reads => _reads ??= new SyncReadService(new EfSyncReadStore(db), clock, options.Value, kinds, memberships);
    private SyncReadService? _reads;

    public Task<PullPage> PullAsync(Guid accountId, Guid streamId, int clientSchema, long after, int limit, CancellationToken ct) =>
        Reads.PullAsync(accountId, streamId, clientSchema, after, limit, ct);

    /// <summary>The protocol 1 pull: the account stream only, with <c>moved</c> rows shown as purges.</summary>
    public Task<PullPage> PullAsync(Guid accountId, int clientSchema, long after, int limit, CancellationToken ct) =>
        Reads.PullAsync(accountId, clientSchema, after, limit, ct);

    public Task<PullPage?> SnapshotAsync(Guid accountId, Guid streamId, int clientSchema, string kind, string? after, int limit, CancellationToken ct) =>
        Reads.SnapshotAsync(accountId, streamId, clientSchema, kind, after, limit, ct);

    public Task<PullPage?> SnapshotAsync(Guid accountId, int clientSchema, string kind, string? after, int limit, CancellationToken ct) =>
        Reads.SnapshotAsync(accountId, clientSchema, kind, after, limit, ct);

    public Task<IReadOnlyList<SyncStreamDto>> StreamsAsync(Guid accountId, CancellationToken ct) => Reads.StreamsAsync(accountId, ct);

    public Task<long> PruneAsync(CancellationToken ct) => Reads.PruneAsync(ct);
}
