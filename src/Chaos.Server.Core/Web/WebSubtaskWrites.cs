using Chaos.Domain.Validation;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Web;

internal sealed partial class WebTaskWrites
{
    private const long SubtaskOpen = 0, SubtaskDone = 4;

    private static string? SubtaskTitle(string? raw)
    {
        var title = raw?.Trim();
        return title is { Length: > 0 } && title.EnumerateRunes().Count() <= 500 ? title : null;
    }

    /// <summary>Adds a subtask at the end of the task's list. A retry with the same request ID finds it already there.</summary>
    public Task<WriteOutcome> AddSubtaskAsync(WebCaller caller, Guid taskId, WebAddSubtaskRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty || SubtaskTitle(request.Title) is not { } title)
            return Task.FromResult(WriteOutcome.Problem("Enter a subtask title of up to 500 characters.", 400));

        return PushAsync(caller, taskId, async (scope, token) =>
        {
            if (await read.TaskStateAsync(scope, taskId, token) is not { } state) return Refuse("not-found");
            if (!state.Task.CanChange) return Refuse(SyncRejection.Forbidden);

            var operation = Operation("subtask-add", scope, request.RequestId, taskId.ToString("D"));
            if (await LoggedAsync(state.StreamId, operation, token)) return new([]);

            var last = (await read.SubtasksAsync(state.StreamId, taskId, token)).Select(item => item.Position).DefaultIfEmpty(-1024).Max();
            var key = operation.ToString("D");
            var hlc = await changes.NextHlcAsync(state.StreamId, "subtask", key, token);
            return new([WithId(operation, "subtask", key, new()
            {
                ["create"] = Group(hlc, ("TaskId", taskId.ToString("D")), ("CreatedAtUtc", Instant(time.GetUtcNow()))),
                ["title"] = Group(hlc, ("Title", title)),
                ["notes"] = Group(hlc, ("Notes", "")),
                ["status"] = Group(hlc, ("Status", SubtaskOpen), ("CompletedAtUtc", null), ("CancelledAtUtc", null)),
                ["position"] = Group(hlc, ("Position", NextPosition(last))),
                ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
            })], Atomic: true);
        }, ct);
    }

    /// <summary>Changes a subtask's title and notes. A field left out stays as it is.</summary>
    public Task<WriteOutcome> EditSubtaskAsync(WebCaller caller, Guid subtaskId, WebEditSubtaskRequest request, CancellationToken ct)
    {
        var title = request.Title is null ? null : SubtaskTitle(request.Title);
        if (request.Title is not null && title is null)
            return Task.FromResult(WriteOutcome.Problem("Enter a subtask title of up to 500 characters.", 400));
        string? notes = null;
        if (request.Notes is not null)
        {
            try { notes = TaskNotes.Normalize(request.Notes); }
            catch (DomainValidationException) { return Task.FromResult(WriteOutcome.Problem("The notes are too long.", 400)); }
        }

        return PushAsync(caller, null, async (scope, token) =>
        {
            if (await read.SubtaskStateAsync(scope, subtaskId, token) is not { } found) return Refuse("not-found");
            if (!found.Task.Task.CanChange) return Refuse(SyncRejection.Forbidden);

            var groups = new Dictionary<string, SyncGroupState>();
            var key = subtaskId.ToString("D");
            var hlc = await changes.NextHlcAsync(found.Task.StreamId, "subtask", key, token);
            if (title is not null && title != found.Subtask.Title) groups["title"] = Group(hlc, ("Title", title));
            if (notes is not null && notes != (found.Subtask.Notes ?? "")) groups["notes"] = Group(hlc, ("Notes", notes));
            return groups.Count == 0 ? new([]) : new([Upsert("subtask", key, groups)], Atomic: true);
        }, ct);
    }

    /// <summary>Marks a subtask done, or open again. Doing either twice changes nothing.</summary>
    public Task<WriteOutcome> SetSubtaskDoneAsync(WebCaller caller, Guid subtaskId, bool done, CancellationToken ct) =>
        PushAsync(caller, null, async (scope, token) =>
        {
            if (await read.SubtaskStateAsync(scope, subtaskId, token) is not { } found) return Refuse("not-found");
            if (!found.Task.Task.CanChange) return Refuse(SyncRejection.Forbidden);
            if (done ? found.Subtask.Status == SubtaskDone : found.Subtask.Status == SubtaskOpen) return new([]);

            var key = subtaskId.ToString("D");
            var hlc = await changes.NextHlcAsync(found.Task.StreamId, "subtask", key, token);
            var status = done
                ? Group(hlc, ("Status", SubtaskDone), ("CompletedAtUtc", Instant(time.GetUtcNow())), ("CancelledAtUtc", null))
                : Group(hlc, ("Status", SubtaskOpen), ("CompletedAtUtc", null), ("CancelledAtUtc", null));
            return new([Upsert("subtask", key, new() { ["status"] = status })], Atomic: true);
        }, ct);
}
