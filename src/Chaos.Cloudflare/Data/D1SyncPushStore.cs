using System.Text;
using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Data;

/// <summary>The push could not commit because other pushes kept moving the same streams.</summary>
internal sealed class PushBusyException() : InvalidOperationException("The stream is busy. Try again.");

/// <summary>Tells devices that a stream's head moved. The event stream is not built yet (CF9), so there is nobody to tell.</summary>
internal sealed class NoStreamNotifier : IStreamNotifier
{
    public Task NotifyAsync(Guid streamId, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// <see cref="ISyncPushStore"/> on D1 (CLOUDFLARE.md 3.4). D1 has no interactive transaction, so a push reads committed state,
/// keeps its writes in memory, and commits them as one batch that includes a guarded update of every stream it advanced. When a
/// guard fails the batch changes nothing and the push runs again from fresh reads, a few times, then answers busy.
/// </summary>
internal sealed class D1SyncPushStore(CfD1Database db) : ISyncPushStore
{
    private const int Attempts = 8;

    public async Task<T> RunAsync<T>(Func<ISyncPushSession, Task<T>> work, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var session = new D1SyncPushSession(db);
            try
            {
                return await work(session);
            }
            catch (D1CommitConflictException) when (attempt < Attempts)
            {
                // Another push committed first; try again from what it left. (No timer here: Task.Delay costs seconds of wall time on Workers.
                // Pushes of one account are ordered by their Durable Object, so this is for pushes of different accounts to one shared stream.)
                await Task.Yield();
            }
            catch (D1CommitConflictException)
            {
                throw new PushBusyException();
            }
        }
    }
}

internal sealed class D1CommitConflictException(Exception inner) : Exception("A guarded write found another push first.", inner);

internal sealed class D1SyncPushSession(CfD1Database db) : ISyncPushSession
{
    private readonly D1WebReadStore _read = new(db);
    private readonly Dictionary<(Guid, string, string), TrackedEntity> _entities = [];
    private readonly Dictionary<Guid, StreamTrack> _streams = [];
    private readonly List<SyncChangeRow> _changes = [];
    private (AgentRow Agent, string Signature)? _agent;
    private readonly Dictionary<(Guid, string), AttachmentBlobBinding?> _bindings = [];
    private readonly List<AttachmentBlobBinding> _removedBindings = [];
    private readonly List<AttachmentBlobBinding> _addedBindings = [];
    private readonly List<BlobRow> _addedBlobs = [];
    private bool _cleanCalendar;
    private Guid _cleanCalendarAccount;

    /// <summary>A stream this unit read (or added): where its head started, and the other fields it may change (a space is deleted and restored).</summary>
    private sealed class StreamTrack(SyncStream stream, bool added)
    {
        public SyncStream Stream { get; } = stream;
        public bool Added { get; } = added;
        public long Expected { get; } = stream.NextSeq;
        private string Signature { get; } = Sign(stream);
        public bool OtherFieldsChanged => Sign(Stream) != Signature;

        private static string Sign(SyncStream s) => $"{s.DeletedAt?.UtcTicks}|{s.PurgeAfter?.UtcTicks}|{s.ChangesPrunedThroughSeq}";
    }

    private sealed class TrackedEntity(SyncEntityRow row, bool added)
    {
        public SyncEntityRow Row { get; } = row;
        public bool Added { get; } = added;
        public string Signature { get; } = Sign(row);

        public bool Changed => Added || Sign(Row) != Signature;

        public static string Sign(SyncEntityRow row) => $"{row.Groups}|{row.LastSeq}|{row.MovedTo}|{row.PurgedAt?.UtcTicks}|{row.UpdatedAt.UtcTicks}";
    }

