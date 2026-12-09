using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

/// <summary>In-memory reads of the agent work tools over plain lists.</summary>
internal sealed class FakeAgentWorkReads : IAgentWorkReads
{
    public List<AgentRow> Agents { get; } = [];
    public List<SpaceMember> Members { get; } = [];
    public List<SyncEntityRow> Entities { get; } = [];
    public HashSet<Guid> DeletedStreams { get; } = [];
    public HashSet<(Guid Stream, string Key, Guid Agent)> Created { get; } = [];

    private IEnumerable<SyncEntityRow> Live(Guid stream, string kind) =>
        Entities.Where(e => e.AccountId == stream && e.Kind == kind && e.PurgedAt is null && e.MovedTo is null);

    public Task<AgentRow?> ReadAgentAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Agents.FirstOrDefault(a => a.Id == agentId));

    public Task<List<SpaceMember>> LiveAgentMembersAsync(Guid agentId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt is null).ToList());

    public Task<SyncEntityRow?> LiveSpaceAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(DeletedStreams.Contains(spaceId) ? null : Entities.FirstOrDefault(e => e.AccountId == spaceId && e.Kind == "space" && e.PurgedAt is null));

    public Task<List<SyncEntityRow>> ContainersAsync(Guid spaceId, CancellationToken ct) => Task.FromResult(Live(spaceId, "container").ToList());

    public Task<List<SyncEntityRow>> TasksByKeyAsync(Guid[] streams, string taskKey, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => streams.Contains(e.AccountId) && e.Kind == "task" && e.EntityKey == taskKey && e.PurgedAt is null && e.MovedTo is null).Take(2).ToList());

    public Task<bool> TaskCreatedByAsync(Guid streamId, string taskKey, Guid agentId, CancellationToken ct) =>
        Task.FromResult(Created.Contains((streamId, taskKey, agentId)));

    public Task<List<SyncEntityRow>> TasksInListsAsync(Guid streamId, string[] lists, CancellationToken ct) =>
        Task.FromResult(Live(streamId, "task").Where(e => SyncJson.ReadGroups(e.Groups).TryGetValue("place", out var place)
            && place.Values.Values.GetValueOrDefault("ContainerId") is string list && lists.Contains(list)).ToList());

    public Task<List<SyncEntityRow>> ChildrenOfTaskAsync(Guid streamId, string kind, string taskKey, CancellationToken ct) =>
        Task.FromResult(Live(streamId, kind).Where(e => SyncJson.ReadGroups(e.Groups).TryGetValue("create", out var create)
            && create.Values.Values.GetValueOrDefault("TaskId") as string == taskKey).ToList());

    public Task<List<SyncEntityRow>> EntitiesOfKindAsync(Guid streamId, string kind, CancellationToken ct) => Task.FromResult(Live(streamId, kind).ToList());
}

/// <summary>Applies an agent's pushed changes to the entity list, or refuses with a fixed reason.</summary>
internal sealed class FakeAgentPush(FakeAgentWorkReads reads, Guid space) : IAgentPush
{
    public List<IncomingChange> Pushed { get; } = [];
    public string? Reject { get; set; }
    public string? Unavailable { get; set; }

