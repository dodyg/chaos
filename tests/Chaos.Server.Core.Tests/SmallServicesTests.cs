using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

internal sealed class FakePresencePublisher : IPresencePublisher
{
    public List<(Guid Account, string Payload)> Sent { get; } = [];

    public void PublishPresence(Guid accountId, string payload) => Sent.Add((accountId, payload));
}

public class PresenceServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeClock _clock = new(T0);
    private readonly FakePresencePublisher _publisher = new();
    private readonly PresenceKey _key = new(Guid.NewGuid(), "page", "p1");
    private readonly Guid _ann = Guid.NewGuid();
    private readonly Guid _bob = Guid.NewGuid();

    private PresenceService Service() => new(_clock, _publisher);

    [Test]
    public async Task A_report_tells_the_audience_once_and_a_repeat_with_the_same_state_is_silent()
    {
        var service = Service();

        service.Report(_key, _ann, "viewing", [_ann, _bob]);
        service.Report(_key, _ann, "viewing", [_ann, _bob]);
        service.Report(_key, _ann, "editing", [_ann, _bob]);

        await Assert.That(_publisher.Sent.Count).IsEqualTo(4);
        await Assert.That(service.Members(_key)).IsEquivalentTo(new[] { _ann });
        await Assert.That(_publisher.Sent[^1].Payload.Contains(_ann.ToString("D"))).IsTrue();
    }

    [Test]
    public async Task Leaving_removes_the_person_and_drops_an_empty_room()
    {
        var service = Service();
        service.Report(_key, _ann, "viewing", [_bob]);

        service.Leave(_key, _ann, [_bob]);

        await Assert.That(service.Members(_key)).IsEmpty();
        await Assert.That(_publisher.Sent.Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_report_that_is_not_renewed_expires_on_the_sweep()
    {
        var service = Service();
        service.Report(_key, _ann, "viewing", [_bob]);
        service.Report(_key, _bob, "viewing", [_bob]);
        _clock.Now += TimeSpan.FromSeconds(30);
        service.Report(_key, _bob, "viewing", [_bob]);
        _clock.Now += TimeSpan.FromSeconds(20);

        service.Sweep();

        await Assert.That(service.Members(_key)).IsEquivalentTo(new[] { _bob });
    }
}

internal sealed class FakeSpacePurgeStore : ISpacePurgeStore
{
    public Dictionary<Guid, DateTimeOffset> Due { get; } = [];
    public List<Guid> Deleted { get; } = [];

    public Task<List<Guid>> DueSpacesAsync(DateTimeOffset now, CancellationToken ct) => Task.FromResult(Due.Where(d => d.Value <= now).Select(d => d.Key).ToList());

    public Task<List<Guid>> ObjectsOfAsync(Guid[] streams, CancellationToken ct) => Task.FromResult(new List<Guid>());

    public Task<List<PurgedUpload>> UploadsOfAsync(Guid[] streams, CancellationToken ct) => Task.FromResult(new List<PurgedUpload>());

    public Task<int> DeleteStreamsAsync(Guid[] streams, CancellationToken ct)
    {
        Deleted.AddRange(streams);
        return Task.FromResult(streams.Length);
    }
}

public class SpacePurgerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Only_spaces_past_their_restore_window_are_deleted()
    {
        var store = new FakeSpacePurgeStore();
        var expired = Guid.NewGuid();
        store.Due[expired] = T0.AddDays(-1);
        store.Due[Guid.NewGuid()] = T0.AddDays(1);

        var count = await new SpacePurger(store).PurgeDueAsync(T0, default);

        await Assert.That(count).IsEqualTo(1);
        await Assert.That(store.Deleted).IsEquivalentTo(new[] { expired });
    }

    [Test]
    public async Task Nothing_due_deletes_nothing()
    {
        var store = new FakeSpacePurgeStore();

        await Assert.That(await new SpacePurger(store).PurgeDueAsync(T0, default)).IsEqualTo(0);
        await Assert.That(store.Deleted).IsEmpty();
    }
}

