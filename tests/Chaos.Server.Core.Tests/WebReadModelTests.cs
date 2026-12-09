using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Server.Web;

namespace Chaos.Server.Core.Tests;

public class WebReadModelTests
{
    private readonly FakeWebReadStore _store = new();
    private readonly Account _me = new() { Id = Guid.NewGuid(), PrimaryEmail = "me@example.com", PersonalSpaceId = Guid.NewGuid(), InboxId = Guid.NewGuid() };

    private WebReadModel Model() => new(_store, new SpaceMembershipCache(), new FakeClock(new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero)));

    private string SpaceOfStream(Guid stream) => (stream == _me.Id ? _me.PersonalSpaceId!.Value : stream).ToString("D");

    private Guid AddSpace(string name, short role)
    {
        var id = Guid.NewGuid();
        _store.Members.Add(new SpaceMember { SpaceId = id, MemberId = Guid.NewGuid(), MemberKind = SpaceMember.PersonKind, AccountId = _me.Id, Role = role, DisplayName = "Me" });
        _store.Add(id, "space", id.ToString("D"), ("name", "Name", name));
        return id;
    }

    private Guid AddList(Guid stream, string name, long position, Guid? id = null)
    {
        id ??= Guid.NewGuid();
        _store.Add(stream, "container", id.Value.ToString("D"), ("name", "Name", name), ("position", "Position", position),
            ("create", "SpaceId", SpaceOfStream(stream)));
        return id.Value;
    }

    private Guid AddTask(Guid stream, Guid list, string title, long position, bool deleted = false)
    {
        var id = Guid.NewGuid();
        _store.Add(stream, "task", id.ToString("D"), ("title", "Title", title), ("place", "ContainerId", list.ToString("D")),
            ("position", "Position", position), ("deleted", "DeletedAtUtc", deleted ? "2026-12-01T00:00:00Z" : null),
            ("create", "SpaceId", SpaceOfStream(stream)));
        return id;
    }

    [Test]
    public async Task No_scope_for_an_unknown_or_deleted_account()
    {
        _store.Accounts.Add(_me);
        await Assert.That(await Model().ScopeAsync(Guid.NewGuid(), default)).IsNull();
        _me.DeletedAt = DateTimeOffset.UnixEpoch;
        await Assert.That(await Model().ScopeAsync(_me.Id, default)).IsNull();
    }

    [Test]
    public async Task Scope_orders_shared_spaces_by_name_and_names_unnamed_ones()
    {
        _store.Accounts.Add(_me);
        AddSpace("Zoo", SpaceMember.EditorRole);
        AddSpace("apple", SpaceMember.ViewerRole);
        var unnamed = Guid.NewGuid();
        _store.Members.Add(new SpaceMember { SpaceId = unnamed, MemberId = Guid.NewGuid(), MemberKind = SpaceMember.PersonKind, AccountId = _me.Id, Role = SpaceMember.OwnerRole, DisplayName = "Me" });

        var scope = await Model().ScopeAsync(_me.Id, default);

        await Assert.That(string.Join("|", scope!.Spaces.Select(s => s.Name))).IsEqualTo("apple|Shared space|Zoo");
        await Assert.That(scope.Spaces.First(s => s.Name == "apple").CanChange).IsFalse();
        await Assert.That(scope.StreamIds.Length).IsEqualTo(4);
    }

    [Test]
    public async Task Lists_put_the_inbox_first_then_position_and_Personal_before_shared_spaces()
    {
        _store.Accounts.Add(_me);
        var shared = AddSpace("Team", SpaceMember.EditorRole);
        AddList(_me.Id, "Later", 2);
        AddList(_me.Id, "Sooner", 1);
        AddList(_me.Id, "Inbox", 9, _me.InboxId);
        AddList(shared, "Sprint", 1);

        var model = Model();
        var lists = await model.ListsAsync((await model.ScopeAsync(_me.Id, default))!, default);

        await Assert.That(string.Join("|", lists.Spaces.Select(s => s.Name))).IsEqualTo("Personal|Team");
        await Assert.That(string.Join("|", lists.Spaces[0].Lists.Select(l => l.Name))).IsEqualTo("Inbox|Sooner|Later");
        await Assert.That(lists.Spaces[1].Lists.Single().Name).IsEqualTo("Sprint");
    }

    [Test]
    public async Task Tasks_in_a_list_skip_deleted_ones_and_follow_position()
    {
        _store.Accounts.Add(_me);
        var list = AddList(_me.Id, "Home", 1);
        AddTask(_me.Id, list, "second", 2);
        AddTask(_me.Id, list, "first", 1);
        AddTask(_me.Id, list, "gone", 0, deleted: true);

        var model = Model();
        var tasks = await model.TasksInListAsync((await model.ScopeAsync(_me.Id, default))!, list, default);

        await Assert.That(string.Join("|", tasks.Select(t => t.Title))).IsEqualTo("first|second");
    }
}