    public Task<(PushOutcome? Outcome, string? Refusal)> PushAsAgentAsync(Guid agentId, IReadOnlyList<IncomingChange> incoming, CancellationToken ct)
    {
        if (Unavailable is not null)
        {
            return Task.FromResult<(PushOutcome?, string?)>((null, Unavailable));
        }

        Pushed.AddRange(incoming);
        if (Reject is not null)
        {
            return Task.FromResult<(PushOutcome?, string?)>((new PushOutcome([], [new PushRejection(incoming[0].ChangeId, Reject)], null, 0), null));
        }

        foreach (var change in incoming)
        {
            var groups = change.Change!.Groups!.ToDictionary(pair => pair.Key, pair => pair.Value);
            var row = reads.Entities.FirstOrDefault(e => e.AccountId == space && e.Kind == change.Change.Kind && e.EntityKey == change.Change.EntityKey);
            if (row is null)
            {
                reads.Entities.Add(new SyncEntityRow { AccountId = space, Kind = change.Change.Kind, EntityKey = change.Change.EntityKey, Groups = SyncJson.WriteGroups(groups) });
            }
            else
            {
                var merged = SyncJson.ReadGroups(row.Groups).ToDictionary(pair => pair.Key, pair => pair.Value);
                foreach (var (name, state) in groups)
                {
                    merged[name] = state;
                }

                row.Groups = SyncJson.WriteGroups(merged);
            }
        }

        return Task.FromResult<(PushOutcome?, string?)>((new PushOutcome([.. incoming.Select(c => c.ChangeId)], [], null, 1), null));
    }
}