    // ---- Prefetch. A push of 500 changes would otherwise read a few rows per change, one D1 round trip each (tens of milliseconds on a
    // deployed database, so more than the client waits). PrefetchAsync loads what the changes touch together, in one batch. Everything it
    // loads is committed state: the unit writes nothing until its final batch, so a read answered from here is the read D1 would give.
    private Guid[]? _prefetchedStreams;
    private readonly HashSet<(string Kind, string Key)> _prefetchedKeys = [];
    private readonly Dictionary<(string Kind, string Key), List<Guid>> _committedLive = [];
    private readonly Dictionary<(string Kind, string Key), List<Guid>> _holders = [];
    private readonly Dictionary<(Guid Stream, string Kind, string Key), string> _committedGroups = [];
    private HashSet<Guid>? _alreadyLogged;
    private readonly HashSet<(string Kind, string Key)> _prefetchedKeysLive = [];
    private readonly Dictionary<string, object?> _memo = [];

    private static string PairsJson(IEnumerable<(string Kind, string Key)> pairs)
    {
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var (kind, key) in pairs)
            {
                writer.WriteStartArray();
                writer.WriteStringValue(kind);
                writer.WriteStringValue(key);
                writer.WriteEndArray();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private bool Prefetched(Guid[] streams) => _prefetchedStreams is { } loaded && streams.All(loaded.Contains);

    public async Task PrefetchAsync(Guid[] streams, IReadOnlyList<(string Kind, string Key)> entities, IReadOnlyList<Guid> changeIds, CancellationToken ct)
    {
        if (entities.Count == 0)
        {
            return;
        }

        var streamsJson = Json(streams);
        var pairs = PairsJson(entities);
        var results = await db.BatchAsync([
            D1Queries.PrefetchEntitiesStatement(db, streamsJson, pairs),
            D1Queries.PrefetchSpaceHoldersStatement(db, pairs),
            D1Queries.PrefetchLoggedChangesStatement(db, streamsJson, Json(changeIds)),
        ]);
        foreach (var row in results[0].DeserializeResults(D1JsonContext.Default.SyncEntityRowD1).Select(D1WebReadStore.ToRow))
        {
            Track(row);
            if (IsLive(row))
            {
                Holders(_committedLive, (row.Kind, row.EntityKey)).Add(row.AccountId);
                _committedGroups[(row.AccountId, row.Kind, row.EntityKey)] = row.Groups;
            }
        }

        foreach (var holder in results[1].DeserializeResults(D1JsonContext.Default.HolderRow))
        {
            Holders(_holders, (holder.Kind, holder.EntityKey)).Add(Guid.Parse(holder.Id));
        }

        _alreadyLogged = [.. results[2].DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];
        _prefetchedKeys.UnionWith(entities);
        _prefetchedStreams = streams;
    }

    private static List<Guid> Holders(Dictionary<(string Kind, string Key), List<Guid>> map, (string Kind, string Key) key) =>
        map.TryGetValue(key, out var list) ? list : map[key] = [];

    /// <summary>One read of committed state, asked once per push.</summary>
    private async Task<T> Memo<T>(string key, Func<Task<T>> read)
    {
        if (_memo.TryGetValue(key, out var known))
        {
            return (T)known!;
        }

        var value = await read();
        _memo[key] = value;
        return value;
    }

    private static string Json(IEnumerable<Guid> ids) => JsonSerializer.Serialize(ids.Select(id => id.ToString("D")).ToArray(), WorkerJsonContext.Default.StringArray);

    private static bool IsLive(SyncEntityRow row) => row.PurgedAt is null && row.MovedTo is null;

    /// <summary>The tracked copy of a committed row (the same object every time), or the row itself when it is new to this unit.</summary>
    internal SyncEntityRow Track(SyncEntityRow committed)
    {
        var key = (committed.AccountId, committed.Kind, committed.EntityKey);
        if (_entities.TryGetValue(key, out var known))
        {
            return known.Row;
        }

        _entities[key] = new TrackedEntity(committed, added: false);
        return committed;
    }

    private static async Task<List<SyncEntityRow>> Rows(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.SyncEntityRowD1).Select(D1WebReadStore.ToRow)];

    private static async Task<bool> Flag(CfD1PreparedStatement statement) =>
        (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.FlagRow) is { Count: > 0 } rows && rows[0].Value != 0;

    private static async Task<List<Guid>> IdList(CfD1PreparedStatement statement) =>
        [.. (await statement.AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow).Select(row => Guid.Parse(row.Id))];