internal sealed class FakeCalendarCacheStore : ICalendarCacheStore, ICalendarCacheSession
{
    public Account? Account { get; set; }
    public SyncEntityRow? Source { get; set; }
    public List<(string SourceId, string Json)> Upserts { get; } = [];
    public bool Committed { get; private set; }

    public Task<T> RunAsync<T>(Func<ICalendarCacheSession, Task<T>> work, CancellationToken ct) => work(this);

    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => Task.FromResult(Account);

    public Task<SyncEntityRow?> FindSourceAsync(Guid accountId, string sourceId, CancellationToken ct) => Task.FromResult(Source);

    public Task UpsertCacheAsync(Guid accountId, string sourceId, string json, DateTimeOffset now, CancellationToken ct)
    {
        Upserts.Add((sourceId, json));
        return Task.CompletedTask;
    }

    public Task CommitAsync(CancellationToken ct)
    {
        Committed = true;
        return Task.CompletedTask;
    }
}

public class CalendarCacheServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeCalendarCacheStore _store = new();
    private readonly string _source = Guid.NewGuid().ToString("D");
    private readonly Guid _account = Guid.NewGuid();

    public CalendarCacheServiceTests()
    {
        _store.Account = new Account { Id = _account, PrimaryEmail = "a@example.com", DisplayName = "A" };
        SetSource(enabled: 1L);
    }

    private void SetSource(long enabled) =>
        _store.Source = new SyncEntityRow
        {
            AccountId = _account, Kind = "calendar_source", EntityKey = _source,
            Groups = SyncJson.WriteGroups(new Dictionary<string, SyncGroupState>
            {
                ["enabled"] = new(Hlc.Create(1, 0, Guid.NewGuid()), new SyncGroupValues(new Dictionary<string, object?> { ["Enabled"] = enabled })),
            }),
        };

    private CalendarCacheService Service() => new(_store, new FakeClock(T0));

    private CalendarCacheSnapshot Snapshot(DateTimeOffset? fetched = null, string? title = "Standup") =>
        new(_source, fetched ?? T0, [new CalendarCacheEvent("e1", T0, T0.AddHours(1), false, null, null, title!, null, null, null, true, T0)]);

    [Test]
    public async Task A_valid_cache_for_an_enabled_source_is_stored_and_committed()
    {
        var outcome = await Service().StoreAsync(_account, Snapshot(), default);

        await Assert.That(outcome).IsEqualTo(CalendarCacheOutcome.Stored);
        await Assert.That(_store.Upserts.Single().SourceId).IsEqualTo(_source);
        await Assert.That(_store.Committed).IsTrue();
    }

    [Test]
    public async Task Invalid_input_is_refused_before_the_store_is_touched()
    {
        var future = await Service().StoreAsync(_account, Snapshot(fetched: T0.AddHours(1)), default);
        var noTitle = await Service().StoreAsync(_account, Snapshot(title: null), default);

        await Assert.That(future).IsEqualTo(CalendarCacheOutcome.Invalid);
        await Assert.That(noTitle).IsEqualTo(CalendarCacheOutcome.Invalid);
        await Assert.That(_store.Upserts).IsEmpty();
    }

    [Test]
    public async Task A_disabled_or_missing_source_and_a_deleted_account_are_refused()
    {
        SetSource(enabled: 0L);
        var disabled = await Service().StoreAsync(_account, Snapshot(), default);
        _store.Source = null;
        var missing = await Service().StoreAsync(_account, Snapshot(), default);
        _store.Account!.DeletedAt = T0;
        var gone = await Service().StoreAsync(_account, Snapshot(), default);

        await Assert.That(disabled).IsEqualTo(CalendarCacheOutcome.SourceGone);
        await Assert.That(missing).IsEqualTo(CalendarCacheOutcome.SourceGone);
        await Assert.That(gone).IsEqualTo(CalendarCacheOutcome.AccountGone);
        await Assert.That(_store.Committed).IsFalse();
    }
}
