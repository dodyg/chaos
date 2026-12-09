using System.Security.Cryptography;
using System.Text;
using Chaos.Server.Api;
using Chaos.Server.Auth;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Core.Tests;

/// <summary>An in-memory <see cref="ISpaceStore"/> that is also its own session. Rows are shared references, so a refusal must not mutate.</summary>
internal sealed class FakeSpaceStore : FakeSyncStreamStore, ISpaceStore, ISpaceSession
{
    public List<Account> Accounts { get; } = [];
    public List<SpaceMember> Members { get; } = [];
    public List<SpaceInvite> Invites { get; } = [];
    public List<AuditEvent> Audits { get; } = [];
    public int Commits { get; private set; }

    public Task<T> RunAsync<T>(Func<ISpaceSession, Task<T>> work, CancellationToken ct) => work(this);

    private SpaceMember? Person(Guid accountId, Guid spaceId) =>
        Members.FirstOrDefault(m => m.SpaceId == spaceId && m.AccountId == accountId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null);

    public Task<SpaceMember?> CurrentMemberAsync(Guid accountId, Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Streams.Any(s => s.Id == spaceId && s.DeletedAt is null) ? Person(accountId, spaceId) : null);

    public Task<List<MemberDto>> ListMembersAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.SpaceId == spaceId).OrderBy(m => m.JoinedAt)
            .Select(m => new MemberDto(m.MemberId, m.DisplayName, m.Role, m.MemberKind, m.JoinedAt, m.RemovedAt)).ToList());

    public Task<List<InviteDto>> ListInvitesAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Invites.Where(i => i.SpaceId == spaceId).OrderByDescending(i => i.CreatedAt)
            .Select(i => new InviteDto(i.Id, i.Email, i.Role, i.CreatedAt, i.ExpiresAt, i.MaxUses, i.Uses, i.RevokedAt)).ToList());

    public Task<string?> SpaceGroupsAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Entities.FirstOrDefault(e => e.AccountId == spaceId && e.Kind == "space")?.Groups);

    public Task RevokeInviteAsync(Guid inviteId, DateTimeOffset now, CancellationToken ct)
    {
        Invites.Single(i => i.Id == inviteId).RevokedAt = now;
        return Task.CompletedTask;
    }

    public Task<long> MembershipVersionAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Accounts.Single(a => a.Id == accountId).MembershipVersion);

    public Task<Account?> LockAccountAsync(Guid accountId, CancellationToken ct) => FindAccountAsync(accountId, ct);

    public Task<Account?> FindAccountAsync(Guid accountId, CancellationToken ct) => Task.FromResult(Accounts.FirstOrDefault(a => a.Id == accountId));

    public Task<SyncStream?> LockSpaceStreamAsync(Guid spaceId, StreamDeletion deletion, CancellationToken ct) =>
        Task.FromResult(Streams.FirstOrDefault(s => s.Id == spaceId && deletion switch
        {
            StreamDeletion.Deleted => s.DeletedAt is not null,
            StreamDeletion.NotDeleted => s.DeletedAt is null,
            _ => true,
        }));

    public Task<List<SyncStream>> LockStreamsAsync(Guid[] ids, CancellationToken ct) =>
        Task.FromResult(Streams.Where(s => ids.Contains(s.Id)).OrderBy(s => s.Id).ToList());

    public Task LockMembersAsync(Guid spaceId, CancellationToken ct) => Task.CompletedTask;

    public Task<SyncStream?> FindStreamAsync(Guid id, CancellationToken ct) => Task.FromResult(Streams.FirstOrDefault(s => s.Id == id));

    public void AddStream(SyncStream stream) => Streams.Add(stream);

    public void AddMember(SpaceMember member) => Members.Add(member);

    public void AddInvite(SpaceInvite invite) => Invites.Add(invite);

    public void AddAudit(AuditEvent audit) => Audits.Add(audit);

    public Task<SpaceMember?> FindMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Members.FirstOrDefault(m => m.SpaceId == spaceId && m.MemberId == memberId));

    public Task<SpaceMember?> FindLiveMemberAsync(Guid spaceId, Guid memberId, CancellationToken ct) =>
        Task.FromResult(Members.FirstOrDefault(m => m.SpaceId == spaceId && m.MemberId == memberId && m.RemovedAt is null));

    public Task<SpaceMember?> FindPersonAsync(Guid accountId, Guid spaceId, CancellationToken ct) => Task.FromResult(Person(accountId, spaceId));

    public Task<int> CountOwnedSpacesAsync(Guid accountId, CancellationToken ct) =>
        Task.FromResult(Members.Count(m => m.AccountId == accountId && m.Role == SpaceMember.OwnerRole && m.RemovedAt is null));

    public Task<int> CountLiveOwnersAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.Count(m => m.SpaceId == spaceId && m.Role == SpaceMember.OwnerRole && m.RemovedAt is null));

    public Task<int> CountLivePeopleAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.Count(m => m.SpaceId == spaceId && m.MemberKind == SpaceMember.PersonKind && m.RemovedAt is null));

    public Task<bool> GitHubLoginTakenAsync(Guid spaceId, Guid exceptMember, string loweredLogin, CancellationToken ct) =>
        Task.FromResult(Members.Any(m => m.SpaceId == spaceId && m.MemberId != exceptMember && m.RemovedAt is null
            && m.GitHubLogin?.ToLowerInvariant() == loweredLogin));

    public Task<int> CountOpenInvitesAsync(Guid spaceId, DateTimeOffset now, CancellationToken ct) =>
        Task.FromResult(Invites.Count(i => i.SpaceId == spaceId && i.RevokedAt is null && (i.ExpiresAt is null || i.ExpiresAt > now)
            && (i.MaxUses is null || i.Uses < i.MaxUses)));

    public Task<int> CountEmailInvitesSinceAsync(Guid accountId, DateTimeOffset since, CancellationToken ct) =>
        Task.FromResult(Invites.Count(i => i.Email is not null && i.CreatedAt >= since
            && Members.Any(m => m.SpaceId == i.SpaceId && m.MemberId == i.CreatedByMemberId && m.AccountId == accountId)));

    public Task<SpaceInvite?> FindInviteAsync(Guid spaceId, Guid inviteId, CancellationToken ct) =>
        Task.FromResult(Invites.FirstOrDefault(i => i.SpaceId == spaceId && i.Id == inviteId));

    public Task<SpaceInvite?> LockInviteByHashAsync(byte[] tokenHash, CancellationToken ct) =>
        Task.FromResult(Invites.FirstOrDefault(i => i.TokenHash.SequenceEqual(tokenHash)));

    public Task<List<Guid>> LiveMemberAccountsAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Members.Where(m => m.SpaceId == spaceId && m.RemovedAt is null && m.AccountId is not null).Select(m => m.AccountId!.Value).ToList());

    public Task<bool> HasLoginAsync(Guid accountId, string email, CancellationToken ct) => Task.FromResult(false);

    public Task<bool> ChangeLoggedAsync(Guid stream, Guid changeId, CancellationToken ct) =>
        Task.FromResult(Changes.Any(c => c.AccountId == stream && c.ChangeId == changeId));

    public Task<List<(Guid? ActorId, string Groups)>> SpaceWritesAsync(Guid spaceId, CancellationToken ct) =>
        Task.FromResult(Changes.Where(c => c.AccountId == spaceId && c.Kind == "space" && c.EntityKey == spaceId.ToString("D") && c.Op == "upsert")
            .OrderByDescending(c => c.Seq).Select(c => (c.ActorId, c.Groups)).ToList());

    public Task<SyncEntityRow?> FindLiveContainerAsync(Guid stream, string key, CancellationToken ct) =>
        Task.FromResult(Entities.FirstOrDefault(e => e.AccountId == stream && e.Kind == "container" && e.EntityKey == key
            && e.PurgedAt is null && e.MovedTo is null));

    public Task<List<SyncEntityRow>> LiveRowsAsync(Guid stream, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.AccountId == stream && e.PurgedAt is null && e.MovedTo is null).ToList());

    public Task<List<SyncEntityRow>> UnpurgedRowsAsync(Guid stream, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.AccountId == stream && e.PurgedAt is null).ToList());

    public Task<HashSet<string>> UnpurgedKeysAsync(Guid stream, CancellationToken ct) =>
        Task.FromResult(Entities.Where(e => e.AccountId == stream && e.PurgedAt is null).Select(e => e.EntityKey).ToHashSet());

    public Task BumpMembershipAsync(Guid accountId, CancellationToken ct)
    {
        Accounts.Single(a => a.Id == accountId).MembershipVersion++;
        return Task.CompletedTask;
    }

    public Task SaveAsync(CancellationToken ct) => Task.CompletedTask;

    public Task CommitAsync(CancellationToken ct)
    {
        Commits++;
        return Task.CompletedTask;
    }

    public List<AttachmentBlobBinding> Bindings { get; } = [];
    public List<BlobRow> Blobs { get; } = [];

    public Task<AttachmentBlobBinding?> FindBindingAsync(Guid stream, string attachmentId, CancellationToken ct) =>
        Task.FromResult(Bindings.FirstOrDefault(b => b.StreamId == stream && b.AttachmentId == attachmentId));

    public void RemoveBinding(AttachmentBlobBinding binding) => Bindings.Remove(binding);

    public void AddBinding(AttachmentBlobBinding binding) => Bindings.Add(binding);

    public Task<BlobRow?> FindBlobAsync(Guid stream, string sha256, CancellationToken ct) =>
        Task.FromResult(Blobs.FirstOrDefault(b => b.StreamId == stream && b.Sha256 == sha256));

    public void AddBlob(BlobRow blob) => Blobs.Add(blob);
}

