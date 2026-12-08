using Chaos.Server.Blobs;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Api;

/// <summary>Deletes private account data while retaining a content-free former-member row in shared spaces.</summary>
public sealed class AccountDeletion(
    IAccountDeletionStore store,
    BlobService blobs,
    TimeProvider clock,
    ServerChangeWriter changes,
    IStreamPublisher publisher,
    AgentService agents)
{
    public async Task<AccountDeletionResult> DeleteAsync(Guid accountId, Guid deviceId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var account = await store.BriefAsync(accountId, ct);
        if (account is null)
        {
            return new(false, []);
        }

        var discardedUploads = new List<StaleUpload>();
        var blockedSpaces = await store.RunAsync(async db =>
        {
            discardedUploads.Clear();
            var memberSpaceIds = await db.MemberSpaceIdsAsync(accountId, ct);
            if (memberSpaceIds.Count > 0)
            {
                await db.LockSpacesAsync([.. memberSpaceIds], ct);
            }
            var locked = await db.LockAccountAsync(accountId, ct);
            if (locked is null)
            {
                return new List<string>();
            }
            // The account's agents go with it, out of every space; their member rows are not the person's.
            await agents.RemoveOwnedAsync(accountId, now, ct);
            var allMembers = await db.PersonMembershipsAsync(accountId, ct);
            var blocked = new List<string>();
            foreach (var ownedSpace in allMembers.Where(m => m.RemovedAt == null && m.Role == SpaceMember.OwnerRole))
            {
                var peers = await db.LivePeersAsync(ownedSpace.SpaceId, accountId, ct);
                if (peers.Count > 0 && !peers.Any(p => p.Role == SpaceMember.OwnerRole))
                {
                    blocked.Add(await SpaceNameAsync(db, ownedSpace.SpaceId, ct));
                }
            }
            if (blocked.Count > 0)
            {
                return blocked;
            }

            var fanOut = new HashSet<(Guid SpaceId, long Seq)>();
            foreach (var member in allMembers)
            {
                var peers = member.RemovedAt is null ? await db.LivePeersAsync(member.SpaceId, accountId, ct) : [];
                if (member.RemovedAt is null && peers.Count == 0)
                {
                    discardedUploads.AddRange(await db.UploadsInStreamAsync(member.SpaceId, ct));
                    await db.DeleteSpaceAsync(member.SpaceId, ct);
                    continue;
                }

                if (member.Role == SpaceMember.OwnerRole && member.AccountId is { } leaving)
                {
                    // Before the devices go with the account: a runner on one of them no longer exists.
                    await changes.ClearGitHubRunnerAsync(member.SpaceId, member.MemberId, leaving, ct);
                }

                member.RemovedAt ??= now;
                member.DisplayName = "Former member";
                member.GitHubLogin = null;
                member.AccountId = null;
                var stream = await db.StreamAsync(member.SpaceId, ct);
                var key = NameBasedId.Create($"spacemember:{member.SpaceId:D}:{member.MemberId:D}").ToString("D");
                var hlc = await changes.NextHlcAsync(member.SpaceId, "space_member", key, ct);
                await changes.AppendAsync(member.SpaceId, member.MemberId,
                    SyncChange.Upsert(Guid.NewGuid().ToString("D"), "space_member", key,
                        new Dictionary<string, SyncGroupState>
                        {
                            ["profile"] = new(hlc, new SyncGroupValues(new Dictionary<string, object?>
                            {
                                ["DisplayName"] = member.DisplayName, ["GitHubLogin"] = member.GitHubLogin,
                            })),
                            ["state"] = new(hlc, new SyncGroupValues(new Dictionary<string, object?>
                            {
                                ["RemovedAtUtc"] = member.RemovedAt.Value.UtcDateTime.ToString("o"),
                            })),
                        }), ct);
                await changes.TombstoneAssignmentsAsync(member.SpaceId, member.MemberId, member.MemberId, now, ct);
                fanOut.Add((member.SpaceId, stream.NextSeq - 1));
            }

            await db.RemoveAccountAsync(locked, account.PrimaryEmail, ct);
            db.AddAudit(new AuditEvent { AccountId = accountId, Kind = AuditKinds.AccountDeleted, At = now, DeviceId = deviceId });
            await db.SaveAsync(ct);
            await db.CommitAsync(ct);
            foreach (var (spaceId, seq) in fanOut)
            {
                await publisher.PublishAsync(spaceId, seq, await db.LiveMemberAccountsAsync(spaceId, ct), ct);
            }
            return new List<string>();
        }, ct);

        if (blockedSpaces.Count > 0)
        {
            return new(false, blockedSpaces.Distinct(StringComparer.Ordinal).Order().ToList());
        }
        await blobs.DeleteAccountObjectsAsync(accountId, ct);
        foreach (var upload in discardedUploads)
        {
            await blobs.DeleteUploadPartsAsync(upload.AccountId, upload.StreamId, upload.Sha256, ct);
        }
        return new(true, []);
    }

    private static async Task<string> SpaceNameAsync(IAccountDeletionSession db, Guid spaceId, CancellationToken ct)
    {
        var groups = await db.SpaceGroupsAsync(spaceId, ct);
        return groups is null ? "Shared space" : SyncJson.ReadGroups(groups).GetValueOrDefault("name")?
            .Values.Values.GetValueOrDefault("Name")?.ToString() ?? "Shared space";
    }
}
