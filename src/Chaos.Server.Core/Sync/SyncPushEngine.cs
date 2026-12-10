using System.Text;
using System.Text.Json;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server.Sync;

/// <summary>
/// The merge engine behind every push: validates, routes, permission-checks and merges each change into its stream inside
/// one unit of work (PLAN2 7.12, PLAN3 8.4). Storage, locking, the transaction and notification are ports.
/// </summary>
public sealed class SyncPushEngine(ISyncPushStore store, IStreamNotifier notifier, TimeProvider clock, SyncOptions options,
    SyncKindCatalog kinds, SpaceMembershipCache memberships)
{
    internal async Task<(PushOutcome? Outcome, string? Refusal)> PushCoreAsync(Guid accountId, Guid deviceId, int clientSchema,
        int protocolVersion, Guid? agentId, Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct)
    {
        var result = await store.RunAsync(session => new PushRun(session, clock, options, kinds, memberships)
            .RunAsync(accountId, deviceId, clientSchema, protocolVersion, agentId, prepare, ct), ct);

        if (result.Outcome is { Streams: not null } outcome)
        {
            foreach (var stream in outcome.Streams.Where(pair => outcome.Accepted.Contains(pair.Key)).Select(pair => pair.Value).Distinct())
            {
                await notifier.NotifyAsync(stream, CancellationToken.None);
            }
        }

        return result;
    }

    internal static bool AllowsOwnerWrite(short role) => role == SpaceMember.OwnerRole;

    private sealed class PushRun(ISyncPushSession db, TimeProvider clock, SyncOptions options, SyncKindCatalog kinds, SpaceMembershipCache memberships)
    {
        public async Task<(PushOutcome? Outcome, string? Refusal)> RunAsync(Guid accountId, Guid deviceId, int clientSchema,
            int protocolVersion, Guid? agentId, Func<Account, CancellationToken, Task<PreparedPush>> prepare, CancellationToken ct)
        {
        AgentRow? agent = null;
        if (agentId is { } writer)
        {
            agent = await db.LockAgentAsync(writer, ct);
            if (agent is null || agent.RemovedAt is not null)
            {
                return (null, SyncRejection.NotMember);
            }

            if (agent.PausedAt is not null)
            {
                return (null, AgentToolStatus.Paused);
            }

            accountId = agent.OwnerAccountId;
        }

        var account = await db.LockAccountAsync(accountId, ct);
        if (account is null || account.DeletedAt is not null)
        {
            return (null, "account-unavailable");
        }

        var readable = await memberships.GetAsync(db, account.Id, ct);
        var streamIds = agentId is { } member
            ? await db.AgentSpacesAsync(member, ct)
            : readable.Roles.Keys.Append(accountId).Distinct().ToArray();
        var streams = await db.LockStreamsAsync(streamIds, ct);
        var prepared = await prepare(account, ct);
        if (prepared.Refusal is not null)
        {
            return (null, prepared.Refusal);
        }

        await db.PrefetchAsync(streamIds,
            [.. prepared.Changes.Where(entry => entry.Change is not null).Select(entry => (entry.Change!.Kind, entry.Change.EntityKey)).Distinct()],
            [.. prepared.Changes.Select(entry => Guid.TryParse(entry.ChangeId, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct()], ct);

        var accepted = new List<string>();
        var rejected = new List<PushRejection>();
        var acceptedStreams = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var changedOccurrences = new HashSet<(Guid Stream, string Key)>();
        Hlc? highest = null;
        var now = clock.GetUtcNow();
        var tooOld = clientSchema < options.MinClientSchema;

        foreach (var entry in prepared.Changes.OrderBy(entry =>
            entry.Change is { } change
                ? (change.Op == SyncOp.Purge ? 10_000 : 0)
                    + (change.Op == SyncOp.Purge
                        ? -(kinds.Find(change.Kind)?.ApplyOrder ?? 0)
                        : kinds.Find(change.Kind)?.ApplyOrder ?? int.MaxValue)
                : int.MaxValue))
        {
            if (entry.Change is not { } change || !Guid.TryParse(entry.ChangeId, out var changeId))
            {
                rejected.Add(new(entry.ChangeId, entry.Rejection ?? SyncRejection.Invalid));
                continue;
            }

            if (tooOld)
            {
                rejected.Add(new(entry.ChangeId, SyncRejection.SchemaTooOld));
                continue;
            }

            var replayStream = await db.LoggedStreamAsync(streamIds, changeId, ct);
            if (replayStream is { } replayed)
            {
                if (protocolVersion == SyncProtocol.Version1 && replayed != accountId)
                {
                    rejected.Add(new(entry.ChangeId, SyncRejection.SchemaTooOld));
                }
                else
                {
                    accepted.Add(entry.ChangeId);
                    acceptedStreams[entry.ChangeId] = replayed;
                }
                continue;
            }

            if (Validate(change, clientSchema) is { } validation)
            {
                rejected.Add(new(entry.ChangeId, validation));
                continue;
            }
            change = change with
            {
                Groups = change.Groups.Where(pair => kinds.Find(change.Kind)!.Group(pair.Key)!.Since <= clientSchema)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            };
            if (change.Op != SyncOp.Purge && change.Groups.Count == 0)
            {
                rejected.Add(new(entry.ChangeId, SyncRejection.Invalid));
                continue;
            }

            var kind = kinds.Find(change.Kind)!;
            var route = await RouteAsync(account, kind, change, streamIds, ct);
            if (route.Rejection is { } routeRejection)
            {
                rejected.Add(new(entry.ChangeId,
                    protocolVersion == SyncProtocol.Version1 && routeRejection == SyncRejection.NotMember
                        ? SyncRejection.SchemaTooOld
                        : routeRejection));
                continue;
            }

            if (protocolVersion == SyncProtocol.Version1 && route.StreamId != accountId)
            {
                rejected.Add(new(entry.ChangeId, SyncRejection.SchemaTooOld));
                continue;
            }

            var stream = streams.GetValueOrDefault(route.StreamId);
            if (stream is null || stream.DeletedAt is not null)
            {
                rejected.Add(new(entry.ChangeId, SyncRejection.NotMember));
                continue;
            }

            if (agent is null && route.StreamId != accountId && change.Kind == "task" && change.Groups.ContainsKey("claim"))
            {
                // A claim in a shared space is the service's (PLAN3 5.6, 7.4). A device's change carries the claim group along
                // with every task edit because the capture pends whole groups, so the stored claim stands and the group is
                // dropped; a change that carried nothing else changes nothing.
                var rest = change.Groups.Where(pair => pair.Key != "claim").ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                if (rest.Count == 0)
                {
                    accepted.Add(entry.ChangeId);
                    acceptedStreams[entry.ChangeId] = route.StreamId;
                    continue;
                }

                change = change with { Groups = rest };
            }

            var alreadyLogged = await db.ChangeLoggedAsync(route.StreamId, changeId, ct);
            if (alreadyLogged)
            {
                accepted.Add(entry.ChangeId);
                acceptedStreams[entry.ChangeId] = route.StreamId;
                continue;
            }

            var permission = agent is not null
                ? await AgentPermissionAsync(agent.Id, kind, change, route.StreamId, ct)
                : await PermissionAsync(account, kind, change, route.StreamId, readable.Roles, ct,
                    returningDelegation: prepared.DelegationReturnChanges?.Contains(entry.ChangeId) == true);
            if (permission is not null)
            {
                rejected.Add(new(entry.ChangeId, permission));
                continue;
            }

            if (agent is not null && !await CountsWithinLimitAsync(agent, kind, change, route.StreamId, now, ct))
            {
                rejected.Add(new(entry.ChangeId, SyncRejection.RateLimited));
                continue;
            }

            var refusal = await MergeAsync(stream, change, changeId, deviceId, account.Id, agentId ?? account.ProfileId, now, ct,
                capturePrevious: agent is not null);
            if (refusal is not null)
            {
                // A protocol 1 client cannot follow work that moved into a space: tell it to update.
                rejected.Add(new(entry.ChangeId, protocolVersion == SyncProtocol.Version1 && refusal == SyncRejection.Moved
                    ? SyncRejection.SchemaTooOld
                    : refusal));
                continue;
            }

            if (stream.Kind == SyncStream.SpaceKind && change.Kind == "task" && change.Groups.Keys.Any(group => group != "claim"))
            {
                await ExtendClaimAsync(stream, change.EntityKey, agentId ?? account.ProfileId!.Value, now, ct);
            }

            accepted.Add(entry.ChangeId);
            acceptedStreams[entry.ChangeId] = route.StreamId;
            if (change.Kind == "recurrence_occurrence")
                changedOccurrences.Add((route.StreamId, change.EntityKey));
            foreach (var group in change.Groups.Values)
            {
                if (highest is null || group.Hlc > highest)
                {
                    highest = group.Hlc;
                }
            }
        }

        if (prepared.Atomic && rejected.Count > 0)
        {
            return (null, rejected[0].Reason);
        }

        await db.SaveAsync(ct);
        if (changedOccurrences.Count > 0)
        {
            await ReconcileRecurrencesAsync(changedOccurrences, streams, account, now, ct);
            await db.SaveAsync(ct);
        }
        if (acceptedStreams.Values.Contains(accountId))
        {
            await db.CleanCalendarCacheAsync(accountId, ct);
        }

        await db.CommitAsync(ct);
        var outcome = new PushOutcome(accepted, rejected, highest?.Encode(),
            streams.GetValueOrDefault(accountId)?.NextSeq - 1 ?? 0, acceptedStreams);
        return (outcome, null);
        }


        // Desktop applies the same lowest-ID winner locally. Reconcile here as well so an offline
        // completion that picked a different timed slot cannot leave two actionable tasks on the web.
        private async Task ReconcileRecurrencesAsync(HashSet<(Guid Stream, string Key)> changed,
            Dictionary<Guid, SyncStream> streams, Account account, DateTimeOffset now, CancellationToken ct)
        {
            var series = new HashSet<(Guid Stream, string Id)>();
            foreach (var (stream, key) in changed)
            {
                var row = await db.FindEntityAsync(stream, "recurrence_occurrence", key, ct);
                if (row is { PurgedAt: null, MovedTo: null }
                    && Field(row, "create", "SeriesId") is string id)
                    series.Add((stream, id));
            }

            foreach (var (stream, id) in series)
            {
                var active = (await db.OccurrenceRowsAsync(stream, id, ct))
                    .Where(row => Field(row, "state", "State") is 0L && Field(row, "deleted", "DeletedAtUtc") is null
                        && Field(row, "task", "TaskId") is string)
                    .OrderBy(row => row.EntityKey, StringComparer.Ordinal).ToArray();
                if (active.Length < 2) continue;
                var winnerTask = Field(active[0], "task", "TaskId");
                foreach (var loser in active.Skip(1))
                {
                    var taskId = (string)Field(loser, "task", "TaskId")!;
                    await RetireAsync(loser, clearTask: true);
                    if (!Equals(taskId, winnerTask) && await db.FindEntityAsync(stream, "task", taskId, ct)
                        is { PurgedAt: null, MovedTo: null } task)
                        await RetireAsync(task, clearTask: false);
                }

                async Task RetireAsync(SyncEntityRow row, bool clearTask)
                {
                    var hybrid = new HybridClock(ServerDevice.Id, clock);
                    var max = SyncJson.ReadGroups(row.Groups).Values.MaxBy(group => group.Hlc);
                    var stamp = max is null ? hybrid.TickLocal() : hybrid.Receive(max.Hlc).Clock;
                    var patch = new Dictionary<string, SyncGroupState>
                    {
                        ["deleted"] = new(stamp, new SyncGroupValues(new Dictionary<string, object?> { ["DeletedAtUtc"] = now.UtcDateTime.ToString("o") })),
                    };
                    if (clearTask)
                        patch["task"] = new(stamp, new SyncGroupValues(new Dictionary<string, object?> { ["TaskId"] = null }));

                    var changeId = Guid.NewGuid();
                    var change = SyncChange.Upsert(changeId.ToString("D"), row.Kind, row.EntityKey, patch);
                    await MergeAsync(streams[stream], change, changeId, ServerDevice.Id, account.Id, account.ProfileId, now, ct);
                }
            }

            static object? Field(SyncEntityRow row, string group, string column) =>
                SyncJson.ReadGroups(row.Groups).GetValueOrDefault(group)?.Values.Values.GetValueOrDefault(column);
        }

        private string? Validate(SyncChange change, int clientSchema)
        {
            if (kinds.Find(change.Kind) is not { } kind)
            {
                return SyncRejection.UnknownKind;
            }

            if (change.EntityKey.Length is 0 or > SyncProtocol.MaxKeyLength || change.EntityKey.Split('|').Length != kind.KeyParts)
            {
                return SyncRejection.Invalid;
            }

            if (change.Op == SyncOp.Purge)
            {
                return change.Groups.Count == 0 && change.Kind != "feed_subscription" ? null : SyncRejection.Invalid;
            }

            if (change.Groups.Count == 0)
            {
                return SyncRejection.Invalid;
            }

            foreach (var (name, group) in change.Groups)
            {
                if (kind.Group(name) is null)
                {
                    return SyncRejection.Invalid;
                }

                if (group.Values.Values.Values.Any(value => value is string text
                    && Encoding.UTF8.GetByteCount(text) > SyncProtocol.MaxTextBytes))
                {
                    return SyncRejection.TooLarge;
                }
            }

            if (change.Kind == "feed_subscription" && !ValidFeedSubscription(change))
                return SyncRejection.Invalid;

            return null;
        }

        private static bool ValidFeedSubscription(SyncChange change)
        {
            if (!Guid.TryParseExact(change.EntityKey, "D", out _)) return false;
            return change.Groups.All(pair => pair.Key switch
            {
                "create" => pair.Value.Values.Values is { Count: 2 } create
                    && create.GetValueOrDefault("Url") is string { Length: > 0 } url
                    && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0
                    && Chaos.Domain.Feeds.FeedSubscription.Key(url) == change.EntityKey
                    && create.GetValueOrDefault("CreatedAtUtc") is string created && DateTimeOffset.TryParse(created, out _),
                "title" => pair.Value.Values.Values is { Count: 1 } title && title.GetValueOrDefault("Title") is string { Length: <= 200 },
                "deleted" => pair.Value.Values.Values is { Count: 1 } deleted && deleted.TryGetValue("DeletedAtUtc", out var deletedAt)
                    && (deletedAt is null || deletedAt is string at && DateTimeOffset.TryParse(at, out _)),
                _ => false,
            });
        }

        private async Task<(Guid StreamId, string? Rejection)> RouteAsync(Account account, SyncKindInfo kind, SyncChange change,
            Guid[] readableStreams, CancellationToken ct)
        {
            var existing = await db.EntityStreamsAsync(readableStreams, change.Kind, change.EntityKey, ct);
            if (existing.Count > 1)
            {
                return (account.Id, SyncRejection.Invalid);
            }
            if (existing.Count == 1)
            {
                if (kind.HasSpace && change.Groups.TryGetValue("create", out var incomingCreate)
                    && incomingCreate.Values.Values.TryGetValue("SpaceId", out var incomingSpace))
                {
                    var expected = existing[0] == account.Id
                        ? account.PersonalSpaceId?.ToString("D")
                        : existing[0].ToString("D");
                    if (!string.Equals(incomingSpace?.ToString(), expected, StringComparison.OrdinalIgnoreCase))
                    {
                        return (existing[0], SyncRejection.NotOwner);
                    }
                }
                return (existing[0], null);
            }

            var hidden = await db.SpaceStreamsHoldingAsync(change.Kind, change.EntityKey, ct);
            if (hidden.Count > 1)
            {
                return (account.Id, SyncRejection.Invalid);
            }
            if (hidden.Count == 1 && !readableStreams.Contains(hidden[0]))
            {
                return (account.Id, SyncRejection.NotMember);
            }

            return kind.Route.Kind switch
            {
                SyncRouteKind.Account => (account.Id, null),
                SyncRouteKind.OwnSpace => await OwnSpaceAsync(account, kind, change, readableStreams, ct),
                SyncRouteKind.Parent => await ParentAsync(account, kind, change, readableStreams, ct),
                SyncRouteKind.FollowsTag => await FollowsAsync("tag", TagKey(change), readableStreams, ct),
                SyncRouteKind.ServerOnly => (account.Id, SyncRejection.ServerOnly),
                _ => (account.Id, SyncRejection.Invalid),
            };
        }

        private async Task<(Guid StreamId, string? Rejection)> OwnSpaceAsync(Account account, SyncKindInfo kind, SyncChange change,
            Guid[] readableStreams, CancellationToken ct)
        {
            var key = kind.Route.KeyPart is { } keyPart
                ? change.EntityKey.Split('|').ElementAtOrDefault(keyPart)
                : Value(change, kind.Route.Group ?? "create", kind.Route.Column ?? "SpaceId")?.ToString();
            if (string.IsNullOrEmpty(key) && kind.Kind == "tag")
            {
                return (account.Id, null);
            }
            if (kind.Kind == "space")
            {
                key ??= change.EntityKey;
            }
            if (!Guid.TryParse(key, out var spaceId))
            {
                var global = await db.SpaceStreamsHoldingAsync(kind.Kind, change.EntityKey, ct);
                if (global.Any(id => !readableStreams.Contains(id)))
                {
                    return (account.Id, SyncRejection.NotMember);
                }
                return (account.Id, SyncRejection.Invalid);
            }
            if (spaceId == account.PersonalSpaceId)
            {
                return (account.Id, null);
            }

            if (!readableStreams.Contains(spaceId)
                || !await db.SpaceStreamLiveAsync(spaceId, ct))
            {
                return (account.Id, SyncRejection.NotMember);
            }

            return (spaceId, null);
        }

        private async Task<(Guid StreamId, string? Rejection)> ParentAsync(Account account, SyncKindInfo kind, SyncChange change,
            Guid[] readableStreams, CancellationToken ct)
        {
            var route = kind.Route;
            var parentKind = route.ParentKind;
            if (route.DiscriminatorColumn is { } discriminator
                && Value(change, route.Group ?? "create", discriminator) is { } target)
            {
                parentKind = target.ToString();
            }

            string? key = route.KeyPart is { } part
                ? change.EntityKey.Split('|').ElementAtOrDefault(part)
                : Value(change, route.Group ?? "create", route.Column ?? string.Empty)?.ToString();
            if (parentKind is null || string.IsNullOrEmpty(key))
            {
                return (account.Id, SyncRejection.ParentUnknown);
            }

            return await FollowsAsync(parentKind, key, readableStreams, ct);
        }

        private async Task<(Guid StreamId, string? Rejection)> FollowsAsync(string parentKind, string? key, Guid[] readableStreams,
            CancellationToken ct)
        {
            if (string.IsNullOrEmpty(key))
            {
                return (Guid.Empty, SyncRejection.ParentUnknown);
            }

            var locations = await db.EntityStreamsAsync(readableStreams, parentKind, key, ct);
            return locations.Count switch
            {
                1 => (locations[0], null),
                0 => (await db.SpaceStreamsHoldingAsync(parentKind, key, ct)).Count > 0
                    ? (Guid.Empty, SyncRejection.NotMember)
                    : (Guid.Empty, SyncRejection.ParentUnknown),
                _ => (Guid.Empty, SyncRejection.Invalid),
            };
        }

        private static string? TagKey(SyncChange change) => change.EntityKey.Split('|').ElementAtOrDefault(1);
        private static object? Value(SyncChange change, string groupName, string column) =>
            change.Groups.GetValueOrDefault(groupName)?.Values.Values.GetValueOrDefault(column);

        /// <summary>
        /// True when every column except the <paramref name="free"/> ones holds what is stored, or, with nothing stored yet,
        /// what <paramref name="fresh"/> says a new row holds (a column it does not name must be null). A column the change
        /// leaves out counts as null, since the group replaces the stored one whole.
        /// </summary>
        private static bool SameAs(SyncGroupState incoming, SyncGroupState? stored, IReadOnlyDictionary<string, object?> fresh, params string[] free)
        {
            var expectedValues = stored?.Values.Values ?? fresh;
            foreach (var column in incoming.Values.Values.Keys.Union(expectedValues.Keys, StringComparer.Ordinal))
            {
                if (free.Contains(column, StringComparer.Ordinal)) continue;
                var value = incoming.Values.Values.GetValueOrDefault(column);
                var expected = expectedValues.GetValueOrDefault(column);
                if ((value is null) != (expected is null)
                    || !string.Equals(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), Convert.ToString(expected, System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private async Task<string?> PermissionAsync(Account account, SyncKindInfo kind, SyncChange change, Guid streamId,
            IReadOnlyDictionary<Guid, short> roles, CancellationToken ct, bool returningDelegation = false)
        {
            if (kind.Kind == "tag" && change.Groups.TryGetValue("create", out var tagCreate))
            {
                var owner = tagCreate.Values.Values.GetValueOrDefault("OwnerProfileId")?.ToString();
                var space = tagCreate.Values.Values.GetValueOrDefault("SpaceId")?.ToString();
                var valid = streamId == account.Id
                    ? Guid.TryParse(owner, out var ownerId) && ownerId == account.ProfileId && string.IsNullOrEmpty(space)
                    : string.IsNullOrEmpty(owner) && Guid.TryParse(space, out var spaceId) && spaceId == streamId;
                if (!valid) return SyncRejection.Forbidden;
            }
            if (streamId == account.Id)
            {
                return kind.Kind is "task_assignee" or "task_delegation" or "nudge" or "space_update" ? SyncRejection.Forbidden : null;
            }
            if (!roles.TryGetValue(streamId, out var role))
            {
                return SyncRejection.NotMember;
            }
            if (kind.Kind == "task_assignee" && change.Op != SyncOp.Purge)
            {
                var parts = change.EntityKey.Split('|');
                var removing = change.Groups.TryGetValue("deleted", out var deleted)
                    && deleted.Values.Values.GetValueOrDefault("DeletedAtUtc") is not null;
                if (parts.Length != 2 || !Guid.TryParse(parts[1], out var memberId)
                    || (!removing && !await db.IsLiveEditorAsync(streamId, memberId, ct)))
                {
                    return SyncRejection.Forbidden;
                }
            }
            if (change.Op == SyncOp.Purge)
            {
                return role == SpaceMember.OwnerRole ? null : SyncRejection.Forbidden;
            }
            if (kind.Kind is "task_delegation" or "nudge")
            {
                // Author-like rules that depend on the transition, not on a stored author (PLAN3 9.11).
                if (change.Groups.ContainsKey("deleted") && role is not (SpaceMember.OwnerRole or SpaceMember.EditorRole)) return SyncRejection.Forbidden;
                return await DelegationRefusalAsync(account, role, kind.Kind, change, streamId, ct);
            }
            if (change.Kind == "space" && change.Groups.ContainsKey("deleted"))
            {
                return SyncRejection.Forbidden;
            }

            var viewerDiaryAttachment = role == SpaceMember.ViewerRole && kind.Kind == "attachment"
                && await IsViewerDiaryAttachmentAsync(account, streamId, change, ct);
            if (kind.Kind == "github_comment_link" && role != SpaceMember.OwnerRole)
            {
                // The GitHub engine's links stay with the runner (an owner), except that any member may queue their own
                // diary entry as a post (PLAN3 10.4): the entry must be theirs and the link must come from Chaos.
                var entry = await db.FindEntityAsync(streamId, "diary_entry", change.EntityKey, ct);
                if (entry is null || entry.PurgedAt is not null || entry.MovedTo is not null
                    || SyncJson.ReadGroups(entry.Groups).GetValueOrDefault("create")?.Values.Values.GetValueOrDefault("AuthorProfileId")?.ToString() is not { } author
                    || !Guid.TryParse(author, out var authorId) || authorId != account.ProfileId) return SyncRejection.Forbidden;

                // Only the member's own moves are theirs: queuing the post (a create from Chaos with nothing GitHub said yet,
                // state Queued) and asking for its removal (state Delete or Detach). What the runner learned from GitHub (the
                // comment id, author, URL, base body and the attribution line) must stay as stored, or a member could point
                // their link at someone else's comment, or post under the owner's login without their name.
                var stored = await db.FindEntityAsync(streamId, "github_comment_link", change.EntityKey, ct);
                var storedGroups = stored is null || stored.PurgedAt is not null ? null : SyncJson.ReadGroups(stored.Groups);
                if (change.Groups.TryGetValue("create", out var created) && !SameAs(created, storedGroups?.GetValueOrDefault("create"),
                        new Dictionary<string, object?> { ["CommentId"] = null, ["AuthorLogin"] = null, ["HtmlUrl"] = null, ["Origin"] = 1L },
                        "IssueLinkId")) return SyncRejection.Forbidden;
                if (change.Groups.TryGetValue("state", out var state))
                {
                    if (Value(change, "state", "State") is not long next || next is not (1L or 3L or 5L)) return SyncRejection.Forbidden;
                    if (next == 1L && storedGroups?.GetValueOrDefault("state")?.Values.Values.GetValueOrDefault("State") is long current && current != 1L)
                        return SyncRejection.Forbidden; // a post already handled is not queued again
                    if (!SameAs(state, storedGroups?.GetValueOrDefault("state"),
                            new Dictionary<string, object?> { ["BaseBody"] = null, ["BaseRemoteUpdatedUtc"] = null, ["Attribution"] = null }, "State"))
                        return SyncRejection.Forbidden;
                }

                return null;
            }
            foreach (var group in change.Groups.Keys)
            {
                var required = kind.Group(group)!.Write;
                var allowed = required switch
                {
                    SyncWrite.Owner => AllowsOwnerWrite(role),
                    SyncWrite.Editor => role is SpaceMember.OwnerRole or SpaceMember.EditorRole || viewerDiaryAttachment
                        || (returningDelegation && role == SpaceMember.ViewerRole && kind.Kind == "task_assignee"),
                    SyncWrite.Commenter => role is SpaceMember.OwnerRole or SpaceMember.EditorRole or SpaceMember.ViewerRole,
                    SyncWrite.Agent => role == SpaceMember.AgentRole, // a proposal is an agent's; a person cannot pose as one (12.6)
                    SyncWrite.Author => (group == "deleted" && role == SpaceMember.OwnerRole && Value(change, "deleted", "DeletedAtUtc") is not null)
                        || await IsAuthorAsync(account, streamId, change, ct),
                    SyncWrite.Server => false,
                    _ => false,
                };
                if (!allowed)
                {
                    return required == SyncWrite.Server ? SyncRejection.ServerOnly : SyncRejection.Forbidden;
                }
            }

            if (kind.Kind is "diary_entry" or "space_update" && change.Groups.TryGetValue("create", out var create))
            {
                // A post names its author, and the author must be the caller (PLAN3 9.4, 9.12).
                var author = create.Values.Values.GetValueOrDefault(AuthorColumn(kind.Kind))?.ToString();
                if (!Guid.TryParse(author, out var id) || id != account.ProfileId)
                {
                    return SyncRejection.Forbidden;
                }
                var stored = await StoredAuthorAsync(streamId, change, ct);
                if (stored is not null && stored != id)
                {
                    return SyncRejection.Forbidden;
                }
            }
            if (kind.Kind == "diary_entry" && change.Groups.TryGetValue("deleted", out var deletion)
                && deletion.Values.Values.TryGetValue("RemovedByOwner", out var marker))
            {
                var author = await StoredAuthorAsync(streamId, change, ct);
                var deleted = deletion.Values.Values.GetValueOrDefault("DeletedAtUtc") is not null;
                var ownerRemoval = deleted && author is not null && author != account.ProfileId;
                if ((marker is not long flag || flag is < 0 or > 1) || (flag == 1) != ownerRemoval
                    || (ownerRemoval && role != SpaceMember.OwnerRole)) return SyncRejection.Forbidden;
            }
            if (kind.Kind == "task_history" && await HistoryRefusalAsync(account, role, change, streamId, ct) is { } history)
            {
                return history;
            }
            if (kind.Kind == "tag" && role == SpaceMember.EditorRole && await TagsOwnerOnlyAsync(streamId, ct))
            {
                return SyncRejection.Forbidden;
            }
            return null;
        }

        /// <summary>
        /// What an agent may write in a space (PLAN3 8.4, the Agent column; 12.2; E5): tasks, subtasks, its own diary
        /// entries, pages and task proposals, and only within its allowed lists; never a purge, a setting, a member, a tag of
        /// its own, an assignment, a delegation or the agent group (Ready for agent); and no closing a task unless the space
        /// lets agents close (12.2). Tags it links must already exist in the space.
        /// </summary>
        private async Task<string?> AgentPermissionAsync(Guid agentId, SyncKindInfo kind, SyncChange change, Guid streamId, CancellationToken ct)
        {
            if (change.Op == SyncOp.Purge || await SpaceSettingAsync(streamId, "AgentsAllowed", ct) != "1")
            {
                return SyncRejection.Forbidden;
            }

            var allowedJson = await db.AllowedContainersAsync(streamId, agentId, ct);
            var lists = allowedJson is null ? null : JsonSerializer.Deserialize(allowedJson, StoredJson.Default.StringArray);
            var me = agentId.ToString("D");

            foreach (var group in change.Groups.Keys)
            {
                if (kind.Group(group)!.Write == SyncWrite.Server)
                {
                    return SyncRejection.ServerOnly;
                }

                var refusal = (kind.Kind, group) switch
                {
                    ("task", "assignment" or "agent") => SyncRejection.Forbidden,
                    ("task", _) => await TaskWithinListsAsync(change.EntityKey, change, streamId, lists, ct),
                    ("subtask", _) => await SubtaskWithinListsAsync(change.EntityKey, change, streamId, lists, ct),
                    ("diary_entry", "create") => string.Equals(Value(change, "create", "AuthorProfileId")?.ToString(), me, StringComparison.OrdinalIgnoreCase)
                        ? null : SyncRejection.Forbidden,
                    // The author is the stored one; an entry created in this very change has none stored yet, so its create group says.
                    ("diary_entry", "entry" or "deleted") => string.Equals(await StoredValueAsync(streamId, "diary_entry", change.EntityKey, "create", "AuthorProfileId", ct)
                        ?? Value(change, "create", "AuthorProfileId")?.ToString(), me, StringComparison.OrdinalIgnoreCase) ? null : SyncRejection.Forbidden,
                    ("task_tag", "deleted") => await StoredTagExistsAsync(streamId, change.EntityKey.Split('|')[1], ct)
                        ? await TaskWithinListsAsync(change.EntityKey.Split('|')[0], null, streamId, lists, ct) : SyncRejection.Forbidden,
                    ("subtask_tag", "deleted") => await StoredTagExistsAsync(streamId, change.EntityKey.Split('|')[1], ct)
                        ? await SubtaskWithinListsAsync(change.EntityKey.Split('|')[0], null, streamId, lists, ct) : SyncRejection.Forbidden,
                    ("page_tag" or "pad_tag", "deleted") => await StoredTagExistsAsync(streamId, change.EntityKey.Split('|')[1], ct) ? null : SyncRejection.Forbidden,
                    ("page", _) => null,
                    ("page_task_link", "anchor") => await TaskWithinListsAsync(change.EntityKey.Split('|')[1], null, streamId, lists, ct),
                    ("task_proposal", "create") => string.Equals(Value(change, "create", "AgentId")?.ToString(), me, StringComparison.OrdinalIgnoreCase)
                        ? null : SyncRejection.Forbidden,
                    _ => SyncRejection.Forbidden,
                };
                if (refusal is not null)
                {
                    return refusal;
                }
            }

            if (kind.Kind == "task" && change.Groups.TryGetValue("status", out var status)
                && status.Values.Values.GetValueOrDefault("Status") is long next && TaskStatuses.IsTerminal(next))
            {
                var allowClose = next == TaskStatuses.Done && await SpaceSettingAsync(streamId, "AllowAgentsToClose", ct) == "1";
                if (!allowClose)
                {
                    return SyncRejection.Forbidden;
                }
            }

            return null;
        }

        /// <summary>One column of the space's <c>settings</c> group as text, or null: the settings the agent rules and the claim time read.</summary>
        private async Task<string?> SpaceSettingAsync(Guid spaceId, string column, CancellationToken ct)
        {
            var json = await db.StoredGroupsAsync(spaceId, "space", spaceId.ToString("D"), ct);
            return json is null ? null : SyncJson.ReadGroups(json).GetValueOrDefault("settings")?.Values.Values.GetValueOrDefault(column)?.ToString();
        }

        /// <summary>The tag exists in the space and is not trashed: an agent may link existing tags only (12.3).</summary>
        private async Task<bool> StoredTagExistsAsync(Guid streamId, string tagId, CancellationToken ct) =>
            Guid.TryParse(tagId, out _)
            && await db.StoredGroupsAsync(streamId, "tag", tagId, ct) is { } json
            && SyncJson.ReadGroups(json).GetValueOrDefault("deleted")?.Values.Values.GetValueOrDefault("DeletedAtUtc") is null;

        private async Task<string?> StoredValueAsync(Guid streamId, string kind, string key, string group, string column, CancellationToken ct) =>
            SyncJson.ReadGroups(await db.StoredGroupsAsync(streamId, kind, key, ct) ?? "{}")
            .GetValueOrDefault(group)?.Values.Values.GetValueOrDefault(column)?.ToString();

        private async Task<string?> SubtaskWithinListsAsync(string subtaskId, SyncChange? change, Guid streamId, string[]? lists, CancellationToken ct)
        {
            // A subtask created in this change has no stored parent yet: its create group names it, and the stored parent wins once there is one.
            var parent = await StoredValueAsync(streamId, "subtask", subtaskId, "create", "TaskId", ct)
                ?? (change is null ? null : Value(change, "create", "TaskId")?.ToString());
            return parent is { Length: > 0 } ? await TaskWithinListsAsync(parent, null, streamId, lists, ct) : SyncRejection.ParentUnknown;
        }

        /// <summary>Within the agent's allowed lists (12.3): null or empty means every list of the space.</summary>
        private async Task<string?> TaskWithinListsAsync(string taskId, SyncChange? change, Guid streamId, string[]? lists, CancellationToken ct)
        {
            if (lists is not { Length: > 0 })
            {
                return null;
            }

            // A move is checked at both ends: the list the task is in now (when it exists) and the list it goes to, so an
            // agent can neither move a task out of a list it may not touch nor into one.
            var stored = await StoredValueAsync(streamId, "task", taskId, "place", "ContainerId", ct);
            var moved = change is not null ? Value(change, "place", "ContainerId")?.ToString() : null;
            if (stored is not null && !lists.Contains(stored, StringComparer.OrdinalIgnoreCase))
            {
                return SyncRejection.Forbidden;
            }

            var container = moved ?? stored;
            return container is not null && lists.Contains(container, StringComparer.OrdinalIgnoreCase) ? null : SyncRejection.Forbidden;
        }

        /// <summary>
        /// Delegations (PLAN3 9.11): the delegator alone creates a delegation (naming a live owner or editor as
        /// recipient) and owns its brief; the state group moves only along <see cref="DelegationTransitions"/> and
        /// only by the party the table names; a nudge comes from the delegator of a live delegation, at most
        /// <see cref="DelegationTransitions.NudgesPerDelegation"/> per window.
        /// </summary>
        private async Task<string?> DelegationRefusalAsync(Account account, short role, string kind, SyncChange change, Guid streamId,
            CancellationToken ct)
        {
            var me = account.ProfileId?.ToString("D");
            change.Groups.TryGetValue("create", out var create);
            Dictionary<string, SyncGroupState>? stored = null;
            if (kind == "task_delegation")
            {
                var json = await db.StoredGroupsAsync(streamId, change.Kind, change.EntityKey, ct);
                stored = json is null ? null : SyncJson.ReadGroups(json);
            }

            if (kind == "nudge")
            {
                if (!change.Groups.TryGetValue("record", out var nudge)) return SyncRejection.Forbidden;
                var values = nudge.Values.Values;
                var from = values.GetValueOrDefault("FromMemberId")?.ToString();
                var delegationKey = values.GetValueOrDefault("DelegationId")?.ToString();
                if (me is null || !string.Equals(from, me, StringComparison.OrdinalIgnoreCase) || !Guid.TryParse(delegationKey, out _)) return SyncRejection.Forbidden;
                var json = await db.StoredGroupsAsync(streamId, "task_delegation", delegationKey!, ct);
                var delegation = json is null ? null : SyncJson.ReadGroups(json);
                if (delegation is null) return SyncRejection.ParentUnknown;
                var owner = delegation.GetValueOrDefault("create")?.Values.Values.GetValueOrDefault("FromMemberId")?.ToString();
                var state = delegation.GetValueOrDefault("state")?.Values.Values.GetValueOrDefault("State");
                if (!string.Equals(owner, from, StringComparison.OrdinalIgnoreCase) || state is not long current || !DelegationTransitions.IsAwaitingRecipient((DelegationState)current))
                    return SyncRejection.Forbidden;

                var since = clock.GetUtcNow() - DelegationTransitions.NudgeWindow;
                var records = await db.LiveGroupsAsync(streamId, "nudge", ct);
                var count = 0;
                foreach (var json2 in records)
                {
                    var sentRecord = SyncJson.ReadGroups(json2).GetValueOrDefault("record");
                    if (sentRecord is null || !string.Equals(sentRecord.Values.Values.GetValueOrDefault("DelegationId")?.ToString(), delegationKey, StringComparison.OrdinalIgnoreCase)) continue;
                    if (sentRecord.Values.Values.GetValueOrDefault("SentAtUtc") is string sent && DateTimeOffset.TryParse(sent, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.RoundtripKind, out var at) && at > since) count++;
                }
                return count >= DelegationTransitions.NudgesPerDelegation ? SyncRejection.RateLimited : null;
            }

            // task_delegation
            if (create is { } creation)
            {
                if (role is not (SpaceMember.OwnerRole or SpaceMember.EditorRole)) return SyncRejection.Forbidden;
                var from = creation.Values.Values.GetValueOrDefault("FromMemberId")?.ToString();
                var to = creation.Values.Values.GetValueOrDefault("ToMemberId")?.ToString();
                if (me is null || !string.Equals(from, me, StringComparison.OrdinalIgnoreCase)) return SyncRejection.Forbidden;
                // The recipient is a live owner or editor, or a live agent of a space that allows agents (12.8).
                if (!Guid.TryParse(to, out var recipient) || !await db.IsLiveRecipientAsync(streamId, recipient, ct))
                    return SyncRejection.Forbidden;
                if (await db.IsLiveAgentAsync(streamId, recipient, ct)
                    && await SpaceSettingAsync(streamId, "AgentsAllowed", ct) != "1")
                    return SyncRejection.Forbidden;
                if (change.Groups.GetValueOrDefault("state")?.Values.Values.GetValueOrDefault("State") is long initial && initial != (long)DelegationState.Pending)
                    return SyncRejection.Forbidden;
            }
            var storedCreate = stored?.GetValueOrDefault("create")?.Values.Values;
            var delegator = create?.Values.Values.GetValueOrDefault("FromMemberId")?.ToString() ?? storedCreate?.GetValueOrDefault("FromMemberId")?.ToString();
            var recipientId = create?.Values.Values.GetValueOrDefault("ToMemberId")?.ToString() ?? storedCreate?.GetValueOrDefault("ToMemberId")?.ToString();
            if (change.Groups.ContainsKey("brief") && (me is null || !string.Equals(delegator, me, StringComparison.OrdinalIgnoreCase))) return SyncRejection.Forbidden;
            if (change.Groups.TryGetValue("state", out var stateGroup) && (create is null || stored is not null))
            {
                // The initial state of a new delegation was checked above; here a move must follow the table.
                if (stored is null) return SyncRejection.Forbidden;
                var current = stored?.GetValueOrDefault("state")?.Values.Values.GetValueOrDefault("State") is long currentInt ? (DelegationState)currentInt : DelegationState.Pending;
                var next = stateGroup.Values.Values.GetValueOrDefault("State");
                if (next is not long nextInt || !DelegationTransitions.IsDefined((DelegationState)nextInt)) return SyncRejection.Invalid;
                var party = DelegationTransitions.Actor(current, (DelegationState)nextInt);
                var mine = me is not null && string.Equals(delegator, me, StringComparison.OrdinalIgnoreCase) ? DelegationParty.From
                    : me is not null && string.Equals(recipientId, me, StringComparison.OrdinalIgnoreCase) ? DelegationParty.To
                    : DelegationParty.None;
                if (party == DelegationParty.None || mine != party) return SyncRejection.Forbidden;
            }
            return null;
        }

        private async Task<bool> IsViewerDiaryAttachmentAsync(Account account, Guid streamId, SyncChange change, CancellationToken ct)
        {
            var stored = await db.FindEntityAsync(streamId, "attachment", change.EntityKey, ct);
            if (stored is { PurgedAt: not null } or { MovedTo: not null })
            {
                return false;
            }

            var groups = stored is null ? new Dictionary<string, SyncGroupState>() : SyncJson.ReadGroups(stored.Groups);
            if (stored is not null && change.Groups.TryGetValue("create", out var incoming))
            {
                if (!groups.TryGetValue("create", out var existing) || !SameValues(existing.Values.Values, incoming.Values.Values))
                {
                    return false;
                }
            }
            else if (stored is null && change.Groups.TryGetValue("create", out var create))
            {
                groups["create"] = create;
            }

            var restoring = change.Groups.TryGetValue("deleted", out var deleted)
                && deleted.Values.Values.TryGetValue("DeletedAtUtc", out var deletedAt) && deletedAt is null;
            return account.ProfileId is { } profileId
                && await DiaryAttachmentAuthorization.IsAuthorAsync(db, streamId, profileId, groups, ct, restoring);
        }

        private async Task<bool> IsAuthorAsync(Account account, Guid streamId, SyncChange change, CancellationToken ct)
        {
            return await StoredAuthorAsync(streamId, change, ct) == account.ProfileId
                || (await StoredAuthorAsync(streamId, change, ct) is null
                    && Value(change, "create", AuthorColumn(change.Kind))?.ToString() is { } incoming
                    && Guid.TryParse(incoming, out var actor) && actor == account.ProfileId);
        }

        /// <summary>The create-group column naming who wrote a member's post: a diary entry or a standup.</summary>
        private static string AuthorColumn(string kind) => kind == "space_update" ? "AuthorMemberId" : "AuthorProfileId";

        private async Task<Guid?> StoredAuthorAsync(Guid streamId, SyncChange change, CancellationToken ct)
        {
            var author = await db.StoredGroupsAsync(streamId, change.Kind, change.EntityKey, ct);
            var stored = author is null
                ? null
                : SyncJson.ReadGroups(author).GetValueOrDefault("create")?.Values.Values
                    .GetValueOrDefault(AuthorColumn(change.Kind))?.ToString();
            return Guid.TryParse(stored, out var actor) ? actor : null;
        }

        /// <summary>
        /// History in a space is append-only and names its writer. The actor must be the pusher's own person ID; only an
        /// owner, who alone manages the GitHub connection, may record a <c>github:</c> actor. A record already stored cannot
        /// be rewritten, though an identical re-send is accepted.
        /// </summary>
        private async Task<string?> HistoryRefusalAsync(Account account, short role, SyncChange change, Guid streamId,
            CancellationToken ct)
        {
            if (!change.Groups.TryGetValue("record", out var record))
            {
                return SyncRejection.Forbidden;
            }

            var actor = record.Values.Values.GetValueOrDefault("Actor") as string;
            var allowed = ActorId.TryParse(actor, out var parsed)
                ? parsed.Kind == ActorKind.Person && parsed.Id == account.ProfileId
                : role == SpaceMember.OwnerRole && actor is { Length: > 7 } && actor.StartsWith("github:", StringComparison.Ordinal);
            if (!allowed)
            {
                return SyncRejection.Forbidden;
            }

            // A record written earlier in this push is only in the tracker until the push saves.
            var stored = (await db.FindEntityAsync(streamId, change.Kind, change.EntityKey, ct))?.Groups;
            if (stored is null)
            {
                return null;
            }

            return SyncJson.ReadGroups(stored).GetValueOrDefault("record") is { } existing
                && SameValues(existing.Values.Values, record.Values.Values)
                    ? null
                    : SyncRejection.Forbidden;
        }

        private static bool SameValues(IReadOnlyDictionary<string, object?> left, IReadOnlyDictionary<string, object?> right) =>
            left.Count == right.Count
            && left.All(pair => right.TryGetValue(pair.Key, out var other) && Equals(pair.Value, other));

        private async Task<bool> TagsOwnerOnlyAsync(Guid streamId, CancellationToken ct)
        {
            var json = await db.StoredGroupsAsync(streamId, "space", streamId.ToString("D"), ct);
            return json is not null
                && SyncJson.ReadGroups(json).GetValueOrDefault("settings")?.Values.Values
                    .GetValueOrDefault("TagsOwnerOnly") is 1L;
        }

        /// <summary>
        /// The hourly add limit (E8): an agent may add <see cref="AgentLimits.TasksAddedPerHour"/> tasks per window. A task it
        /// creates, rather than edits, counts. The agent row is locked for the push, so the count is exact.
        /// </summary>
        private async Task<bool> CountsWithinLimitAsync(AgentRow agent, SyncKindInfo kind, SyncChange change, Guid streamId, DateTimeOffset now, CancellationToken ct)
        {
            if (kind.Kind != "task" || change.Op == SyncOp.Purge
                || await db.StoredGroupsAsync(streamId, "task", change.EntityKey, ct) is not null)
            {
                return true; // not a task, or a task that already exists: an edit, not an add
            }

            return AgentRateLimit.CountUse(agent, now, adds: true);
        }

        private async Task<string?> MergeAsync(SyncStream stream, SyncChange change, Guid changeId, Guid deviceId,
            Guid accountId, Guid? actorId, DateTimeOffset now, CancellationToken ct, bool capturePrevious = false)
        {
            var entity = await db.FindEntityAsync(stream.Id, change.Kind, change.EntityKey, ct);
            if (entity?.MovedTo is not null)
            {
                return SyncRejection.Moved;
            }
            if (change.Op == SyncOp.Purge)
            {
                var seq = stream.NextSeq++;
                if (entity is { PurgedAt: not null })
                {
                    return null;
                }
                if (entity is null)
                {
                    entity = new SyncEntityRow
                    {
                        AccountId = stream.Id, Kind = change.Kind, EntityKey = change.EntityKey, Groups = "{}",
                    };
                    db.AddEntity(entity);
                }

                entity.Groups = "{}";
                entity.PurgedAt = now;
                entity.LastSeq = seq;
                entity.UpdatedAt = now;
                if (change.Kind == "attachment" && await db.FindBindingAsync(stream.Id, change.EntityKey, ct) is { } bound)
                {
                    db.RemoveBinding(bound);
                }

                Log(stream.Id, seq, changeId, change, "purge", "{}", deviceId, actorId, now);
                return null;
            }

            if (entity is { PurgedAt: not null })
            {
                return SyncRejection.Purged;
            }

            if (entity is null && change.Kind == "feed_subscription" && !change.Groups.ContainsKey("create"))
                return SyncRejection.Invalid;

            var merge = Merge.Apply(entity is null ? null : SyncJson.ReadGroups(entity.Groups), change);
            if (merge.Winners.Count == 0)
            {
                return null;
            }

            var next = stream.NextSeq++;
            var groupsJson = SyncJson.WriteGroups(merge.Merged);
            if (entity is null)
            {
                db.AddEntity(new SyncEntityRow
                {
                    AccountId = stream.Id, Kind = change.Kind, EntityKey = change.EntityKey,
                    Groups = groupsJson, LastSeq = next, UpdatedAt = now,
                });
            }
            else
            {
                entity.Groups = groupsJson;
                entity.LastSeq = next;
                entity.UpdatedAt = now;
            }

            if (change.Kind == "attachment" && stream.Id != accountId && merge.Winners.TryGetValue("file", out var file))
            {
                await AttachmentBinding.BindAsync(db, stream.Id, change.EntityKey, file, accountId, ct);
            }

            Log(stream.Id, next, changeId, change, "upsert", SyncJson.WriteGroups(merge.Winners),
                deviceId, actorId, now, capturePrevious ? merge.Replaced : null);
            return null;
        }

        /// <summary>
        /// Any write by the claimant keeps its claim alive (12.4): the expiry moves to now plus the space's claim time. The
        /// extension is a server change of its own, so every device sees the new expiry.
        /// </summary>
        private async Task ExtendClaimAsync(SyncStream stream, string taskId, Guid actor, DateTimeOffset now, CancellationToken ct)
        {
            var entity = await db.FindEntityAsync(stream.Id, "task", taskId, ct);
            var stored = entity is null ? null : SyncJson.ReadGroups(entity.Groups);
            var claim = stored?.GetValueOrDefault("claim")?.Values.Values;
            if (claim?.GetValueOrDefault("ClaimedById") is not string by || claim.GetValueOrDefault("ClaimExpiresAtUtc") is not string untilText
                || !string.Equals(by[(by.IndexOf(':') + 1)..], actor.ToString("D"), StringComparison.OrdinalIgnoreCase)
                || !DateTimeOffset.TryParse(untilText, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var until)
                || until <= now || stored is null)
            {
                return;
            }

            var minutes = await SpaceSettingAsync(stream.Id, "ClaimMinutes", ct) is { Length: > 0 } configured && long.TryParse(configured, out var parsed)
                ? Math.Clamp((int)parsed, AgentLimits.MinClaimMinutes, AgentLimits.MaxClaimMinutes)
                : AgentLimits.DefaultClaimMinutes;
            var hybrid = new HybridClock(ServerDevice.Id, clock);
            var clocks = stored.Values.Select(group => group.Hlc).ToList();
            if (clocks.Count > 0)
            {
                hybrid.Receive(clocks.Max());
            }

            var extension = new Dictionary<string, SyncGroupState>
            {
                ["claim"] = new(hybrid.TickLocal(), new SyncGroupValues(new Dictionary<string, object?>
                {
                    ["ClaimedById"] = by, ["ClaimedAtUtc"] = claim.GetValueOrDefault("ClaimedAtUtc"), ["ClaimExpiresAtUtc"] = now.AddMinutes(minutes).UtcDateTime.ToString("o"),
                })),
            };
            var merge = Merge.Apply(stored, SyncChange.Upsert(Guid.NewGuid().ToString("D"), "task", taskId, extension));
            if (merge.Winners.Count == 0)
            {
                return;
            }

            var seq = stream.NextSeq++;
            entity!.Groups = SyncJson.WriteGroups(merge.Merged);
            entity.LastSeq = seq;
            entity.UpdatedAt = now;
            var changeId = Guid.NewGuid();
            db.AddChange(new SyncChangeRow
            {
                AccountId = stream.Id, Seq = seq, ChangeId = changeId, Kind = "task", EntityKey = taskId, Op = "upsert",
                Groups = SyncJson.WriteGroups(merge.Winners), OriginDevice = ServerDevice.Id, ActorId = actor, CreatedAt = now,
            });
        }

        private void Log(Guid streamId, long seq, Guid changeId, SyncChange change, string op, string groupsJson,
            Guid deviceId, Guid? actorId, DateTimeOffset now, IReadOnlyDictionary<string, SyncGroupValues>? previous = null) =>
            db.AddChange(new SyncChangeRow
            {
                AccountId = streamId, Seq = seq, ChangeId = changeId, Kind = change.Kind, EntityKey = change.EntityKey,
                Op = op, Groups = groupsJson, OriginDevice = deviceId, ActorId = actorId,
                PreviousGroups = previous is { Count: > 0 } ? SyncJson.WriteReplaced(previous) : null, CreatedAt = now,
            });


    }
}