public class AgentWorkServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeAgentWorkReads _reads = new();
    private readonly FakeAgentStore _agentStore = new();
    private readonly FakeClock _clock = new(T0);
    private readonly Guid _space = Guid.NewGuid();
    private readonly Guid _list = Guid.NewGuid();
    private readonly Guid _agent = Guid.NewGuid();
    private readonly FakeAgentPush _push;

    public AgentWorkServiceTests()
    {
        _push = new FakeAgentPush(_reads, _space);
        _reads.Agents.Add(new AgentRow { Id = _agent, OwnerAccountId = Guid.NewGuid(), Name = "Robin", CreatedAt = T0 });
        _reads.Members.Add(new SpaceMember
        {
            SpaceId = _space, MemberId = _agent, MemberKind = SpaceMember.AgentKind, Role = SpaceMember.AgentRole, DisplayName = "Robin",
        });
        _reads.Entities.Add(Row("space", _space.ToString("D"), G("settings", ("AgentsAllowed", 1L), ("AllowAgentsToClose", 0L)), G("name", ("Name", "Home"))));
        _reads.Entities.Add(Row("container", _list.ToString("D"), G("name", ("Name", "Inbox"))));
    }

    private static Hlc Device(long wall) => Hlc.Create(wall, 0, Guid.Parse("22222222-2222-2222-2222-222222222222"));

    private static KeyValuePair<string, SyncGroupState> G(string group, params (string Column, object? Value)[] values) =>
        new(group, new SyncGroupState(Device(1), new SyncGroupValues(values.ToDictionary(v => v.Column, v => v.Value))));

    private SyncEntityRow Row(string kind, string key, params KeyValuePair<string, SyncGroupState>[] groups) =>
        new() { AccountId = _space, Kind = kind, EntityKey = key, Groups = SyncJson.WriteGroups(new Dictionary<string, SyncGroupState>(groups)) };

    private AgentWorkService Service() => new(_reads, _push,
        new AgentService(_agentStore, _clock, new ServerChangeWriter(_agentStore, _clock, new SyncKindCatalog()), new SpaceMembershipCache(),
            new FakeSpaceNotifier(), new Chaos.Server.Auth.SharingOptions()),
        new ServerChangeWriter(_agentStore, _clock, new SyncKindCatalog()), _clock);

    [Before(Test)]
    public void Setup() => _agentStore.Streams.Add(new SyncStream { Id = _space, Kind = SyncStream.SpaceKind, SpaceId = _space, NextSeq = 1 });

    private string AddTask(string title, string? assignee = null)
    {
        var key = Guid.NewGuid().ToString("D");
        var row = Row("task", key, G("title", ("Title", title)), G("place", ("ContainerId", _list.ToString("D"))), G("status", ("Status", 0L)));
        _reads.Entities.Add(row);
        return key;
    }

    [Test]
    public async Task Spaces_lists_the_reachable_lists_and_refuses_a_missing_or_paused_agent()
    {
        var result = await Service().ListSpacesAsync(_agent, default);

        await Assert.That(result.Status).IsEqualTo(AgentToolStatus.Ok);
        await Assert.That(result.Spaces.Single().Name).IsEqualTo("Home");
        await Assert.That(result.Lists.Single().Name).IsEqualTo("Inbox");
        await Assert.That((await Service().ListSpacesAsync(Guid.NewGuid(), default)).Status).IsEqualTo(AgentToolStatus.NotFound);

        _reads.Agents[0].PausedAt = T0;
        await Assert.That((await Service().ListSpacesAsync(_agent, default)).Status).IsEqualTo(AgentToolStatus.Paused);
    }

    [Test]
    public async Task A_space_that_does_not_allow_agents_is_not_reachable()
    {
        _reads.Entities.RemoveAll(e => e.Kind == "space");
        _reads.Entities.Add(Row("space", _space.ToString("D"), G("settings", ("AgentsAllowed", 0L))));

        var result = await Service().ListSpacesAsync(_agent, default);

        await Assert.That(result.Spaces).IsEmpty();
    }

    [Test]
    public async Task Listing_tasks_filters_by_status_and_text()
    {
        AddTask("Buy milk");
        AddTask("Write report");

        var all = await Service().ListTasksAsync(_agent, null, null, null, null, null, 0, default);
        var found = await Service().ListTasksAsync(_agent, null, null, null, null, "report", 0, default);
        var badStatus = await Service().ListTasksAsync(_agent, null, "nonsense", null, null, null, 0, default);

        await Assert.That(all.Tasks.Count).IsEqualTo(2);
        await Assert.That(found.Tasks.Single().Title).IsEqualTo("Write report");
        await Assert.That(badStatus.Status).IsEqualTo(AgentToolStatus.Invalid);
    }

    [Test]
    public async Task Creating_a_task_pushes_the_task_then_its_subtasks_and_it_becomes_readable()
    {
        var created = await Service().CreateTaskAsync(_agent, _list.ToString("D"), " Plan trip ", "notes", "2026-12-20", null, 30, "high", ["Book flight", "Pack"], default);
        var read = await Service().GetTaskAsync(_agent, created.TaskId!, default);

        await Assert.That(created.Status).IsEqualTo(AgentToolStatus.Created);
        await Assert.That(_push.Pushed.Select(p => p.Change!.Kind)).IsEquivalentTo(new[] { "task", "subtask", "subtask" });
        await Assert.That(read.Status).IsEqualTo(AgentToolStatus.Ok);
        await Assert.That(read.Data!.Title).IsEqualTo("Plan trip");
        await Assert.That(read.Data.Subtasks.Select(s => s.Title)).IsEquivalentTo(new[] { "Book flight", "Pack" });
        await Assert.That(read.Priority).IsEqualTo("High");
    }

    [Test]
    public async Task Creating_a_task_validates_before_it_pushes()
    {
        var service = Service();

        var emptyTitle = await service.CreateTaskAsync(_agent, _list.ToString("D"), "  ", null, null, null, null, null, null, default);
        var badDate = await service.CreateTaskAsync(_agent, _list.ToString("D"), "x", null, "tomorrow", null, null, null, null, default);
        var foreignList = await service.CreateTaskAsync(_agent, Guid.NewGuid().ToString("D"), "x", null, null, null, null, null, null, default);

        await Assert.That(emptyTitle.Field).IsEqualTo("title");
        await Assert.That(badDate.Field).IsEqualTo("plannedDate");
        await Assert.That(foreignList.Status).IsEqualTo(AgentToolStatus.Forbidden);
        await Assert.That(_push.Pushed).IsEmpty();
    }

    [Test]
    public async Task A_refused_push_answers_a_status_code_for_the_rejection()
    {
        _push.Reject = SyncRejection.Forbidden;

        var result = await Service().CreateTaskAsync(_agent, _list.ToString("D"), "x", null, null, null, null, null, null, default);

        await Assert.That(result.Status).IsEqualTo(AgentToolStatus.Forbidden);
    }

    [Test]
    public async Task An_unavailable_agent_is_reported_as_paused_or_not_found()
    {
        _push.Unavailable = AgentToolStatus.Paused;
        var paused = await Service().CreateTaskAsync(_agent, _list.ToString("D"), "x", null, null, null, null, null, null, default);
        _push.Unavailable = SyncRejection.NotMember;
        var gone = await Service().CreateTaskAsync(_agent, _list.ToString("D"), "x", null, null, null, null, null, null, default);

        await Assert.That(paused.Status).IsEqualTo(AgentToolStatus.Paused);
        await Assert.That(gone.Status).IsEqualTo(AgentToolStatus.NotFound);
    }

    [Test]
    public async Task Updating_needs_the_claim_or_having_created_the_task()
    {
        var key = AddTask("Someone else's task");

        var refused = await Service().UpdateTaskAsync(_agent, key, "New title", null, null, null, null, null, null, default);
        _reads.Created.Add((_space, key, _agent));
        var allowed = await Service().UpdateTaskAsync(_agent, key, "New title", null, null, null, null, null, null, default);

        await Assert.That(refused.Status).IsEqualTo(AgentToolStatus.NotClaimant);
        await Assert.That(allowed.Status).IsEqualTo(AgentToolStatus.Ok);
        await Assert.That(_push.Pushed.Single().Change!.Groups!.ContainsKey("title")).IsTrue();
    }

    [Test]
    public async Task Closing_is_forbidden_unless_the_space_allows_agents_to_close()
    {
        var key = AddTask("Mine");
        _reads.Created.Add((_space, key, _agent));

        var done = await Service().UpdateTaskAsync(_agent, key, null, null, "done", null, null, null, null, default);
        var cancelled = await Service().UpdateTaskAsync(_agent, key, null, null, "cancelled", null, null, null, null, default);

        await Assert.That(done.Status).IsEqualTo(AgentToolStatus.Forbidden);
        await Assert.That(cancelled.Status).IsEqualTo(AgentToolStatus.Forbidden);
    }

    [Test]
    public async Task A_task_in_a_list_the_agent_cannot_reach_is_forbidden()
    {
        var other = Row("task", Guid.NewGuid().ToString("D"), G("title", ("Title", "Elsewhere")), G("place", ("ContainerId", Guid.NewGuid().ToString("D"))));
        _reads.Entities.Add(other);

        var result = await Service().GetTaskAsync(_agent, other.EntityKey, default);

        await Assert.That(result.Status).IsEqualTo(AgentToolStatus.Forbidden);
    }

    [Test]
    public async Task Writing_a_page_creates_it_and_a_second_write_replaces_it()
    {
        var created = await Service().WritePageAsync(_agent, "Notes", "# one", null, null, null, default);
        var replaced = await Service().WritePageAsync(_agent, "Notes v2", "# two", created.PageId, null, null, default);
        var read = await Service().ReadPageAsync(_agent, created.PageId, null, 0, default);

        await Assert.That(created.Status).IsEqualTo(AgentToolStatus.Created);
        await Assert.That(replaced.Status).IsEqualTo(AgentToolStatus.Ok);
        await Assert.That(read.Data!.Title).IsEqualTo("Notes v2");
        await Assert.That(read.Data.Markdown).IsEqualTo("# two");
    }

    [Test]
    public async Task Proposing_tasks_pushes_only_proposal_rows_and_refuses_too_many()
    {
        var ok = await Service().ProposeTasksAsync(_agent, [new ProposedTaskArgument("Call Sam")], null, null, default);
        var tooMany = await Service().ProposeTasksAsync(_agent, [.. Enumerable.Range(0, 21).Select(i => new ProposedTaskArgument($"t{i}"))], null, null, default);

        await Assert.That(ok.Status).IsEqualTo(AgentToolStatus.Created);
        await Assert.That(_push.Pushed.Single().Change!.Kind).IsEqualTo("task_proposal");
        await Assert.That(tooMany.Status).IsEqualTo(AgentToolStatus.Invalid);
    }
}