internal sealed class FakeSpaceNotifier : IStreamNotifier, IMembershipNotifier
{
    public List<Guid> Streams { get; } = [];
    public List<(Guid Account, long Version)> Memberships { get; } = [];

    public Task NotifyAsync(Guid streamId, CancellationToken ct)
    {
        Streams.Add(streamId);
        return Task.CompletedTask;
    }

    public Task NotifyMembershipAsync(Guid accountId, long version, CancellationToken ct)
    {
        Memberships.Add((accountId, version));
        return Task.CompletedTask;
    }
}

internal sealed class FakeSpaceAgents : ISpaceAgents
{
    public Task<SpaceOperation<MemberDto>> RemoveFromSpaceAsync(SpaceMember remover, SpaceMember target, DateTimeOffset now, CancellationToken ct)
    {
        target.RemovedAt = now;
        return Task.FromResult(SpaceOperation<MemberDto>.Success(new(target.MemberId, target.DisplayName, target.Role, target.MemberKind, target.JoinedAt, now)));
    }
}

public class SpaceServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeSpaceStore _store = new();
    private readonly FakeSpaceNotifier _notifier = new();
    private readonly FakeMail _mail = new();
    private readonly FakeLog _log = new();
    private readonly FakeClock _clock = new(T0);
    private readonly SharingOptions _options = new();
    private readonly Account _owner = new() { Id = Guid.NewGuid(), PrimaryEmail = "owner@example.com", DisplayName = "Olive", ProfileId = Guid.NewGuid() };
    private readonly Account _guest = new() { Id = Guid.NewGuid(), PrimaryEmail = "guest@example.com", DisplayName = "Gus", ProfileId = Guid.NewGuid() };
    private readonly Guid _device = Guid.NewGuid();

    public SpaceServiceTests()
    {
        _store.Accounts.Add(_owner);
        _store.Accounts.Add(_guest);
    }

    private SpaceService Service() => new(_store, _clock, new ServerChangeWriter(_store, _clock, new SyncKindCatalog()),
        new SpaceMembershipCache(), _notifier, _notifier, _mail, _options, _log, new FakeSpaceAgents());

    private async Task<Guid> CreateSpaceAsync(string name = "Team")
    {
        var id = Guid.NewGuid();
        var result = await Service().CreateAsync(_owner.Id, new(id, name, null, null), _device, default);
        await Assert.That(result.Succeeded).IsTrue();
        return id;
    }

    private async Task<string> InviteTokenAsync(Guid space, CreateInviteRequest request)
    {
        var created = await Service().CreateInviteAsync(_owner.Id, _device, space, request, "https://chaos.example.com", default);
        await Assert.That(created.Succeeded).IsTrue();
        var link = created.Value!.Link
            ?? _mail.Sent.Last().Body.Split((char)10).Single(line => line.Contains("/invite/"));
        return link[(link.LastIndexOf('/') + 1)..];
    }

    [Test]
    public async Task Creating_a_space_makes_the_caller_its_owner_and_tells_devices()
    {
        var id = await CreateSpaceAsync();

        var member = _store.Members.Single();
        await Assert.That(member.Role).IsEqualTo(SpaceMember.OwnerRole);
        await Assert.That(member.MemberId).IsEqualTo(_owner.ProfileId!.Value);
        await Assert.That(_store.Streams.Single().Id).IsEqualTo(id);
        await Assert.That(_store.Commits).IsEqualTo(1);
        await Assert.That(_notifier.Streams).Contains(id);
        await Assert.That(_notifier.Memberships.Single().Account).IsEqualTo(_owner.Id);
        await Assert.That(_store.Audits.Single().Kind).IsEqualTo(AuditKinds.SpaceCreated);
        await Assert.That(_store.Entities.Any(e => e.Kind == "space" && e.AccountId == id)).IsTrue();
    }

    [Test]
    public async Task Creating_the_same_space_again_returns_it_and_a_stranger_cannot_take_the_id()
    {
        var id = await CreateSpaceAsync("Team");

        var again = await Service().CreateAsync(_owner.Id, new(id, "Team", null, null), _device, default);
        var stolen = await Service().CreateAsync(_guest.Id, new(id, "Team", null, null), _device, default);

        await Assert.That(again.Succeeded).IsTrue();
        await Assert.That(again.Value!.Name).IsEqualTo("Team");
        await Assert.That(stolen.Error).IsEqualTo("space-id-in-use");
    }

    [Test]
    public async Task The_space_limit_and_missing_name_are_refused()
    {
        _options.MaxSpacesPerAccount = 1;
        await CreateSpaceAsync();

        var over = await Service().CreateAsync(_owner.Id, new(Guid.NewGuid(), "Two", null, null), _device, default);
        var nameless = await Service().CreateAsync(_owner.Id, new(Guid.NewGuid(), " ", null, null), _device, default);

        await Assert.That(over.Error).IsEqualTo("space-limit");
        await Assert.That(nameless.Error).IsEqualTo("invalid-space");
    }

    [Test]
    public async Task Only_a_member_can_list_members()
    {
        var id = await CreateSpaceAsync();

        var mine = await Service().ListMembersAsync(_owner.Id, id, default);
        var theirs = await Service().ListMembersAsync(_guest.Id, id, default);

        await Assert.That(mine.Value!.Count).IsEqualTo(1);
        await Assert.That(theirs.Error).IsEqualTo(SyncRejection.NotMember);
    }

    [Test]
    public async Task An_email_invite_can_be_accepted_once_by_its_address_and_makes_a_member()
    {
        var id = await CreateSpaceAsync();
        var token = await InviteTokenAsync(id, new("guest@example.com", SpaceMember.EditorRole, null, 1));
        await Assert.That(_mail.Sent.Single().To).IsEqualTo("guest@example.com");

        var accepted = await Service().AcceptAsync(_guest.Id, _device, token, default);
        var second = await Service().AcceptAsync(_owner.Id, _device, token, default);

        await Assert.That(accepted.Succeeded).IsTrue();
        await Assert.That(accepted.Value!.Role).IsEqualTo(SpaceMember.EditorRole);
        await Assert.That(_store.Members.Count(m => m.SpaceId == id && m.RemovedAt is null)).IsEqualTo(2);
        await Assert.That(second.Succeeded).IsFalse();
    }

    [Test]
    public async Task An_invite_for_another_address_is_not_accepted()
    {
        var id = await CreateSpaceAsync();
        var token = await InviteTokenAsync(id, new("someone@example.com", SpaceMember.ViewerRole, null, null));

        var result = await Service().AcceptAsync(_guest.Id, _device, token, default);

        await Assert.That(result.Succeeded).IsFalse();
        await Assert.That(_store.Members.Count(m => m.SpaceId == id)).IsEqualTo(1);
    }

    [Test]
    public async Task A_failed_email_revokes_the_invite_and_logs_a_warning()
    {
        var id = await CreateSpaceAsync();
        _mail.Fail = true;

        var result = await Service().CreateInviteAsync(_owner.Id, _device, id,
            new("guest@example.com", SpaceMember.EditorRole, null, null), "https://chaos.example.com", default);

        await Assert.That(result.Succeeded).IsFalse();
        await Assert.That(_store.Invites.Single().RevokedAt).IsNotNull();
        await Assert.That(_log.Warnings.Count).IsEqualTo(1);
    }

    [Test]
    public async Task A_revoked_invite_cannot_be_accepted()
    {
        var id = await CreateSpaceAsync();
        var token = await InviteTokenAsync(id, new(null, SpaceMember.ViewerRole, null, null));

        var revoked = await Service().RevokeInviteAsync(_owner.Id, _device, id, _store.Invites.Single().Id, default);
        var result = await Service().AcceptAsync(_guest.Id, _device, token, default);

        await Assert.That(revoked.Succeeded).IsTrue();
        await Assert.That(result.Succeeded).IsFalse();
    }

    [Test]
    public async Task The_last_owner_cannot_be_demoted_or_leave()
    {
        var id = await CreateSpaceAsync();

        var demote = await Service().ChangeRoleAsync(_owner.Id, _device, id, _owner.ProfileId!.Value, SpaceMember.ViewerRole, default);
        var leave = await Service().RemoveCurrentAsync(_owner.Id, _device, id, default);

        await Assert.That(demote.Succeeded).IsFalse();
        await Assert.That(leave.Succeeded).IsFalse();
        await Assert.That(_store.Members.Single().Role).IsEqualTo(SpaceMember.OwnerRole);
    }

    [Test]
    public async Task An_owner_changes_a_role_and_removes_a_member()
    {
        var id = await CreateSpaceAsync();
        var token = await InviteTokenAsync(id, new(null, SpaceMember.ViewerRole, null, null));
        await Service().AcceptAsync(_guest.Id, _device, token, default);

        var promoted = await Service().ChangeRoleAsync(_owner.Id, _device, id, _guest.ProfileId!.Value, SpaceMember.EditorRole, default);
        var removed = await Service().RemoveAsync(_owner.Id, _device, id, _guest.ProfileId!.Value, default);

        await Assert.That(promoted.Value!.Role).IsEqualTo(SpaceMember.EditorRole);
        await Assert.That(removed.Succeeded).IsTrue();
        await Assert.That(_store.Members.Single(m => m.MemberId == _guest.ProfileId).RemovedAt).IsNotNull();
        await Assert.That(_notifier.Memberships.Any(n => n.Account == _guest.Id)).IsTrue();
    }

    [Test]
    public async Task A_deleted_space_can_be_restored_by_the_owner_who_deleted_it()
    {
        var id = await CreateSpaceAsync();

        var deleted = await Service().DeleteAsync(_owner.Id, _device, id, default);
        var stream = _store.Streams.Single();
        await Assert.That(deleted.Succeeded).IsTrue();
        await Assert.That(stream.DeletedAt).IsNotNull();
        await Assert.That(stream.PurgeAfter).IsNotNull();

        var restored = await Service().RestoreAsync(_owner.Id, _device, id, default);
        await Assert.That(restored.Succeeded).IsTrue();
        await Assert.That(stream.DeletedAt).IsNull();
    }

    [Test]
    public async Task Restoring_after_the_retention_period_is_refused()
    {
        var id = await CreateSpaceAsync();
        await Service().DeleteAsync(_owner.Id, _device, id, default);
        _clock.Now = _store.Streams.Single().PurgeAfter!.Value.AddMinutes(1);

        var restored = await Service().RestoreAsync(_owner.Id, _device, id, default);

        await Assert.That(restored.Error).IsEqualTo("restore-expired");
    }
}
