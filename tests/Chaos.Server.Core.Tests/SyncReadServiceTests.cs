using System.Text.Json;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

internal sealed class FakeSyncReadStore : ISyncReadStore
{
    public List<SyncStream> Streams { get; } = [];
    public List<SyncChangeRow> Changes { get; } = [];
    public List<SyncEntityRow> Entities { get; } = [];
    public Dictionary<Guid, short> Roles { get; } = [];
    public DateTimeOffset? PrunedBefore { get; private set; }

    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) => Task.FromResult<long?>(1);
    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) => Task.FromResult<IReadOnlyDictionary<Guid, short>>(Roles);
    public Task<long> PrunedThroughAsync(Guid stream, CancellationToken ct) => Task.FromResult(Streams.Single(s => s.Id == stream).ChangesPrunedThroughSeq);
    public Task<List<SyncChangeRow>> ChangesAfterAsync(Guid stream, long after, int take, CancellationToken ct) =>
        Task.FromResult(Changes.Where(c => c.AccountId == stream && c.Seq > after).OrderBy(c => c.Seq).Take(take).ToList());
    public Task<long> NextSeqAsync(Guid stream, CancellationToken ct) => Task.FromResult(Streams.Single(s => s.Id == stream).NextSeq);
    public Task<List<SyncEntityRow>> SnapshotRowsAsync(Guid stream, string kind, string? afterKey, int take, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt is null && e.MovedTo is null
            && (string.IsNullOrEmpty(afterKey) || string.CompareOrdinal(e.EntityKey, afterKey) > 0)).OrderBy(e => e.EntityKey, StringComparer.Ordinal).Take(take).ToList());
    public Task<List<SyncStream>> LiveStreamsAsync(Guid[] ids, CancellationToken ct) => Task.FromResult(Streams.Where(s => ids.Contains(s.Id) && s.DeletedAt is null).ToList());
    public Task<long> PruneChangesAsync(DateTimeOffset cutoff, CancellationToken ct)
    {
        PrunedBefore = cutoff;
        return Task.FromResult(0L);
    }
}