    // ---- ISyncStreamStore

    public async Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct)
    {
        if (_entities.TryGetValue((stream, kind, key), out var known))
        {
            return known.Row;
        }

        if (_prefetchedStreams is { } loaded && loaded.Contains(stream) && _prefetchedKeys.Contains((kind, key)))
        {
            return null;
        }

        return (await Rows(D1Queries.FindEntityStatement(db, stream, kind, key))).FirstOrDefault() is { } row ? Track(row) : null;
    }

    public async Task<SyncStream> StreamAsync(Guid id, CancellationToken ct)
    {
        if (_streams.TryGetValue(id, out var known))
        {
            return known.Stream;
        }

        var row = (await D1Queries.FindStreamStatement(db, id).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncStreamD1).Single();
        return TrackStream(D1SyncReadStore.ToStream(row));
    }

    /// <summary>The tracked copy of a committed stream (the same object every time).</summary>
    internal SyncStream TrackStream(SyncStream committed)
    {
        if (_streams.TryGetValue(committed.Id, out var known))
        {
            return known.Stream;
        }

        _streams[committed.Id] = new StreamTrack(committed, added: false);
        return committed;
    }

    /// <summary>A stream this unit creates: inserted first at commit, with whatever head the unit leaves it at.</summary>
    internal void AddStream(SyncStream stream) => _streams[stream.Id] = new StreamTrack(stream, added: true);

    public void AddEntity(SyncEntityRow row) => _entities[(row.AccountId, row.Kind, row.EntityKey)] = new TrackedEntity(row, added: true);

    public void AddChange(SyncChangeRow row) => _changes.Add(row);

    /// <summary>Committed live rows, the way this unit has changed them: its own copies replace them, and rows it added are included.</summary>
    private async Task<List<SyncEntityRow>> Overlay(List<SyncEntityRow> committed, Guid stream, string kind, Func<SyncEntityRow, bool>? extra)
    {
        var result = new List<SyncEntityRow>();
        foreach (var row in committed)
        {
            var current = Track(row);
            if (IsLive(current) && (extra is null || extra(current)))
            {
                result.Add(current);
            }
        }

        foreach (var tracked in _entities.Values.Where(t => t.Added && t.Row.AccountId == stream && t.Row.Kind == kind && IsLive(t.Row) && (extra is null || extra(t.Row))))
        {
            if (!result.Contains(tracked.Row))
            {
                result.Add(tracked.Row);
            }
        }

        await Task.CompletedTask;
        return result;
    }

