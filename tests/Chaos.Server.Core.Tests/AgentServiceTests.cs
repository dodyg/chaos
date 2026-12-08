using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

/// <summary>An in-memory <see cref="IAgentStore"/> that is also its own (ambient) session.</summary>
internal sealed class FakeAgentStore : FakeSyncStreamStore, IAgentStore, IAgentSession
{
    public List<Account> Accounts { get; } = [];
    public List<AgentRow> Agents { get; } = [];
    public List<SpaceMember> Members { get; } = [];
    public List<AuditEvent> Audits { get; } = [];

    public IAgentSession Ambient => this;

    public Task<T> RunAsync<T>(Func<IAgentSession, Task<T>> work, CancellationToken ct) => work(this);

    public Task<long?> MembershipVersionAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult<long?>(Accounts.FirstOrDefault(a => a.Id == accountId)?.MembershipVersion);

    public Task<IReadOnlyDictionary<Guid, short>> MemberRolesAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<Guid, short>>(Members
            .Where(m => m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null
                && Streams.Any(s => s.Id == m.SpaceId && s.DeletedAt is null))
            .ToDictionary(m => m.SpaceId, m => m.Role));

    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

    public Task<int> CountOwnedAgentsAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Agents.Count(a => a.OwnerAccountId == accountId && a.RemovedAt is null));

    public void AddAgent(AgentRow agent) => Agents.Add(agent);

    public void AddAudit(AuditEvent audit) => Audits.Add(audit);

    public void AddMember(SpaceMember member) => Members.Add(member);

    public Task<List<AgentRow>> OwnedAgentsAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Agents.Where(a => a.OwnerAccountId == accountId && a.RemovedAt is null).OrderBy(a => a.Name).ThenBy(a => a.Id).ToList());

    public Task<List<AgentRow>> OwnedAgentsTrackedAsync(Guid accountId, CancellationToken ct) => OwnedAgentsAsync(accountId, ct);

    public Task<List<AgentRow>> AgentsOfAccountsAsync(Guid[] accounts, CancellationToken ct) =>
        Task.FromResult(Agents.Where(a => a.RemovedAt is null && accounts.Contains(a.OwnerAccountId)).OrderBy(a => a.Name).ThenBy(a => a.Id).ToList());

    public Task<AgentRow?> FindLiveAgentAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Agents.FirstOrDefault(a => a.Id == agentId && a.RemovedAt is null));

    public Task<AgentRow?> FindAgentAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Agents.FirstOrDefault(a => a.Id == agentId));

    public Task<AgentRow?> ReadAgentAsync(Guid agentId, CancellationToken ct) => FindAgentAsync(agentId, ct);

    public Task<AgentRow?> LockAgentAsync(Guid agentId, CancellationToken ct) => FindAgentAsync(agentId, ct);

    public Task<string?> AgentNameAsync(Guid agentId, CancellationToken ct) => Task.FromResult(Agents.FirstOrDefault(a => a.Id == agentId)?.Name);

    public Task<List<SpaceMember>> LiveAgentMembershipsAsync(Guid[] agentIds, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.MemberKind == SpaceMember.AgentKind && m.RemovedAt is null && agentIds.Contains(m.MemberId)).ToList());

    public Task<List<SpaceMember>> AgentMemberRowsAsync(Guid spaceId, Guid[] agentIds, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.AgentKind && agentIds.Contains(m.MemberId)).ToList());

    public Task<List<SpaceMember>> LiveAgentMembershipsTrackedAsync(Guid agentId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt is null).ToList());

    public Task<List<Guid>> LiveAgentSpacesAsync(Guid agentId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt is null).Select(m => m.SpaceId).ToList());

    public Task<List<Guid>> AgentSpacesEverAsync(Guid agentId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.MemberId == agentId && m.MemberKind == SpaceMember.AgentKind).Select(m => m.SpaceId).Distinct().ToList());

    public Task<bool> IsLiveSpaceAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Streams.Any(s => s.Id == spaceId && s.Kind == SyncStream.SpaceKind && s.DeletedAt is null));

    public Task<bool> IsLiveStreamAsync(Guid streamId, CancellationToken ct) => Task.FromResult(Streams.Any(s => s.Id == streamId && s.DeletedAt is null));

    public Task LockStreamAsync(Guid streamId, CancellationToken ct) => Task.CompletedTask;

    public Task<SyncStream?> LockLiveStreamAsync(Guid streamId, CancellationToken ct) => Task.FromResult(Streams.FirstOrDefault(s => s.Id == streamId && s.DeletedAt is null));

    public Task LockMembersAsync(Guid spaceId, CancellationToken ct) => Task.CompletedTask;

    public Task<SpaceMember?> FindLivePersonAsync(Guid accountId, Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.FirstOrDefault(m => m.SpaceId == spaceId && m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null));

    public Task<SpaceMember?> FindMemberRowAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Members.FirstOrDefault(m => m.SpaceId == spaceId && m.MemberId == memberId));

    public Task<SpaceMember?> FindLiveMemberOfKindAsync(Guid spaceId, Guid memberId, short kind, CancellationToken ct) =>
        Task.FromResult(Members.FirstOrDefault(m => m.SpaceId == spaceId && m.MemberId == memberId && m.MemberKind == kind && m.RemovedAt is null));

    public Task<bool> IsLiveMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Members.Any(m => m.SpaceId == spaceId && m.MemberId == memberId && m.RemovedAt is null));

    public Task<int> CountLiveAgentMembersAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.Count(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.AgentKind && m.RemovedAt is null));

    public Task<List<(string DisplayName, Guid AccountId)>> SpacePeopleAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null && m.AccountId is not null)
            .Select(m => (m.DisplayName, m.AccountId!.Value)).ToList());

    public Task<int> CountLiveContainersAsync(Guid spaceId, string[] keys, CancellationToken ct) =>
        Task.FromResult(Entities.Count(e => e.AccountId == spaceId && e.Kind == "container" && e.PurgedAt is null && e.MovedTo is null && keys.Contains(e.EntityKey)));

    public Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Entities.FirstOrDefault(e => e.AccountId == spaceId && e.Kind == "space" && e.PurgedAt is null)?.Groups);

    public Task<List<Guid>> TaskStreamsAsync(IReadOnlyList<Guid> candidates, string taskId, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => candidates.Contains(e.AccountId) && e.Kind == "task" && e.EntityKey == taskId && e.PurgedAt is null && e.MovedTo is null)
            .Select(e => e.AccountId).Distinct().ToList());

    public Task<bool> TaskInAnySpaceAsync(string taskId, CancellationToken ct) =>
        Task.FromResult(Entities.Any(e => e.Kind == "task" && e.EntityKey == taskId && e.PurgedAt is null && e.MovedTo is null
            && Streams.Any(s => s.Id == e.AccountId && s.Kind == SyncStream.SpaceKind)));

    private static string? ClaimedBy(SyncEntityRow e) =>
        SyncJson.ReadGroups(e.Groups).GetValueOrDefault("claim")?.Values.Values.GetValueOrDefault("ClaimedById") as string;

    public Task<List<string>> ClaimedTasksAsync(Guid streamId, string actor, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.AccountId == streamId && e.Kind == "task" && e.PurgedAt is null && e.MovedTo is null && ClaimedBy(e) == actor)
            .Select(e => e.EntityKey).ToList());

    public Task<List<ExpiredClaim>> ClaimedTaskCandidatesAsync(CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.Kind == "task" && e.PurgedAt is null && e.MovedTo is null && ClaimedBy(e) is not null
                && Streams.Any(s => s.Id == e.AccountId && s.Kind == SyncStream.SpaceKind && s.DeletedAt is null))
            .Select(e => new ExpiredClaim(e.AccountId, e.EntityKey,
                SyncJson.ReadGroups(e.Groups)["claim"].Values.Values.GetValueOrDefault("ClaimExpiresAtUtc") as string)).ToList());

    public Task<bool> StateBasedOnAsync(Guid streamId, string stateKey, long status, CancellationToken ct) => Task.FromResult(false);

    public Task<SyncEntityRow?> ActiveIssueLinkAsync(Guid streamId, string taskId, CancellationToken ct) => Task.FromResult<SyncEntityRow?>(null);

    public Task<string?> MemberNameAsync(Guid streamId, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Members.FirstOrDefault(m => m.SpaceId == streamId && m.MemberId == memberId)?.DisplayName);

    public Task<Guid> ProfileIdAsync(Guid accountId, CancellationToken ct) => Task.FromResult(Accounts.Single(a => a.Id == accountId).ProfileId!.Value);

    public Task<List<SyncChangeRow>> AgentChangesAsync(Guid spaceId, Guid agentId, DateTimeOffset since, CancellationToken ct) =>
        Task.FromResult(Changes.Where(c => c.AccountId == spaceId && c.ActorId == agentId && c.CreatedAt >= since && c.Op == "upsert").OrderBy(c => c.Seq).ToList());

    public Task<bool> ChangeBeforeExistsAsync(Guid spaceId, string kind, string key, long seq, CancellationToken ct) =>
        Task.FromResult(Changes.Any(c => c.AccountId == spaceId && c.Kind == kind && c.EntityKey == key && c.Seq < seq));

    public Task<bool> ChangeAfterExistsAsync(Guid spaceId, string kind, string key, long seq, CancellationToken ct) =>
        Task.FromResult(Changes.Any(c => c.AccountId == spaceId && c.Kind == kind && c.EntityKey == key && c.Seq > seq));

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;
}

