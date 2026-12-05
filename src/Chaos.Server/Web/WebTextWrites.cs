using Chaos.Domain.Validation;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Sync;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Web;

internal sealed record WebTextCapture(string? Markdown, Guid RequestId);
internal sealed record WebDelegationResponse(bool Accept, string? Reason, Guid RequestId);

internal sealed partial class WebTaskWrites
{
    public Task<IResult> ReplyAsync(WebCaller caller, Guid taskId, WebTextCapture request, CancellationToken ct)
    {
        var body = request.Markdown?.Trim();
        if (request.RequestId == Guid.Empty || body is not { Length: > 0 and <= 4000 })
            return InvalidText("Enter an update of up to 4,000 characters.");

        return PushAsync(caller, taskId, async (scope, token) =>
        {
            if (scope.Account.ProfileId is not { } profile || await read.TaskStateAsync(scope, taskId, token) is not { } state)
                return Refuse("not-found");
            var id = Operation("reply", scope, request.RequestId, taskId.ToString("D"));
            if (await DiarySavedAsync(state.StreamId, id, token)) return new([]);
            return new([Diary(id, taskId, profile, body, time.GetUtcNow())], Atomic: true);
        }, ct);
    }

    public Task<IResult> RespondAsync(WebCaller caller, Guid taskId, Guid delegationId, WebDelegationResponse request, CancellationToken ct)
    {
        var reason = request.Reason?.Trim();
        if (request.RequestId == Guid.Empty || (!request.Accept && reason is not { Length: > 0 and <= DelegationTransitions.MaxMessageLength }))
            return InvalidText("Enter a reason for declining of up to 4,000 characters.");

        return PushAsync(caller, taskId, async (scope, token) =>
        {
            if (scope.Account.ProfileId is not { } profile || await read.TaskStateAsync(scope, taskId, token) is not { } task)
                return Refuse("not-found");

            var key = delegationId.ToString("D");
            var stream = task.StreamId;
            var row = (await read.DelegationRowsAsync(stream, taskId, token)).FirstOrDefault(row => row.EntityKey == key);
            if (row is null || new WebEntity(row) is not { IsDeleted: false } delegation) return Refuse("not-found");
            if (delegation.Id("create", "ToMemberId") != profile) return Refuse(SyncRejection.Forbidden);
            var diaryId = Operation("delegation-response", scope, request.RequestId, key);
            if (await DiarySavedAsync(stream, diaryId, token)) return new([]);

            var current = (DelegationState)(delegation.Number("state", "State") ?? 0);
            var target = request.Accept ? DelegationState.Accepted : DelegationState.Declined;
            if (DelegationTransitions.Actor(current, target) != DelegationParty.To) return Refuse("delegation-changed");
            if (request.Accept && !task.Task.CanChange) return Refuse(SyncRejection.Forbidden);

            var now = time.GetUtcNow();
            var hlc = await changes.NextHlcAsync(stream, "task_delegation", key, token);
            var from = delegation.Id("create", "FromMemberId");
            var sender = await db.SpaceMembers.AsNoTracking().SingleOrDefaultAsync(member => member.SpaceId == stream && member.MemberId == from, token);
            var name = sender?.DisplayName ?? "the delegator";
            var entry = request.Accept ? $"Accepted the delegation from {name}." : $"Declined the delegation from {name}: {reason}";
            List<IncomingChange> batch =
            [
                Upsert("task_delegation", key, new()
                {
                    ["state"] = Group(hlc, ("State", (long)target), ("StateChangedAtUtc", Instant(now)), ("Response", request.Accept ? null : reason)),
                }),
                Diary(diaryId, taskId, profile, entry.Length > 4000 ? entry[..4000] : entry, now),
            ];
            if (request.Accept) return new(batch, Atomic: true);

            // Declining returns work even after a recipient has been made a viewer. The service
            // still checks current membership and assignment eligibility for these generated writes.
            var transitionLength = batch.Count;
            await ReturnAssignmentAsync(batch, stream, taskId, profile, sender, now, token);
            return new(batch, Atomic: true,
                DelegationReturnChanges: task.Task.CanChange ? null : batch.Skip(transitionLength).Select(change => change.ChangeId).ToHashSet());
        }, ct);
    }