public class SyncReadServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeSyncReadStore _store = new();
    private readonly Guid _account = Guid.NewGuid();
    private readonly Guid _space = Guid.NewGuid();

    public SyncReadServiceTests()
    {
        _store.Streams.Add(new SyncStream { Id = _account, Kind = SyncStream.AccountKind, NextSeq = 10 });
        _store.Streams.Add(new SyncStream { Id = _space, Kind = SyncStream.SpaceKind, NextSeq = 3, SpaceId = _space });
    }

    private SyncReadService Service(TimeSpan? horizon = null) =>
        new(_store, new FakeClock(T0), new SyncOptions { ChangeLogHorizon = horizon ?? TimeSpan.FromDays(30) }, new SyncKindCatalog(), new SpaceMembershipCache());

    private void AddChange(long seq, string op = "upsert", string groups = "{}", string kind = "task") =>
        _store.Changes.Add(new SyncChangeRow { AccountId = _account, Seq = seq, ChangeId = Guid.NewGuid(), Kind = kind, EntityKey = $"k{seq}", Op = op, Groups = groups });

    private static JsonElement Parse(PullPage page) => JsonDocument.Parse(page.Json).RootElement;

    [Test]
    public async Task A_pull_page_stops_at_the_limit_and_says_there_is_more()
    {
        var hlc = Hlc.Create(1_000, 0, Guid.NewGuid());
        var groups = SyncJson.WriteGroups(new Dictionary<string, SyncGroupState> { ["title"] = new(hlc, new SyncGroupValues(new Dictionary<string, object?> { ["Title"] = "t" })) });
        for (var seq = 1; seq <= 5; seq++) AddChange(seq, groups: groups);

        var page = Parse(await Service().PullAsync(_account, _account, 99, 1, 2, default));

        await Assert.That(page.GetProperty("changes").GetArrayLength()).IsEqualTo(2);
        await Assert.That(page.GetProperty("next").GetInt64()).IsEqualTo(3L);
        await Assert.That(page.GetProperty("more").GetBoolean()).IsTrue();
        await Assert.That(page.GetProperty("snapshotRequired").GetBoolean()).IsFalse();
    }

    [Test]
    public async Task A_device_behind_the_pruned_point_is_told_to_take_a_snapshot()
    {
        _store.Streams[0].ChangesPrunedThroughSeq = 7;
        AddChange(8);

        var page = Parse(await Service().PullAsync(_account, _account, 99, 3, 10, default));

        await Assert.That(page.GetProperty("snapshotRequired").GetBoolean()).IsTrue();
        await Assert.That(page.GetProperty("changes").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task A_protocol_1_pull_shows_a_moved_row_as_a_purge()
    {
        AddChange(1, "moved", $$"""{"to":"{{_space}}"}""");

        var v1 = Parse(await Service().PullAsync(_account, 99, 0, 10, default));
        var v2 = Parse(await Service().PullAsync(_account, _account, 99, 0, 10, default));

        await Assert.That(v1.GetProperty("changes")[0].GetProperty("op").GetString()).IsEqualTo("purge");
        await Assert.That(v2.GetProperty("changes")[0].GetProperty("op").GetString()).IsEqualTo("moved");
        await Assert.That(v2.GetProperty("changes")[0].GetProperty("to").GetGuid()).IsEqualTo(_space);
    }

    [Test]
    public async Task Pulling_a_space_the_account_is_not_in_is_refused()
    {
        await Assert.That(async () => await Service().PullAsync(_account, _space, 99, 0, 10, default)).Throws<UnauthorizedAccessException>();

        _store.Roles[_space] = SpaceMember.ViewerRole;
        var page = Parse(await Service().PullAsync(_account, _space, 99, 0, 10, default));
        await Assert.That(page.GetProperty("changes").GetArrayLength()).IsEqualTo(0);
    }

    [Test]
    public async Task A_snapshot_pages_by_key_and_reports_the_cursor()
    {
        var hlc = Hlc.Create(1_000, 0, Guid.NewGuid());
        var groups = SyncJson.WriteGroups(new Dictionary<string, SyncGroupState> { ["name"] = new(hlc, new SyncGroupValues(new Dictionary<string, object?> { ["Name"] = "n" })) });
        foreach (var key in new[] { "a", "b", "c" })
            _store.Entities.Add(new SyncEntityRow { AccountId = _account, Kind = "container", EntityKey = key, Groups = groups, LastSeq = 4 });

        var first = Parse((await Service().SnapshotAsync(_account, _account, 99, "container", null, 2, default))!);
        var second = Parse((await Service().SnapshotAsync(_account, _account, 99, "container", "b", 2, default))!);

        await Assert.That(first.GetProperty("changes").GetArrayLength()).IsEqualTo(2);
        await Assert.That(first.GetProperty("next").GetString()).IsEqualTo("b");
        await Assert.That(first.GetProperty("more").GetBoolean()).IsTrue();
        await Assert.That(first.GetProperty("cursor").GetInt64()).IsEqualTo(9L);
        await Assert.That(second.GetProperty("changes").GetArrayLength()).IsEqualTo(1);
        await Assert.That(second.GetProperty("more").GetBoolean()).IsFalse();
        await Assert.That(await Service().SnapshotAsync(_account, _account, 99, "no_such_kind", null, 2, default)).IsNull();
    }

    [Test]
    public async Task Streams_list_the_account_stream_without_a_role_and_spaces_with_theirs()
    {
        _store.Roles[_space] = SpaceMember.EditorRole;

        var streams = await Service().StreamsAsync(_account, default);

        var own = streams.Single(s => s.Id == _account);
        var shared = streams.Single(s => s.Id == _space);
        await Assert.That(own.Role).IsNull();
        await Assert.That(own.Head).IsEqualTo(9L);
        await Assert.That(shared.Role).IsEqualTo(SpaceMember.EditorRole);
    }

    [Test]
    public async Task Pruning_cuts_at_now_minus_the_horizon()
    {
        await Service(TimeSpan.FromDays(10)).PruneAsync(default);

        await Assert.That(_store.PrunedBefore).IsEqualTo(T0 - TimeSpan.FromDays(10));
    }
}
