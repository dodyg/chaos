using Chaos.Domain.Validation;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Web;


internal sealed partial class WebTaskWrites
{
    public Task<WriteOutcome> ReplyAsync(WebCaller caller, Guid taskId, WebTextCapture request, CancellationToken ct)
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

    /// <summary>Rewrites the text of a pad note. Drawings are not text, so they are not edited here.</summary>
    public Task<WriteOutcome> EditPadAsync(WebCaller caller, Guid noteId, WebTextCapture request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || !TryMarkdown(request.Markdown, out var body))
            return InvalidText("Enter some text within the note length limit.");

        return PushAsync(caller, null, async (scope, token) =>
        {
            if (await read.PadItemAsync(scope, noteId, token) is not { } note) return Refuse("not-found");
            if (note.Kind != 0 || !note.CanChange || note.SpaceId is not { } space) return Refuse(SyncRejection.Forbidden);

            var stream = scope.StreamOf(space);
            var operation = Operation("pad-edit", scope, request.RequestId, noteId.ToString("D"));
            if (await LoggedAsync(stream, operation, token)) return new([]);
            if (body == note.Markdown) return new([]);

            var key = noteId.ToString("D");
            var hlc = await changes.NextHlcAsync(stream, "pad", key, token);
            return new([WithId(operation, "pad", key, new() { ["text"] = Group(hlc, ("RawMarkdown", body)) })], Atomic: true);
        }, ct);
    }

    private static string? PageTitle(string? raw)
    {
        var title = raw?.Trim();
        return title is { Length: > 0 and <= 200 } && !title.Contains('\n') && !title.Contains('\r') ? title : null;
    }

    /// <summary>The page, if it can be a parent in <paramref name="space"/>: it exists, is not a daily page, and is not <paramref name="moving"/> or under it.</summary>
    private static bool CanBeParent(IReadOnlyDictionary<Guid, WebPage> pages, Guid parent, Guid space, Guid? moving)
    {
        var seen = new HashSet<Guid>();
        for (Guid? current = parent; current is { } id; current = pages.GetValueOrDefault(id)?.ParentId)
        {
            if (!seen.Add(id) || id == moving) return false;
            if (!pages.TryGetValue(id, out var page)) return false;
            if (id == parent && (page.DailyDate is not null || page.SpaceId != space)) return false;
        }
        return true;
    }

    private static long LastSibling(IEnumerable<WebPage> pages, Guid space, Guid? parent, Guid? except) =>
        pages.Where(page => page.SpaceId == space && page.DailyDate is null && page.ParentId == parent && page.Id != except)
            .Select(page => page.Position).DefaultIfEmpty(-1024).Max();

    public Task<WriteOutcome> CreatePageAsync(WebCaller caller, WebCreatePageRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || PageTitle(request.Title) is not { } title)
            return InvalidText("Give the page a one-line title of up to 200 characters.");
        var markdown = request.Markdown ?? "";
        try { markdown = TaskNotes.Normalize(markdown); }
        catch (DomainValidationException) { return InvalidText("This page is over the text limit."); }

        return PushAsync(caller, null, async (scope, token) =>
        {
            if (scope.Account.PersonalSpaceId is not { } space) return Refuse("setup-required");
            var key = request.RequestId.ToString("D");
            var operation = Operation("page-create", scope, request.RequestId);
            if (await LoggedAsync(scope.AccountId, operation, token) || await db.EntityExistsAsync(scope.AccountId, "page", key, token)) return new([]);

            var pages = await read.PagesAsync(scope, token);
            if (request.ParentId is { } parent && !CanBeParent(pages.ToDictionary(page => page.Id), parent, space, null)) return Refuse("parent-invalid");

            var now = time.GetUtcNow();
            var hlc = await changes.NextHlcAsync(scope.AccountId, "page", key, token);
            return new([WithId(operation, "page", key, new()
            {
                ["create"] = Group(hlc, ("SpaceId", space.ToString("D")), ("DailyDate", null), ("CreatedAtUtc", Instant(now))),
                ["title"] = Group(hlc, ("Title", title)),
                ["text"] = Group(hlc, ("RawMarkdown", markdown)),
                ["tree"] = Group(hlc, ("ParentPageId", request.ParentId?.ToString("D"))),
                ["position"] = Group(hlc, ("Position", NextPosition(LastSibling(pages, space, request.ParentId, null)))),
                ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
            })], Atomic: true);
        }, ct);
    }

    public Task<WriteOutcome> DeletePadAsync(WebCaller caller, Guid noteId, WebDeletePadRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) return InvalidText("Send a request ID.");

        return PushAsync(caller, null, async (scope, token) =>
        {
            // A retry finds the note already gone, so the request ID is checked first.
            var operation = Operation("pad-delete", scope, request.RequestId, noteId.ToString("D"));
            if (await db.ChangeLoggedAsync(scope.StreamIds, operation, token)) return new([]);
            if (await read.PadItemAsync(scope, noteId, token) is not { } note) return Refuse("not-found");
            if (!note.CanChange || note.SpaceId is not { } space) return Refuse(SyncRejection.Forbidden);

            var stream = scope.StreamOf(space);
            var key = noteId.ToString("D");
            var hlc = await changes.NextHlcAsync(stream, "pad", key, token);
            return new([WithId(operation, "pad", key, new() { ["deleted"] = Group(hlc, ("DeletedAtUtc", Instant(time.GetUtcNow()))) })], Atomic: true);
        }, ct);
    }

    public Task<WriteOutcome> DeletePageAsync(WebCaller caller, Guid pageId, WebDeletePageRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) return InvalidText("Send a request ID.");

        return PushAsync(caller, null, async (scope, token) =>
        {
            // A retry finds the page already gone, so the request ID is checked first.
            var root = Operation("page-delete", scope, request.RequestId, pageId.ToString("D"));
            if (await db.ChangeLoggedAsync(scope.StreamIds, root, token)) return new([]);
            if (await read.PageAsync(scope, pageId, token) is not { } page) return Refuse("not-found");
            if (!page.CanChange || page.SpaceId is not { } space) return Refuse(SyncRejection.Forbidden);

            var pages = (await read.PagesAsync(scope, token)).Where(item => item.SpaceId == space).ToArray();
            var children = pages.Where(item => item.ParentId is not null).ToLookup(item => item.ParentId!.Value);
            var doomed = new List<Guid>();
            var seen = new HashSet<Guid>();
            for (var queue = new Queue<Guid>([pageId]); queue.Count > 0;)
            {
                var id = queue.Dequeue();
                if (!seen.Add(id)) continue;
                doomed.Add(id);
                foreach (var child in children[id]) queue.Enqueue(child.Id);
            }

            var stream = scope.StreamOf(space);
            var stamp = Instant(time.GetUtcNow());
            var batch = new List<IncomingChange>();
            foreach (var id in doomed)
            {
                var key = id.ToString("D");
                var hlc = await changes.NextHlcAsync(stream, "page", key, token);
                // The first change carries the request's ID so a retry is recognised; the others are named after their page.
                var change = id == pageId ? root : Operation("page-delete", scope, request.RequestId, key);
                batch.Add(WithId(change, "page", key, new() { ["deleted"] = Group(hlc, ("DeletedAtUtc", stamp)) }));
            }
            return new(batch, Atomic: true);
        }, ct);
    }

    public Task<WriteOutcome> MovePageAsync(WebCaller caller, Guid pageId, WebMovePageRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) return InvalidText("Choose where to move the page.");

        return PushAsync(caller, null, async (scope, token) =>
        {
            if (await read.PageAsync(scope, pageId, token) is not { } page) return Refuse("not-found");
            if (!page.CanChange || page.SpaceId is not { } space) return Refuse(SyncRejection.Forbidden);
            if (page.DailyDate is not null) return Refuse("daily-page");

            var stream = scope.StreamOf(space);
            var operation = Operation("page-move", scope, request.RequestId, pageId.ToString("D"));
            if (await LoggedAsync(stream, operation, token) || page.ParentId == request.ParentId) return new([]);

            var pages = await read.PagesAsync(scope, token);
            if (request.ParentId is { } parent && !CanBeParent(pages.ToDictionary(item => item.Id), parent, space, pageId)) return Refuse("parent-invalid");

            var key = pageId.ToString("D");
            var hlc = await changes.NextHlcAsync(stream, "page", key, token);
            return new([WithId(operation, "page", key, new()
            {
                ["tree"] = Group(hlc, ("ParentPageId", request.ParentId?.ToString("D"))),
                ["position"] = Group(hlc, ("Position", NextPosition(LastSibling(pages, space, request.ParentId, pageId)))),
            })], Atomic: true);
        }, ct);
    }

    /// <summary>Changes a page's title and Markdown. The fields sync like the desktop's, so the later edit of each wins.</summary>
    public Task<WriteOutcome> EditPageAsync(WebCaller caller, Guid pageId, WebEditPageRequest request, CancellationToken ct)
    {
        var title = request.Title?.Trim();
        if (request.RequestId == Guid.Empty || (title is null && request.Markdown is null))
            return InvalidText("Send a title or text to change.");
        if (title is not null && (title.Length is 0 or > 200 || title.Contains('\n') || title.Contains('\r')))
            return InvalidText("Give the page a one-line title of up to 200 characters.");
        var markdown = request.Markdown;
        if (markdown is not null)
        {
            try { markdown = TaskNotes.Normalize(markdown); }
            catch (DomainValidationException) { return InvalidText("This page is over the text limit."); }
        }

        return PushAsync(caller, null, async (scope, token) =>
        {
            if (await read.PageAsync(scope, pageId, token) is not { } page) return Refuse("not-found");
            if (!page.CanChange || page.SpaceId is not { } space) return Refuse(SyncRejection.Forbidden);

            var stream = scope.StreamOf(space);
            var operation = Operation("page-edit", scope, request.RequestId, pageId.ToString("D"));
            if (await LoggedAsync(stream, operation, token)) return new([]);

            var key = pageId.ToString("D");
            var groups = new Dictionary<string, SyncGroupState>();
            var hlc = await changes.NextHlcAsync(stream, "page", key, token);
            // A daily page is named by its date, so only its text can change.
            if (title is not null && page.DailyDate is null && title != page.Title) groups["title"] = Group(hlc, ("Title", title));
            if (markdown is not null && markdown != page.Markdown) groups["text"] = Group(hlc, ("RawMarkdown", markdown));
            return groups.Count == 0 ? new([]) : new([WithId(operation, "page", key, groups)], Atomic: true);
        }, ct);
    }

    public Task<WriteOutcome> RespondAsync(WebCaller caller, Guid taskId, Guid delegationId, WebDelegationResponse request, CancellationToken ct)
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
            var sender = from is { } fromId ? await db.MemberAsync(stream, fromId, token) : null;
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

    public Task<WriteOutcome> CaptureTextAsync(WebCaller caller, WebTextCapture request, bool daily, CancellationToken ct)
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
        var rows = await db.PadRowsAsync(scope.AccountId, ct);
        if (rows.Any(row => row.EntityKey == key)) return new([]);

        // A new note goes first, as on the desktop: a rank below the current first one. Ranks stay non-negative, so when the first note
        // has no room above it the visible notes move down together (the desktop's own rule) and the new one takes the top.
        const long gap = 1024, topBase = gap * 1_000_000;
        var shown = rows.Where(row => row.PurgedAt is null && row.MovedTo is null).Select(row => (Row: row, Entity: new WebEntity(row)))
            .Where(item => !item.Entity.IsDeleted && item.Entity.Instant("archived", "ArchivedAtUtc") is null && item.Entity.Id("create", "SpaceId") == space)
            .Select(item => (item.Row.EntityKey, Position: item.Entity.Number("position", "Position") ?? 0))
            .OrderBy(item => item.Position).ThenBy(item => item.EntityKey, StringComparer.Ordinal).ToList();
        var position = shown.Count == 0 ? topBase : shown[0].Position >= gap ? shown[0].Position - gap : topBase;
        var hlc = await changes.NextHlcAsync(scope.AccountId, "pad", key, ct);
        var batch = new List<IncomingChange>
        {
            WithId(operation, "pad", key, new()
            {
                ["create"] = Group(hlc, ("SpaceId", space.ToString("D")), ("Kind", 0L), ("CreatedAtUtc", Instant(now))),
                ["text"] = Group(hlc, ("RawMarkdown", body)),
                ["position"] = Group(hlc, ("Position", position)),
                ["archived"] = Group(hlc, ("ArchivedAtUtc", null)),
                ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
            }),
        };
        if (shown.Count > 0 && shown[0].Position < gap)
        {
            for (var index = 0; index < shown.Count; index++)
            {
                var moved = await changes.NextHlcAsync(scope.AccountId, "pad", shown[index].EntityKey, ct);
                batch.Add(Upsert("pad", shown[index].EntityKey, new() { ["position"] = Group(moved, ("Position", topBase + (gap * (index + 1)))) }));
            }
        }

        return new(batch, Atomic: true);
    }

    private async Task<PreparedPush> AppendDailyAsync(ReadScope scope, Guid space, Guid operation, string body, DateTimeOffset now, CancellationToken ct)
    {
        var (today, _) = await read.LocalDayAsync(scope.Account, now, ct);
        var date = DateText(today)!;
        var spaceKey = space.ToString("D");
        var row = await db.DailyPageAsync(scope.AccountId, spaceKey, date, ct);
        var stored = row is null ? null : new WebEntity(row);
        var key = row?.EntityKey ?? NameBasedId.Create(NameBasedId.Names.DailyPage(spaceKey, today)).ToString("D");
        var existing = stored is { IsDeleted: false } ? (stored.Text("text", "RawMarkdown") ?? "").TrimEnd('\r', '\n') : "";
        var addition = body.Trim('\r', '\n');
        // Appending to locked text would break its envelope, and locked text cannot be appended elsewhere.
        if (LockedText.IsLocked(existing) || LockedText.IsLocked(addition)) return Refuse("page-locked");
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
        var hlc = new HybridClock(ServerDevice.Id, time).TickLocal();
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
        return db.EntityExistsAsync(stream, "diary_entry", key, ct);
    }

    private Task<bool> LoggedAsync(Guid stream, Guid operation, CancellationToken ct) =>
        db.ChangeLoggedAsync([stream], operation, ct);

    private static IncomingChange WithId(Guid id, string kind, string key, Dictionary<string, SyncGroupState> groups) =>
        new(id.ToString("D"), SyncChange.Upsert(id.ToString("D"), kind, key, groups), null);

    private static Task<WriteOutcome> InvalidText(string message) => Task.FromResult(WriteOutcome.Problem(message, 400));

    private static bool TryMarkdown(string? text, out string normalized)
    {
        normalized = "";
        try { normalized = TaskNotes.Normalize(text); }
        catch (DomainValidationException) { return false; }
        return !string.IsNullOrWhiteSpace(normalized);
    }
}