    private async Task ReturnAssignmentAsync(List<IncomingChange> batch, Guid stream, Guid task, Guid recipient, SpaceMember? sender,
        DateTimeOffset now, CancellationToken ct)
    {
        var owner = sender is { RemovedAt: null, Role: SpaceMember.OwnerRole or SpaceMember.EditorRole, MemberKind: SpaceMember.PersonKind }
            ? sender.MemberId : (Guid?)null;
        var rows = (await read.TaskAssigneeRowsAsync(stream, [task], ct)).ToDictionary(row => row.EntityKey, row => new WebEntity(row));
        foreach (var (id, row) in rows)
        {
            if (row.IsDeleted || (owner is { } member ? id == $"{task:D}|{member:D}" : id != $"{task:D}|{recipient:D}")) continue;
            var hlc = await changes.NextHlcAsync(stream, "task_assignee", id, ct);
            batch.Add(Upsert("task_assignee", id, new() { ["deleted"] = Group(hlc, ("DeletedAtUtc", Instant(now))) }));
        }
        if (owner is not { } ownerId) return;
        var assignee = $"{task:D}|{ownerId:D}";
        if (rows.GetValueOrDefault(assignee) is { IsDeleted: false }) return;
        var fresh = await changes.NextHlcAsync(stream, "task_assignee", assignee, ct);
        batch.Add(Upsert("task_assignee", assignee, new()
        {
            ["create"] = Group(fresh, ("AddedAtUtc", Instant(now))),
            ["done"] = Group(fresh, ("CompletedAtUtc", null)),
            ["deleted"] = Group(fresh, ("DeletedAtUtc", null)),
        }));
    }

    public Task<IResult> CaptureTextAsync(WebCaller caller, WebTextCapture request, bool daily, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || !TryMarkdown(request.Markdown, out var body))
            return InvalidText("Enter some text within the note length limit.");

