using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

/// <summary>Stands in for the sync service: runs the prepare callback, then applies what it prepared to the fake store.</summary>
internal sealed class FakePush(FakeWebReadStore store, Account account) : ISyncPush
{
    public List<PreparedPush> Prepared { get; } = [];

    public async Task<(PushOutcome? Outcome, string? Refusal)> PushPreparedAsync(Guid accountId, Guid deviceId, int clientSchema, int protocolVersion,
        Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct)
    {
        var prepared = await prepare(account, ct);
        Prepared.Add(prepared);
        if (prepared.Refusal is not null) return (null, prepared.Refusal);
        foreach (var incoming in prepared.Changes)
        {
            // The stream is the account stream unless the change names a space the task belongs to.
            var space = SyncJson.ReadGroups(SyncJson.WriteGroups(incoming.Change!.Groups)).GetValueOrDefault("create")?.Values.Values.GetValueOrDefault("SpaceId") as string;
            var stream = Guid.TryParse(space, out var id) && id != account.PersonalSpaceId ? id : account.Id;
            store.Apply(stream, incoming.Change!);
        }

        return (new PushOutcome([.. prepared.Changes.Select(c => c.ChangeId)], [], null, 0), null);
    }
}

internal sealed class FakeHlc(TimeProvider clock) : IHlcSource
{
    private readonly HybridClock _clock = new(ServerDevice.Id, clock);

    public Task<Hlc> NextHlcAsync(Guid streamId, string kind, string key, CancellationToken ct) => Task.FromResult(_clock.TickLocal());
}

public class WebWriteTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeWebReadStore _store = new();
    private readonly FakeClock _clock = new(T0);
    private readonly Account _me = new() { Id = Guid.NewGuid(), PrimaryEmail = "me@example.com", PersonalSpaceId = Guid.NewGuid(), InboxId = Guid.NewGuid(), ProfileId = Guid.NewGuid() };
    private readonly WebCaller _caller;
    private readonly FakePush _push;

    public WebWriteTests()
    {
        _store.Accounts.Add(_me);
        _caller = new WebCaller(_me.Id, Guid.NewGuid());
        _push = new FakePush(_store, _me);
        _hlc = new FakeHlc(_clock);
        _store.Add(_me.Id, "container", _me.InboxId!.Value.ToString("D"), ("name", "Name", "Inbox"), ("position", "Position", 0L),
            ("create", "SpaceId", _me.PersonalSpaceId!.Value.ToString("D")));
    }

    private readonly FakeHlc _hlc;

    private WebTaskWrites Writes()
    {
        var read = new WebReadModel(_store, new SpaceMembershipCache(), _clock);
        var hlc = _hlc;
        return new WebTaskWrites(_store, read, _push, hlc, _clock, new WebRecurrence(_store, read, hlc));
    }

    [Test]
    public async Task A_blank_title_is_a_400_and_pushes_nothing()
    {
        var result = await Writes().CaptureAsync(_caller, new WebCaptureRequest("   ", null, null, Guid.NewGuid()), default);

        await Assert.That(result.Status).IsEqualTo(400);
        await Assert.That(_push.Prepared.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_captured_task_lands_in_the_inbox_after_the_last_one()
    {
        var writes = Writes();
        var first = await writes.CaptureAsync(_caller, new WebCaptureRequest("one", null, null, Guid.NewGuid()), default);
        var second = await writes.CaptureAsync(_caller, new WebCaptureRequest("two", null, null, Guid.NewGuid()), default);

        await Assert.That(first.Status).IsEqualTo(200);
        await Assert.That(first.Task!.Title).IsEqualTo("one");
        await Assert.That(first.Task.ListId).IsEqualTo(_me.InboxId!.Value);
        await Assert.That(first.Task.Position).IsEqualTo(0L);
        await Assert.That(second.Task!.Position).IsEqualTo(1024L);
    }

    [Test]
    public async Task Replaying_a_capture_with_the_same_request_id_returns_the_task_without_a_second_write()
    {
        var writes = Writes();
        var request = new WebCaptureRequest("once", null, null, Guid.NewGuid());
        await writes.CaptureAsync(_caller, request, default);
        var replay = await writes.CaptureAsync(_caller, request, default);

        await Assert.That(replay.Status).IsEqualTo(200);
        await Assert.That(_store.Rows.Count(r => r.Kind == "task")).IsEqualTo(1);
        await Assert.That(_push.Prepared[1].Changes.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_revoked_web_device_is_unauthorized()
    {
        _store.DeviceLive = false;

        var result = await Writes().CaptureAsync(_caller, new WebCaptureRequest("x", null, null, Guid.NewGuid()), default);

        await Assert.That(result.Status).IsEqualTo(401);
    }

    [Test]
    public async Task A_viewer_cannot_add_a_task_to_a_shared_list()
    {
        var space = Guid.NewGuid();
        _store.Members.Add(new SpaceMember { SpaceId = space, MemberId = Guid.NewGuid(), MemberKind = SpaceMember.PersonKind, AccountId = _me.Id, Role = SpaceMember.ViewerRole, DisplayName = "Me" });
        var list = Guid.NewGuid();
        _store.Add(space, "container", list.ToString("D"), ("name", "Name", "Shared"), ("position", "Position", 1L));

        var result = await Writes().CaptureAsync(_caller, new WebCaptureRequest("x", list, null, Guid.NewGuid()), default);

        await Assert.That(result.Status).IsEqualTo(403);
    }

    [Test]
    public async Task Editing_the_status_to_done_writes_the_status_group_and_returns_the_task()
    {
        var writes = Writes();
        var created = await writes.CaptureAsync(_caller, new WebCaptureRequest("finish me", null, null, Guid.NewGuid()), default);

        var edited = await writes.EditAsync(_caller, created.Task!.Id, new WebEditTaskRequest(null, null, WebReadModel.Done, false, null, false, null, null), default);

        await Assert.That(edited.Status).IsEqualTo(200);
        await Assert.That(edited.Task!.Status).IsEqualTo((long)WebReadModel.Done);
    }

    [Test]
    public async Task Editing_an_unknown_task_is_a_404()
    {
        var result = await Writes().EditAsync(_caller, Guid.NewGuid(), new WebEditTaskRequest("x", null, null, false, null, false, null, null), default);

        await Assert.That(result.Status).IsEqualTo(404);
    }

    [Test]
    public async Task Feed_addresses_with_credentials_or_odd_ports_are_refused()
    {
        var writes = Writes();
        await Assert.That((await writes.FollowFeedAsync(_caller, new WebFollowFeed("https://user:pw@example.com/feed"), default)).Status).IsEqualTo(400);
        await Assert.That((await writes.FollowFeedAsync(_caller, new WebFollowFeed("http://example.com:8080/feed"), default)).Status).IsEqualTo(400);
    }
}
