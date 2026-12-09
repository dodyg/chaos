using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

/// <summary>An in-memory push store: rows stage straight into the lists, and commit only records that it was asked to.</summary>
internal sealed class FakePushStore : FakeSyncStreamStore, ISyncPushStore, ISyncPushSession
{
    public List<Account> Accounts { get; } = [];
    public List<SpaceMember> Members { get; } = [];
    public bool Committed { get; private set; }

    public Task<T> RunAsync<T>(Func<ISyncPushSession, Task<T>> work, CancellationToken ct) => work(this);

    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId && a.DeletedAt is null)?.MembershipVersion);

    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, short>>(Members
            .Where(m => m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null)
            .ToDictionary(m => m.SpaceId, m => m.Role));

    public Task<AgentRow?> LockAgentAsync(Guid agentId, CancellationToken ct) => Task.FromResult<AgentRow?>(null);

    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

    public Task<Guid[]> AgentSpacesAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Array.Empty<Guid>());

    public Task<Dictionary<Guid, SyncStream>> LockStreamsAsync(Guid[] ids, CancellationToken ct) =>
        Task.FromResult(Streams.Where(s => ids.Contains(s.Id)).ToDictionary(s => s.Id));

    public Task<Guid?> LoggedStreamAsync(Guid[] streams, Guid changeId, CancellationToken ct) =>
        Task.FromResult(Changes.Where(c => streams.Contains(c.AccountId) && c.ChangeId == changeId).Select(c => (Guid?)c.AccountId).FirstOrDefault());

    public Task<bool> ChangeLoggedAsync(Guid stream, Guid changeId, CancellationToken ct) =>
        Task.FromResult(Changes.Any(c => c.AccountId == stream && c.ChangeId == changeId));

    public Task<List<Guid>> EntityStreamsAsync(Guid[] readable, string kind, string key, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => readable.Contains(e.AccountId) && e.Kind == kind && e.EntityKey == key && e.PurgedAt is null && e.MovedTo is null)
            .Select(e => e.AccountId).Distinct().ToList());

    public Task<List<Guid>> SpaceStreamsHoldingAsync(string kind, string key, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.Kind == kind && e.EntityKey == key && e.PurgedAt is null && e.MovedTo is null
            && Streams.Any(s => s.Id == e.AccountId && s.Kind == SyncStream.SpaceKind)).Select(e => e.AccountId).Distinct().ToList());

    public Task<bool> SpaceStreamLiveAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Streams.Any(s => s.Id == spaceId && s.Kind == SyncStream.SpaceKind && s.DeletedAt is null));

    public Task<bool> IsLiveRecipientAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Members.Any(m => m.SpaceId == spaceId && m.MemberId == memberId && m.RemovedAt is null
            && ((m.MemberKind == SpaceMember.PersonKind && m.Role is SpaceMember.OwnerRole or SpaceMember.EditorRole)
                || (m.MemberKind == SpaceMember.AgentKind && m.Role == SpaceMember.AgentRole))));

    public Task<bool> IsLiveAgentAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Members.Any(m => m.SpaceId == spaceId && m.MemberId == memberId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt is null));

    public Task<string?> AllowedContainersAsync(Guid spaceId, Guid agentId, CancellationToken ct) => Task.FromResult<string?>(null);

    public Task<string?> StoredGroupsAsync(Guid stream, string kind, string key, CancellationToken ct) =>
        Task.FromResult(Entities.FirstOrDefault(e => e.AccountId == stream && e.Kind == kind && e.EntityKey == key && e.PurgedAt is null && e.MovedTo is null)?.Groups);

    public Task<List<string>> LiveGroupsAsync(Guid stream, string kind, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt is null && e.MovedTo is null).Select(e => e.Groups).ToList());

    public Task<List<SyncEntityRow>> OccurrenceRowsAsync(Guid stream, string seriesId, CancellationToken ct) => Task.FromResult(new List<SyncEntityRow>());

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    public Task CleanCalendarCacheAsync(Guid accountId, CancellationToken ct) => Task.CompletedTask;

    public Task CommitAsync(CancellationToken ct)
    {
        Committed = true;
        return Task.CompletedTask;
    }

    public Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) => Task.FromResult<AttachmentBlobBinding?>(null);
    public void RemoveBinding(AttachmentBlobBinding binding) { }
    public void AddBinding(AttachmentBlobBinding binding) { }
    public Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) => Task.FromResult<BlobRow?>(null);
    public void AddBlob(BlobRow blob) { }
}

internal sealed class FakeNotifier : IStreamNotifier
{
    public List<Guid> Notified { get; } = [];

    public Task NotifyAsync(Guid streamId, CancellationToken ct)
    {
        Notified.Add(streamId);
        return Task.CompletedTask;
    }
}