        return PushAsync(caller, null, async (scope, token) =>
        {
            if (scope.Account.PersonalSpaceId is not { } space || scope.Account.ProfileId is null) return Refuse("setup-required");
            var operation = Operation(daily ? "daily-append" : "pad-note", scope, request.RequestId);
            if (await LoggedAsync(scope.AccountId, operation, token)) return new([]);

            var now = time.GetUtcNow();
            return daily ? await AppendDailyAsync(scope, space, operation, body, now, token)
                : await CreatePadAsync(scope, space, operation, body, now, token);
        }, ct);
    }

    private async Task<PreparedPush> CreatePadAsync(ReadScope scope, Guid space, Guid operation, string body, DateTimeOffset now, CancellationToken ct)
    {
        var key = operation.ToString("D");
        // Stable entity ID also protects a note replay after the sync journal has expired.
        var rows = await db.SyncEntities.AsNoTracking().Where(row => row.AccountId == scope.AccountId && row.Kind == "pad").ToListAsync(ct);
        if (rows.Any(row => row.EntityKey == key)) return new([]);

        var last = rows.Where(row => row.PurgedAt is null && row.MovedTo is null).Select(row => new WebEntity(row))
            .Where(row => !row.IsDeleted && row.Id("create", "SpaceId") == space)
            .Select(row => row.Number("position", "Position") ?? 0).DefaultIfEmpty(-1024).Max();
        var hlc = await changes.NextHlcAsync(scope.AccountId, "pad", key, ct);
        return new([WithId(operation, "pad", key, new()
        {
            ["create"] = Group(hlc, ("SpaceId", space.ToString("D")), ("Kind", 0L), ("CreatedAtUtc", Instant(now))),
            ["text"] = Group(hlc, ("RawMarkdown", body)),
            ["position"] = Group(hlc, ("Position", NextPosition(last))),
            ["archived"] = Group(hlc, ("ArchivedAtUtc", null)),
            ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
        })], Atomic: true);
    }

    private async Task<PreparedPush> AppendDailyAsync(ReadScope scope, Guid space, Guid operation, string body, DateTimeOffset now, CancellationToken ct)
    {
        var (today, _) = await read.LocalDayAsync(scope.Account, now, ct);
        var date = DateText(today)!;
        var spaceKey = space.ToString("D");
        var row = await db.SyncEntities.FromSqlInterpolated($"""
            SELECT * FROM "SyncEntities" WHERE "StreamId" = {scope.AccountId} AND "Kind" = 'page'
              AND "PurgedAt" IS NULL AND "MovedTo" IS NULL AND "Groups" -> 'create' -> 'values' ->> 'SpaceId' = {spaceKey}
              AND "Groups" -> 'create' -> 'values' ->> 'DailyDate' = {date}
            ORDER BY ("Groups" -> 'deleted' -> 'values' ->> 'DeletedAtUtc' IS NOT NULL), "EntityKey" LIMIT 1
            """).AsNoTracking().FirstOrDefaultAsync(ct);
        var stored = row is null ? null : new WebEntity(row);
        var key = row?.EntityKey ?? NameBasedId.Create(NameBasedId.Names.DailyPage(spaceKey, today)).ToString("D");
        var existing = stored is { IsDeleted: false } ? (stored.Text("text", "RawMarkdown") ?? "").TrimEnd('\r', '\n') : "";
        var addition = body.Trim('\r', '\n');
        if (!TryMarkdown(existing.Length == 0 ? addition + "\n" : $"{existing}\n\n{addition}\n", out var combined))
            return Refuse("daily-page-full");

        var hlc = await changes.NextHlcAsync(scope.AccountId, "page", key, ct);
        var groups = new Dictionary<string, SyncGroupState> { ["text"] = Group(hlc, ("RawMarkdown", combined)) };
        if (stored is not { IsDeleted: false })
        {
            groups["title"] = Group(hlc, ("Title", date));
            groups["deleted"] = Group(hlc, ("DeletedAtUtc", null));
            if (stored is null)
            {
                groups["create"] = Group(hlc, ("SpaceId", spaceKey), ("DailyDate", date), ("CreatedAtUtc", Instant(now)));
                groups["tree"] = Group(hlc, ("ParentPageId", null));
                groups["position"] = Group(hlc, ("Position", 0L));
            }
        }

        return new([WithId(operation, "page", key, groups)], Atomic: true);
    }

    private IncomingChange Diary(Guid id, Guid task, Guid profile, string body, DateTimeOffset now)
    {
        var hlc = new HybridClock(ServerChangeWriter.DeviceId, time).TickLocal();
        var stamp = Instant(now);
        return WithId(id, "diary_entry", id.ToString("D"), new()
        {
            ["create"] = Group(hlc, ("TaskId", task.ToString("D")), ("AuthorProfileId", profile.ToString("D")), ("EntryAtUtc", stamp), ("CreatedAtUtc", stamp)),
            ["entry"] = Group(hlc, ("RawMarkdown", body), ("EditedAtUtc", null)),
            ["deleted"] = Group(hlc, ("DeletedAtUtc", null), ("RemovedByOwner", 0L)),
        });
    }

    private static Guid Operation(string kind, ReadScope scope, Guid request, string target = "") =>
        NameBasedId.Create($"pwa:{scope.AccountId:D}:{kind}:{target}:{request:D}");

    private Task<bool> DiarySavedAsync(Guid stream, Guid operation, CancellationToken ct)
    {
        var key = operation.ToString("D");
        return db.SyncEntities.AsNoTracking().AnyAsync(row => row.AccountId == stream && row.Kind == "diary_entry" && row.EntityKey == key, ct);
    }

    private Task<bool> LoggedAsync(Guid stream, Guid operation, CancellationToken ct) =>
        db.SyncChanges.AsNoTracking().AnyAsync(row => row.AccountId == stream && row.ChangeId == operation, ct);

    private static IncomingChange WithId(Guid id, string kind, string key, Dictionary<string, SyncGroupState> groups) =>
        new(id.ToString("D"), SyncChange.Upsert(id.ToString("D"), kind, key, groups), null);

    private static Task<IResult> InvalidText(string message) => Task.FromResult<IResult>(Results.Problem(message, statusCode: 400));

    private static bool TryMarkdown(string? text, out string normalized)
    {
        normalized = "";
        try { normalized = TaskNotes.Normalize(text); }
        catch (DomainValidationException) { return false; }
        return !string.IsNullOrWhiteSpace(normalized);
    }
}