    public async Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) =>
        await Overlay(await Rows(keySuffix is null ? D1Queries.LiveEntitiesStatement(db, stream, kind) : D1Queries.LiveEntitiesBySuffixStatement(db, stream, kind, keySuffix)), stream, kind,
            keySuffix is null ? null : row => row.EntityKey.EndsWith(keySuffix, StringComparison.Ordinal));

    public async Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => await Flag(D1Queries.DeviceBelongsToStatement(db, deviceId, accountId));

    public async Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        await Memo($"editor|{spaceId}|{memberId}", () => Flag(D1Queries.IsLiveEditorStatement(db, spaceId, memberId)));

    // ---- IMembershipStore

    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) => _read.MembershipVersionAsync(accountId, ct);

    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) => _read.MemberRolesAsync(accountId, ct);

    // ---- IAttachmentStore

    public async Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct)
    {
        if (_addedBindings.FirstOrDefault(b => b.StreamId == stream && b.AttachmentId == attachmentId) is { } added)
        {
            return added;
        }

        if (_removedBindings.Any(b => b.StreamId == stream && b.AttachmentId == attachmentId))
        {
            return null;
        }

        var rows = (await D1Queries.FindAttachmentBindingStatement(db, stream, attachmentId).AllAsync()).DeserializeResults(D1JsonContext.Default.AttachmentBlobBindingD1);
        return rows.Count == 0 ? null : new AttachmentBlobBinding
        {
            StreamId = Guid.Parse(rows[0].StreamId), AttachmentId = rows[0].AttachmentId, Sha256 = rows[0].Sha256, CustodianAccountId = Guid.Parse(rows[0].CustodianAccountId),
        };
    }

    public void RemoveBinding(AttachmentBlobBinding binding)
    {
        if (!_addedBindings.Remove(binding))
        {
            _removedBindings.Add(binding);
        }
    }

    public void AddBinding(AttachmentBlobBinding binding) => _addedBindings.Add(binding);

    public async Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct)
    {
        if (_addedBlobs.FirstOrDefault(b => b.StreamId == stream && b.Sha256 == sha256) is { } added)
        {
            return added;
        }

        var rows = (await D1Queries.FindBlobRowStatement(db, stream, sha256).AllAsync()).DeserializeResults(D1JsonContext.Default.BlobRowD1);
        return rows.Count == 0 ? null : D1BlobConvert.ToBlob(rows[0]);
    }

    public void AddBlob(BlobRow blob) => _addedBlobs.Add(blob);

    // ---- ISyncPushSession

    public async Task<AgentRow?> LockAgentAsync(Guid agentId, CancellationToken ct)
    {
        var rows = (await D1Queries.FindAgentByIdStatement(db, agentId).AllAsync()).DeserializeResults(D1JsonContext.Default.AgentRowD1);
        if (rows.Count == 0)
        {
            return null;
        }

        var row = rows[0];
        var agent = new AgentRow
        {
            Id = Guid.Parse(row.Id), OwnerAccountId = Guid.Parse(row.OwnerAccountId), Name = row.Name, CreatedAt = D1Convert.At(row.CreatedAt), PausedAt = D1Convert.At(row.PausedAt),
            RemovedAt = D1Convert.At(row.RemovedAt), ClientId = row.ClientId, RateWindowStart = D1Convert.At(row.RateWindowStart), AddsInWindow = (int)row.AddsInWindow, ClaimsInWindow = (int)row.ClaimsInWindow,
        };
        _agent = (agent, AgentSignature(agent));
        return agent;
    }

    private static string AgentSignature(AgentRow agent) => $"{agent.RateWindowStart?.UtcTicks}|{agent.AddsInWindow}|{agent.ClaimsInWindow}";

    // The account is read, not locked: nothing in a push changes it, and a deletion that races a push ends in a guarded batch like any other.
    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => new D1AccountStore(db).FindLiveAsync(accountId, ct);

    public async Task<Guid[]> AgentSpacesAsync(Guid agentId, CancellationToken ct) => [.. await IdList(D1Queries.AgentSpaceIdsStatement(db, agentId))];

    public async Task<Dictionary<Guid, SyncStream>> LockStreamsAsync(Guid[] ids, CancellationToken ct)
    {
        var result = new Dictionary<Guid, SyncStream>();
        foreach (var row in (await D1Queries.StreamsInStatement(db, Json(ids)).AllAsync()).DeserializeResults(D1JsonContext.Default.SyncStreamD1))
        {
            result[Guid.Parse(row.Id)] = TrackStream(D1SyncReadStore.ToStream(row));
        }

        return result;
    }

    public async Task<Guid?> LoggedStreamAsync(Guid[] streams, Guid changeId, CancellationToken ct)
    {
        // A change ID the prefetch did not find in the log is not there: only the unit's own staged changes can hold it.
        var known = _alreadyLogged is { } logged && Prefetched(streams) && !logged.Contains(changeId)
            ? null
            : (await IdList(D1Queries.LoggedStreamStatement(db, Json(streams), changeId))) is { Count: > 0 } found ? found[0] : (Guid?)null;
        return known ?? _changes.FirstOrDefault(c => c.ChangeId == changeId && streams.Contains(c.AccountId))?.AccountId;
    }

    public async Task<bool> ChangeLoggedAsync(Guid stream, Guid changeId, CancellationToken ct) =>
        _changes.Any(c => c.AccountId == stream && c.ChangeId == changeId)
        || (_alreadyLogged is { } logged && _prefetchedStreams!.Contains(stream) && !logged.Contains(changeId) ? false : await Flag(D1Queries.ChangeLoggedStatement(db, stream, changeId)));

    public async Task<List<Guid>> EntityStreamsAsync(Guid[] readable, string kind, string key, CancellationToken ct)
    {
        if (Prefetched(readable) && !_prefetchedKeys.Contains((kind, key)) && !_prefetchedKeysLive.Contains((kind, key)))
        {
            // A key the changes did not name (a parent, say): read it once for every readable stream, and answer later asks from that.
            var rows = await IdList(D1Queries.EntityStreamsOfStatement(db, Json(_prefetchedStreams!), kind, key));
            Holders(_committedLive, (kind, key)).AddRange(rows);
            _prefetchedKeysLive.Add((kind, key));
        }

        var found = Prefetched(readable) && (_prefetchedKeys.Contains((kind, key)) || _prefetchedKeysLive.Contains((kind, key)))
            ? [.. (_committedLive.TryGetValue((kind, key), out var live) ? live : []).Where(readable.Contains).Distinct()]
            : await IdList(D1Queries.EntityStreamsOfStatement(db, Json(readable), kind, key));
        // The unit's own view wins over the committed one: a row it purged or moved is gone, a row it added is there.
        found.RemoveAll(stream => _entities.TryGetValue((stream, kind, key), out var tracked) && !IsLive(tracked.Row));
        found.AddRange(_entities.Values.Where(t => t.Added && t.Row.Kind == kind && t.Row.EntityKey == key && readable.Contains(t.Row.AccountId) && IsLive(t.Row)).Select(t => t.Row.AccountId));
        return [.. found.Distinct()];
    }

    public async Task<List<Guid>> SpaceStreamsHoldingAsync(string kind, string key, CancellationToken ct) =>
        _prefetchedStreams is not null && _prefetchedKeys.Contains((kind, key))
            ? [.. _holders.TryGetValue((kind, key), out var held) ? held : []]
            : await IdList(D1Queries.SpaceStreamsHoldingStatement(db, kind, key));

    public async Task<bool> SpaceStreamLiveAsync(Guid spaceId, CancellationToken ct) =>
        await Memo($"spacelive|{spaceId}", () => Flag(D1Queries.SpaceStreamLiveStatement(db, spaceId)));

    public async Task<bool> IsLiveRecipientAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        await Memo($"recipient|{spaceId}|{memberId}", () => Flag(D1Queries.IsLiveRecipientStatement(db, spaceId, memberId)));

    public async Task<bool> IsLiveAgentAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        await Memo($"agent|{spaceId}|{memberId}", () => Flag(D1Queries.IsLiveAgentStatement(db, spaceId, memberId)));

    public async Task<string?> AllowedContainersAsync(Guid spaceId, Guid agentId, CancellationToken ct) =>
        (await D1Queries.AllowedContainersOfStatement(db, spaceId, agentId).AllAsync()).DeserializeResults(D1JsonContext.Default.TextRow) is { Count: > 0 } rows ? rows[0].Value : null;

    // The committed row, not this unit's changes to it (the contract of the PostgreSQL adapter, which reads without tracking).
    public async Task<string?> StoredGroupsAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        _prefetchedStreams is { } loaded && loaded.Contains(stream) && _prefetchedKeys.Contains((kind, key))
            ? _committedGroups.GetValueOrDefault((stream, kind, key))
            : await Memo($"groups|{stream}|{kind}|{key}", async () =>
                (await D1Queries.StoredGroupsOfStatement(db, stream, kind, key).AllAsync()).DeserializeResults(D1JsonContext.Default.TextRow) is { Count: > 0 } rows ? rows[0].Value : null);

    public async Task<List<string>> LiveGroupsAsync(Guid stream, string kind, CancellationToken ct) =>
        [.. (await D1Queries.LiveGroupsOfKindStatement(db, stream, kind).AllAsync()).DeserializeResults(D1JsonContext.Default.TextRow).Select(row => row.Value ?? "{}")];

    public async Task<List<SyncEntityRow>> OccurrenceRowsAsync(Guid stream, string seriesId, CancellationToken ct) =>
        await Overlay(await _read.OccurrencesInSeriesAsync(stream, seriesId, ct), stream, "recurrence_occurrence",
            row => (SeriesOf(row)) == seriesId);

    private static string? SeriesOf(SyncEntityRow row)
    {
        using var document = JsonDocument.Parse(row.Groups);
        return document.RootElement.TryGetProperty("create", out var create) && create.TryGetProperty("values", out var values) && values.TryGetProperty("SeriesId", out var id)
            && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
    }

    // Writes are staged until the commit, which sends them all at once.
    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    public Task CleanCalendarCacheAsync(Guid accountId, CancellationToken ct)
    {
        _cleanCalendar = true;
        _cleanCalendarAccount = accountId;
        return Task.CompletedTask;
    }

    public async Task CommitAsync(CancellationToken ct)
    {
        var statements = new List<CfD1PreparedStatement>();
        AddStreamStatements(statements);
        AddRowStatements(statements);
        await Commit(db, statements);
    }

    /// <summary>The streams' statements: new ones inserted, moved heads guarded, other changed fields written.</summary>
    internal void AddStreamStatements(List<CfD1PreparedStatement> statements)
    {
        foreach (var (id, track) in _streams.OrderBy(pair => pair.Key))
        {
            if (track.Added)
            {
                statements.Add(D1Queries.InsertSyncStreamStatement(db, track.Stream));
                continue;
            }

            if (track.Stream.NextSeq != track.Expected)
            {
                statements.Add(D1Queries.AdvanceStreamSeqStatement(db, track.Stream.NextSeq, id, track.Expected));
            }

            if (track.OtherFieldsChanged)
            {
                statements.Add(D1Queries.UpdateSyncStreamStatement(db, track.Stream));
            }
        }
    }

    /// <summary>Everything else this unit staged (rows, changes, agent counters, bindings, blobs), after the streams.</summary>
    internal void AddRowStatements(List<CfD1PreparedStatement> statements)
    {
        foreach (var tracked in _entities.Values.Where(t => t.Changed))
        {
            statements.Add(tracked.Added ? D1Queries.InsertSyncEntityRowStatement(db, tracked.Row) : D1Queries.UpdateSyncEntityRowStatement(db, tracked.Row));
        }

        statements.AddRange(_changes.Select(change => D1Queries.InsertSyncChangeRowStatement(db, change)));
        if (_agent is { } agent && AgentSignature(agent.Agent) != agent.Signature)
        {
            statements.Add(D1Queries.UpdateAgentRowStatement(db, agent.Agent));
        }

        statements.AddRange(_removedBindings.Select(binding => D1Queries.DeleteAttachmentBlobBindingStatement(db, binding)));
        statements.AddRange(_addedBindings.Select(binding => D1Queries.InsertAttachmentBlobBindingStatement(db, binding)));
        statements.AddRange(_addedBlobs.Select(blob => D1Queries.InsertBlobRowStatement(db, blob)));
        if (_cleanCalendar)
        {
            statements.Add(D1Queries.CleanCalendarCacheStatement(db, _cleanCalendarAccount));
        }
    }

    internal static async Task Commit(CfD1Database db, List<CfD1PreparedStatement> statements)
    {
        if (statements.Count == 0)
        {
            return;
        }

        try
        {
            await db.BatchAsync([.. statements]);
        }
        catch (Exception error) when (error.Message.Contains("constraint", StringComparison.OrdinalIgnoreCase))
        {
            // The seq guard, or a row another push inserted first.
            throw new D1CommitConflictException(error);
        }
    }
}

internal static class D1BlobConvert
{
    public static BlobRow ToBlob(BlobRowD1 row) => new()
    {
        StreamId = Guid.Parse(row.StreamId), AccountId = Guid.Parse(row.AccountId), ObjectId = Guid.Parse(row.ObjectId), Sha256 = row.Sha256, ByteSize = row.ByteSize,
        State = row.State, Detail = row.Detail, StorageKey = row.StorageKey, WrappedKey = [.. row.WrappedKey.Select(b => (byte)b)],
        CreatedAt = D1Convert.At(row.CreatedAt), UnreferencedSince = D1Convert.At(row.UnreferencedSince),
    };
}