public class AgentServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeAgentStore _store = new();
    private readonly FakeSpaceNotifier _notifier = new();
    private readonly FakeClock _clock = new(T0);
    private readonly Account _owner = new() { Id = Guid.NewGuid(), PrimaryEmail = "owner@example.com", DisplayName = "Olive", ProfileId = Guid.NewGuid() };
    private readonly Guid _space = Guid.NewGuid();
    private readonly Guid _device = Guid.NewGuid();
    private readonly string _task = Guid.NewGuid().ToString("D");

    public AgentServiceTests()
    {
        _store.Accounts.Add(_owner);
        _store.Streams.Add(new SyncStream { Id = _space, Kind = SyncStream.SpaceKind, SpaceId = _space, NextSeq = 1 });
        _store.Members.Add(new SpaceMember
        {
            SpaceId = _space, MemberId = _owner.ProfileId!.Value, MemberKind = SpaceMember.PersonKind, AccountId = _owner.Id,
            Role = SpaceMember.OwnerRole, DisplayName = "Olive",
        });
        SetSettings(agentsAllowed: true);
        _store.Entities.Add(new SyncEntityRow
        {
            AccountId = _space, Kind = "task", EntityKey = _task,
            Groups = SyncJson.WriteGroups(new Dictionary<string, SyncGroupState>
            {
                ["status"] = new(Device(1), new SyncGroupValues(new Dictionary<string, object?> { ["Status"] = 0L, ["CustomStateId"] = null })),
            }),
        });
    }

    private static Hlc Device(long wall) => Hlc.Create(wall, 0, Guid.Parse("22222222-2222-2222-2222-222222222222"));

    private void SetSettings(bool agentsAllowed)
    {
        _store.Entities.RemoveAll(e => e.Kind == "space");
        _store.Entities.Add(new SyncEntityRow
        {
            AccountId = _space, Kind = "space", EntityKey = _space.ToString("D"),
            Groups = SyncJson.WriteGroups(new Dictionary<string, SyncGroupState>
            {
                ["settings"] = new(Device(1), new SyncGroupValues(new Dictionary<string, object?> { ["AgentsAllowed"] = agentsAllowed ? 1L : 0L })),
            }),
        });
    }

    private AgentService Service() => new(_store, _clock, new ServerChangeWriter(_store, _clock, new SyncKindCatalog()),
        new SpaceMembershipCache(), _notifier, new Chaos.Server.Auth.SharingOptions());

    private async Task<Guid> AddAgentAsync()
    {
        var created = await Service().CreateAsync(_owner.Id, _device, new("Robo"), default);
        await Assert.That(created.Succeeded).IsTrue();
        var added = await Service().AddToSpaceAsync(_owner.Id, _device, _space, new(created.Value!.Id, null), default);
        await Assert.That(added.Succeeded).IsTrue();
        return created.Value.Id;
    }

    private SyncEntityRow Task() => _store.Entities.Single(e => e.Kind == "task");

    private object? Claim(string field) => SyncJson.ReadGroups(Task().Groups).GetValueOrDefault("claim")?.Values.Values.GetValueOrDefault(field);

    [Test]
    public async Task An_agent_needs_a_name_and_is_limited_per_person()
    {
        var blank = await Service().CreateAsync(_owner.Id, _device, new(" "), default);
        await Assert.That(blank.Error).IsEqualTo("invalid-agent");

        for (var i = 0; i < AgentLimits.MaxAgentsPerPerson; i++)
        {
            await Assert.That((await Service().CreateAsync(_owner.Id, _device, new($"A{i}"), default)).Succeeded).IsTrue();
        }

        var over = await Service().CreateAsync(_owner.Id, _device, new("One more"), default);
        await Assert.That(over.Error).IsEqualTo("agent-limit");
    }

    [Test]
    public async Task Adding_to_a_space_needs_agents_turned_on()
    {
        var created = await Service().CreateAsync(_owner.Id, _device, new("Robo"), default);
        SetSettings(agentsAllowed: false);

        var refused = await Service().AddToSpaceAsync(_owner.Id, _device, _space, new(created.Value!.Id, null), default);

        await Assert.That(refused.Error).IsEqualTo("agents-disabled");
        await Assert.That(_store.Members.Count).IsEqualTo(1);
    }

    [Test]
    public async Task An_owner_adds_their_agent_with_the_agent_role_and_a_second_add_is_refused()
    {
        var agent = await AddAgentAsync();

        var member = _store.Members.Single(m => m.MemberId == agent);
        await Assert.That(member.Role).IsEqualTo(SpaceMember.AgentRole);
        await Assert.That(_store.Changes.Any(c => c.Kind == "space_member")).IsTrue();

        var again = await Service().AddToSpaceAsync(_owner.Id, _device, _space, new(agent, null), default);
        await Assert.That(again.Error).IsEqualTo("agent-already-member");
    }

    [Test]
    public async Task A_person_claims_and_a_second_claim_by_an_agent_is_refused()
    {
        var agent = await AddAgentAsync();

        var claimed = await Service().PersonClaimAsync(_owner.Id, _task, ClaimAction.Claim, default);
        var other = await Service().AgentClaimAsync(agent, _task, ClaimAction.Claim, default);

        await Assert.That(claimed.Succeeded).IsTrue();
        await Assert.That(Claim("ClaimedById")).IsEqualTo($"person:{_owner.ProfileId:D}");
        await Assert.That(other.Error).IsEqualTo(AgentToolStatus.AlreadyClaimed);
        await Assert.That(_notifier.Streams).Contains(_space);
    }

    [Test]
    public async Task Release_clears_the_claim_and_puts_the_task_back_to_not_started()
    {
        await Service().PersonClaimAsync(_owner.Id, _task, ClaimAction.Claim, default);
        var status = SyncJson.ReadGroups(Task().Groups)["status"].Values.Values["Status"];
        await Assert.That(status).IsEqualTo(TaskStatuses.InProgress);

        var released = await Service().PersonClaimAsync(_owner.Id, _task, ClaimAction.Release, default);

        await Assert.That(released.Succeeded).IsTrue();
        await Assert.That(Claim("ClaimedById")).IsNull();
        await Assert.That(SyncJson.ReadGroups(Task().Groups)["status"].Values.Values["Status"]).IsEqualTo(TaskStatuses.NotStarted);
    }

    [Test]
    public async Task A_paused_agent_cannot_claim_and_pausing_releases_its_claims()
    {
        var agent = await AddAgentAsync();
        var claim = await Service().AgentClaimAsync(agent, _task, ClaimAction.Claim, default);
        await Assert.That(claim.Error).IsNull();

        var paused = await Service().SetPausedAsync(_owner.Id, _device, agent, true, null, default);
        var after = await Service().AgentClaimAsync(agent, _task, ClaimAction.Claim, default);

        await Assert.That(paused.Succeeded).IsTrue();
        await Assert.That(Claim("ClaimedById")).IsNull();
        await Assert.That(after.Error).IsEqualTo(AgentToolStatus.Paused);
    }

    [Test]
    public async Task The_expiry_sweep_releases_only_claims_whose_time_has_run_out()
    {
        await Service().PersonClaimAsync(_owner.Id, _task, ClaimAction.Claim, default);

        var early = await Service().ExpireDueAsync(default);
        await Assert.That(early).IsEqualTo(0);
        await Assert.That(Claim("ClaimedById")).IsNotNull();

        _clock.Now = T0.AddHours(3);
        var late = await Service().ExpireDueAsync(default);

        await Assert.That(late).IsEqualTo(1);
        await Assert.That(Claim("ClaimedById")).IsNull();
        await Assert.That(_store.Entities.Any(e => e.Kind == "diary_entry")).IsTrue();
    }

    [Test]
    public async Task Removing_an_agent_takes_it_out_of_its_spaces()
    {
        var agent = await AddAgentAsync();

        var removed = await Service().RemoveAsync(_owner.Id, _device, agent, default);

        await Assert.That(removed.Succeeded).IsTrue();
        await Assert.That(_store.Agents.Single().RemovedAt).IsNotNull();
        await Assert.That(_store.Members.Single(m => m.MemberId == agent).RemovedAt).IsNotNull();
        var list = await Service().ListAsync(_owner.Id, default);
        await Assert.That(list.Value!.Count).IsEqualTo(0);
    }
}