public class SyncPushEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Device = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private readonly FakePushStore _store = new();
    private readonly FakeNotifier _notifier = new();
    private readonly FakeClock _clock = new(T0);
    private readonly Account _me = new() { Id = Guid.NewGuid(), PrimaryEmail = "me@example.com", PersonalSpaceId = Guid.NewGuid(), ProfileId = Guid.NewGuid() };

    public SyncPushEngineTests()
    {
        _store.Accounts.Add(_me);
        _store.Streams.Add(new SyncStream { Id = _me.Id, Kind = SyncStream.AccountKind, NextSeq = 1 });
    }

    private SyncPushEngine Engine(int minSchema = 0) =>
        new(_store, _notifier, _clock, new SyncOptions { MinClientSchema = minSchema }, new SyncKindCatalog(), new SpaceMembershipCache());

    private IncomingChange TaskChange(Guid? id = null, string? title = "write tests", Guid? list = null)
    {
        var changeId = (id ?? Guid.NewGuid()).ToString("D");
        var hlc = Hlc.Create(T0.ToUnixTimeMilliseconds(), 0, Device);
        var key = Guid.NewGuid().ToString("D");
        Dictionary<string, SyncGroupState> Group(string name, params (string Column, object? Value)[] values) =>
            new() { [name] = new(hlc, new SyncGroupValues(values.ToDictionary(v => v.Column, v => v.Value))) };
        var groups = Group("create", ("SpaceId", _me.PersonalSpaceId!.Value.ToString("D")), ("CreatedAtUtc", "2026-12-08T10:00:00Z"), ("RecurrenceOccurrenceKey", null));
        groups["title"] = Group("title", ("Title", title))["title"];
        groups["place"] = Group("place", ("ContainerId", (list ?? Guid.NewGuid()).ToString("D")), ("SectionId", null))["place"];
        return new IncomingChange(changeId, SyncChange.Upsert(changeId, "task", key, groups), null);
    }

    private Task<(PushOutcome? Outcome, string? Refusal)> Push(Guid? account = null, int schema = 99, bool atomic = false, params IncomingChange[] changes) =>
        Engine().PushCoreAsync(account ?? _me.Id, Device, schema, SyncProtocol.Version2, null,
            (_, _) => Task.FromResult(new PreparedPush(changes, Atomic: atomic)), default);

    [Test]
    public async Task An_unknown_account_is_refused_before_anything_is_read()
    {
        var result = await Push(Guid.NewGuid(), 99, false, TaskChange());

        await Assert.That(result.Refusal).IsEqualTo("account-unavailable");
        await Assert.That(_store.Committed).IsFalse();
    }

    [Test]
    public async Task A_task_in_the_account_stream_is_accepted_logged_committed_and_announced()
    {
        var change = TaskChange();

        var (outcome, refusal) = await Push(changes: change);

        await Assert.That(refusal).IsNull();
        await Assert.That(outcome!.Accepted.Single()).IsEqualTo(change.ChangeId);
        await Assert.That(outcome.Streams![change.ChangeId]).IsEqualTo(_me.Id);
        await Assert.That(_store.Entities.Count(e => e.Kind == "task")).IsEqualTo(1);
        await Assert.That(_store.Changes.Single().ChangeId).IsEqualTo(Guid.Parse(change.ChangeId));
        await Assert.That(_store.Streams[0].NextSeq).IsEqualTo(2L);
        await Assert.That(_store.Committed).IsTrue();
        await Assert.That(_notifier.Notified.Single()).IsEqualTo(_me.Id);
    }

    [Test]
    public async Task Sending_the_same_change_again_is_accepted_without_a_second_write()
    {
        var change = TaskChange();
        await Push(changes: change);

        var (outcome, _) = await Push(changes: change);

        await Assert.That(outcome!.Accepted.Single()).IsEqualTo(change.ChangeId);
        await Assert.That(_store.Changes.Count).IsEqualTo(1);
        await Assert.That(_store.Streams[0].NextSeq).IsEqualTo(2L);
    }

    [Test]
    public async Task A_client_older_than_the_minimum_schema_is_rejected_per_change()
    {
        var change = TaskChange();

        var (outcome, _) = await Engine(minSchema: 50).PushCoreAsync(_me.Id, Device, 10, SyncProtocol.Version2, null,
            (_, _) => Task.FromResult(new PreparedPush([change])), default);

        await Assert.That(outcome!.Rejected.Single().Reason).IsEqualTo(SyncRejection.SchemaTooOld);
        await Assert.That(_store.Entities.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_change_with_an_unreadable_id_is_rejected_invalid()
    {
        var (outcome, _) = await Push(changes: new IncomingChange("not-a-guid", null, SyncRejection.Invalid));

        await Assert.That(outcome!.Rejected.Single().Reason).IsEqualTo(SyncRejection.Invalid);
    }

    [Test]
    public async Task An_atomic_push_with_one_rejection_commits_nothing()
    {
        var good = TaskChange();
        var bad = new IncomingChange(Guid.NewGuid().ToString("D"), null, SyncRejection.Invalid);

        var result = await Push(atomic: true, changes: [good, bad]);

        await Assert.That(result.Refusal).IsEqualTo(SyncRejection.Invalid);
        await Assert.That(_store.Committed).IsFalse();
        await Assert.That(_notifier.Notified.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_viewer_cannot_write_a_task_into_a_shared_space()
    {
        var space = Guid.NewGuid();
        _store.Streams.Add(new SyncStream { Id = space, Kind = SyncStream.SpaceKind, NextSeq = 1 });
        _store.Members.Add(new SpaceMember { SpaceId = space, MemberId = Guid.NewGuid(), MemberKind = SpaceMember.PersonKind, AccountId = _me.Id, Role = SpaceMember.ViewerRole, DisplayName = "Me" });
        var change = TaskChange();
        var task = change.Change!;
        var forShared = task with { Groups = task.Groups.ToDictionary(pair => pair.Key, pair => pair.Key == "create"
            ? new SyncGroupState(pair.Value.Hlc, new SyncGroupValues(new Dictionary<string, object?>(pair.Value.Values.Values) { ["SpaceId"] = space.ToString("D") }))
            : pair.Value) };

        var (outcome, _) = await Push(changes: change with { Change = forShared });

        await Assert.That(outcome!.Rejected.Single().Reason).IsEqualTo(SyncRejection.Forbidden);
        await Assert.That(_store.Entities.Count).IsEqualTo(0);
    }
}
