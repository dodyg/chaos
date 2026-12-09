using Chaos.Server.Api;
using Chaos.Server.Blobs;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

internal sealed class FakeAccountDeletionStore : FakeSyncStreamStore, IAccountDeletionStore, IAccountDeletionSession
{
    public List<Account> Accounts { get; } = [];
    public List<SpaceMember> Members { get; } = [];
    public List<BlobUploadRow> Uploads { get; } = [];
    public List<AuditEvent> Audits { get; } = [];

    public Task<AccountBrief?> BriefAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Accounts.Where(a => a.Id == accountId).Select(a => new AccountBrief(a.PrimaryEmail, a.ProfileId)).FirstOrDefault());

    public Task<T> RunAsync<T>(Func<IAccountDeletionSession, Task<T>> work, CancellationToken ct) => work(this);

    public Task<List<Guid>> MemberSpaceIdsAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.AccountId == accountId).Select(m => m.SpaceId).Distinct().Order().ToList());

    public Task LockSpacesAsync(Guid[] spaceIds, CancellationToken ct) => Task.CompletedTask;

    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

    public Task<List<SpaceMember>> PersonMembershipsAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind).OrderBy(m => m.SpaceId).ThenBy(m => m.MemberId).ToList());

    public Task<List<SpaceMember>> LivePeersAsync(Guid spaceId, Guid exceptAccount, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.SpaceId == spaceId && m.RemovedAt is null && m.AccountId != exceptAccount).ToList());

    public Task<List<StaleUpload>> UploadsInStreamAsync(Guid streamId, CancellationToken ct) =>
        Task.FromResult(Uploads.Where(u => u.StreamId == streamId).Select(u => new StaleUpload(u.AccountId, u.StreamId, u.Sha256)).ToList());

    public Task DeleteSpaceAsync(Guid spaceId, CancellationToken ct)
    {
        Streams.RemoveAll(s => s.Id == spaceId);
        Members.RemoveAll(m => m.SpaceId == spaceId);
        Entities.RemoveAll(e => e.AccountId == spaceId);
        return Task.CompletedTask;
    }

    public Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Entities.FirstOrDefault(e => e.AccountId == spaceId && e.Kind == "space")?.Groups);

    public Task RemoveAccountAsync(Account account, string primaryEmail, CancellationToken ct)
    {
        Streams.RemoveAll(s => s.Id == account.Id);
        Accounts.Remove(account);
        return Task.CompletedTask;
    }

    public void AddAudit(AuditEvent audit) => Audits.Add(audit);

    public Task<List<Guid>> LiveMemberAccountsAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.SpaceId == spaceId && m.RemovedAt is null && m.AccountId is not null).Select(m => m.AccountId!.Value).ToList());

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    public Task CommitAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class FakePublisher : IStreamPublisher
{
    public List<(Guid Space, long Seq, Guid[] Accounts)> Published { get; } = [];

    public Task PublishAsync(Guid spaceId, long seq, IReadOnlyList<Guid> accounts, CancellationToken ct)
    {
        Published.Add((spaceId, seq, [.. accounts]));
        return Task.CompletedTask;
    }
}

