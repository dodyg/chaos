using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

/// <summary>An in-memory unit of work: rows added stay in lists, and finds see them straight away.</summary>
internal sealed class FakeSyncStreamStore : ISyncStreamStore
{
    public List<SyncStream> Streams { get; } = [];
    public List<SyncEntityRow> Entities { get; } = [];
    public List<SyncChangeRow> Changes { get; } = [];
    public HashSet<(Guid Space, Guid Member)> Editors { get; } = [];

    public Task<SyncEntityRow?> FindEntityAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        Task.FromResult(Entities.FirstOrDefault(e => e.AccountId == stream && e.Kind == kind && e.EntityKey == key));

    public Task<SyncStream> StreamAsync(Guid id, CancellationToken ct) => Task.FromResult(Streams.Single(s => s.Id == id));

    public void AddEntity(SyncEntityRow row) => Entities.Add(row);

    public void AddChange(SyncChangeRow row) => Changes.Add(row);

    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, string kind, string? keySuffix, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt is null && e.MovedTo is null
            && (keySuffix is null || e.EntityKey.EndsWith(keySuffix))).ToList());

    public Task<bool> DeviceBelongsToAsync(Guid deviceId, Guid accountId, CancellationToken ct) => Task.FromResult(false);

    public Task<bool> IsLiveEditorAsync(Guid spaceId, Guid memberId, CancellationToken ct) => Task.FromResult(Editors.Contains((spaceId, memberId)));
}

public class ServerChangeWriterTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeSyncStreamStore _store = new();
    private readonly FakeClock _clock = new(T0);
    private readonly Guid _space = Guid.NewGuid();
    private readonly Guid _actor = Guid.NewGuid();

    public ServerChangeWriterTests() => _store.Streams.Add(new SyncStream { Id = _space, Kind = SyncStream.SpaceKind, NextSeq = 5 });

    private ServerChangeWriter Writer() => new(_store, _clock, new SyncKindCatalog());

    private static Dictionary<string, SyncGroupState> Group(Hlc hlc, string name, params (string Column, object? Value)[] values) =>
        new() { [name] = new(hlc, new SyncGroupValues(values.ToDictionary(v => v.Column, v => v.Value))) };

    private static Hlc Device(long wall, int counter = 0) => Hlc.Create(wall, counter, Guid.Parse("22222222-2222-2222-2222-222222222222"));

    [Test]
    public async Task A_server_clock_is_newer_than_every_stored_group()
    {
        var future = Device(T0.ToUnixTimeMilliseconds() + 60_000);
        _store.Entities.Add(new SyncEntityRow { AccountId = _space, Kind = "task_assignee", EntityKey = "k|m", Groups = SyncJson.WriteGroups(Group(future, "create", ("AddedAtUtc", "x"))) });

        var next = await Writer().NextHlcAsync(_space, "task_assignee", "k|m", default);

        await Assert.That(next > future).IsTrue();
        await Assert.That(next.DeviceId).IsEqualTo(Hlc.ToDevice(ServerDevice.Id));
    }

    [Test]
    public async Task Appending_stages_the_entity_and_change_and_takes_the_next_seq()
    {
        var writer = Writer();
        var key = $"{Guid.NewGuid():D}|{Guid.NewGuid():D}";
        var hlc = await writer.NextHlcAsync(_space, "task_assignee", key, default);
        var change = SyncChange.Upsert(Guid.NewGuid().ToString("D"), "task_assignee", key, Group(hlc, "create", ("AddedAtUtc", "2026-12-08T10:00:00Z")));

        await writer.AppendAsync(_space, _actor, change, default);

        await Assert.That(_store.Streams[0].NextSeq).IsEqualTo(6L);
        await Assert.That(_store.Entities.Single().LastSeq).IsEqualTo(5L);
        var log = _store.Changes.Single();
        await Assert.That(log.Seq).IsEqualTo(5L);
        await Assert.That(log.ActorId).IsEqualTo(_actor);
        await Assert.That(log.Op).IsEqualTo("upsert");
    }

    [Test]
    public async Task A_change_that_loses_the_merge_takes_no_seq_and_writes_nothing()
    {
        var writer = Writer();
        var key = $"{Guid.NewGuid():D}|{Guid.NewGuid():D}";
        var fresh = await writer.NextHlcAsync(_space, "task_assignee", key, default);
        await writer.AppendAsync(_space, _actor, SyncChange.Upsert(Guid.NewGuid().ToString("D"), "task_assignee", key, Group(fresh, "create", ("AddedAtUtc", "a"))), default);

        var stale = Device(1_000);
        await writer.AppendAsync(_space, _actor, SyncChange.Upsert(Guid.NewGuid().ToString("D"), "task_assignee", key, Group(stale, "create", ("AddedAtUtc", "b"))), default);

        await Assert.That(_store.Streams[0].NextSeq).IsEqualTo(6L);
        await Assert.That(_store.Changes.Count).IsEqualTo(1);
    }

    [Test]
    public async Task An_unknown_kind_is_refused()
    {
        var change = SyncChange.Upsert(Guid.NewGuid().ToString("D"), "no_such_kind", "k", Group(Device(1_000), "create", ("A", "b")));

        await Assert.That(async () => await Writer().AppendAsync(_space, _actor, change, default)).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Leaving_member_assignments_are_tombstoned_and_others_left_alone()
    {
        var leaving = Guid.NewGuid();
        var staying = Guid.NewGuid();
        var task = Guid.NewGuid();
        var hlc = Device(1_000);
        foreach (var member in new[] { leaving, staying })
            _store.Entities.Add(new SyncEntityRow
            {
                AccountId = _space, Kind = "task_assignee", EntityKey = $"{task:D}|{member:D}",
                Groups = SyncJson.WriteGroups(Group(hlc, "create", ("AddedAtUtc", "x")).Concat(Group(hlc, "deleted", ("DeletedAtUtc", null))).ToDictionary()),
            });

        await Writer().TombstoneAssignmentsAsync(_space, leaving, _actor, T0, default);

        var groups = _store.Entities.ToDictionary(e => e.EntityKey, e => SyncJson.ReadGroups(e.Groups));
        await Assert.That(groups[$"{task:D}|{leaving:D}"]["deleted"].Values.Values["DeletedAtUtc"]).IsNotNull();
        await Assert.That(groups[$"{task:D}|{staying:D}"]["deleted"].Values.Values["DeletedAtUtc"]).IsNull();
    }

    [Test]
    public async Task A_delegator_who_leaves_withdraws_their_live_delegation()
    {
        var delegator = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var key = Guid.NewGuid().ToString("D");
        var groups = Group(Device(1_000), "create", ("FromMemberId", delegator.ToString("D")), ("ToMemberId", recipient.ToString("D")), ("TaskId", Guid.NewGuid().ToString("D")))
            .Concat(Group(Device(1_000), "state", ("State", (long)DelegationState.Pending))).ToDictionary();
        _store.Entities.Add(new SyncEntityRow { AccountId = _space, Kind = "task_delegation", EntityKey = key, Groups = SyncJson.WriteGroups(groups) });

        await Writer().SettleDelegationsAsync(_space, delegator, _actor, T0, default);

        var state = SyncJson.ReadGroups(_store.Entities.Single().Groups)["state"].Values.Values["State"];
        await Assert.That(state).IsEqualTo((long)DelegationState.Withdrawn);
    }
}