public class AccountDeletionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeAccountDeletionStore _store = new();
    private readonly FakePublisher _publisher = new();
    private readonly FakeClock _clock = new(T0);
    private readonly Account _me = new() { Id = Guid.NewGuid(), PrimaryEmail = "me@example.com", DisplayName = "Me", ProfileId = Guid.NewGuid() };
    private readonly Account _peer = new() { Id = Guid.NewGuid(), PrimaryEmail = "peer@example.com", DisplayName = "Peer", ProfileId = Guid.NewGuid() };
    private readonly Guid _device = Guid.NewGuid();

    public AccountDeletionTests()
    {
        _store.Accounts.Add(_me);
        _store.Accounts.Add(_peer);
        _store.Streams.Add(new SyncStream { Id = _me.Id, Kind = SyncStream.AccountKind, NextSeq = 1 });
    }

    private AccountDeletion Service()
    {
        var blobMeta = new FakeBlobMetaStore();
        var blobs = new BlobService(blobMeta, new FakeBlobBytes(), new FakeScanner(), new IdentityKeys(), new BlobOptions(),
            new Chaos.Server.Auth.LimitsOptions(), _clock, new FakeLog());
        var agents = new AgentService(new FakeAgentStore(), _clock, new ServerChangeWriter(_store, _clock, new SyncKindCatalog()),
            new SpaceMembershipCache(), new FakeSpaceNotifier(), new Chaos.Server.Auth.SharingOptions());
        return new AccountDeletion(_store, blobs, _clock, new ServerChangeWriter(_store, _clock, new SyncKindCatalog()), _publisher, agents);
    }

    private Guid AddSpace(string name, params (Account Who, short Role)[] members)
    {
        var id = Guid.NewGuid();
        _store.Streams.Add(new SyncStream { Id = id, Kind = SyncStream.SpaceKind, SpaceId = id, NextSeq = 3 });
        _store.Entities.Add(new SyncEntityRow
        {
            AccountId = id, Kind = "space", EntityKey = id.ToString("D"),
            Groups = SyncJson.WriteGroups(new Dictionary<string, SyncGroupState>
            {
                ["name"] = new(Hlc.Create(1, 0, Guid.NewGuid()), new SyncGroupValues(new Dictionary<string, object?> { ["Name"] = name })),
            }),
        });
        foreach (var (who, role) in members)
        {
            _store.Members.Add(new SpaceMember
            {
                SpaceId = id, MemberId = who.ProfileId!.Value, MemberKind = SpaceMember.PersonKind, AccountId = who.Id, Role = role, DisplayName = who.DisplayName!,
            });
        }

        return id;
    }

    [Test]
    public async Task An_unknown_account_is_not_deleted()
    {
        var result = await Service().DeleteAsync(Guid.NewGuid(), _device, default);

        await Assert.That(result.Deleted).IsFalse();
        await Assert.That(_store.Accounts.Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_space_only_the_account_belongs_to_goes_with_it()
    {
        var solo = AddSpace("Solo", (_me, SpaceMember.OwnerRole));

        var result = await Service().DeleteAsync(_me.Id, _device, default);

        await Assert.That(result.Deleted).IsTrue();
        await Assert.That(_store.Accounts.Any(a => a.Id == _me.Id)).IsFalse();
        await Assert.That(_store.Streams.Any(s => s.Id == solo)).IsFalse();
        await Assert.That(_store.Audits.Single().Kind).IsEqualTo(AuditKinds.AccountDeleted);
    }

    [Test]
    public async Task The_only_owner_of_a_shared_space_must_transfer_it_first()
    {
        AddSpace("Team", (_me, SpaceMember.OwnerRole), (_peer, SpaceMember.EditorRole));

        var result = await Service().DeleteAsync(_me.Id, _device, default);

        await Assert.That(result.Deleted).IsFalse();
        await Assert.That(result.TransferFirst.Single()).IsEqualTo("Team");
        await Assert.That(_store.Accounts.Any(a => a.Id == _me.Id)).IsTrue();
        await Assert.That(_store.Audits.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_member_of_a_shared_space_stays_behind_as_a_former_member_and_peers_are_told()
    {
        var space = AddSpace("Team", (_me, SpaceMember.EditorRole), (_peer, SpaceMember.OwnerRole));

        var result = await Service().DeleteAsync(_me.Id, _device, default);

        await Assert.That(result.Deleted).IsTrue();
        var row = _store.Members.Single(m => m.SpaceId == space && m.MemberId == _me.ProfileId);
        await Assert.That(row.DisplayName).IsEqualTo("Former member");
        await Assert.That(row.AccountId).IsNull();
        await Assert.That(row.RemovedAt).IsNotNull();
        await Assert.That(_store.Changes.Any(c => c.Kind == "space_member" && c.AccountId == space)).IsTrue();
        var published = _publisher.Published.Single();
        await Assert.That(published.Space).IsEqualTo(space);
        await Assert.That(published.Accounts).Contains(_peer.Id);
    }
}
