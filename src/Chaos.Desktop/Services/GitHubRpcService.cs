using Chaos.Application.Activity;
using Chaos.Desktop.Platform;
using System.Text.Json;
using System.Globalization;
using Chaos.Application.Abstractions;
using Chaos.Application.Contracts;
using Chaos.Application.GitHub;
using NeoAstra.Rpc;
using Chaos.Infrastructure.GitHub;
using Chaos.Domain.Tasks;

namespace Chaos.Desktop.Services;

/// <summary>The space a GitHub request is about; null is the Personal space.</summary>
public sealed record GitHubStatusRequest(string? SpaceId = null);
public sealed record GitHubTaskSyncRequest(string TaskId);
public sealed record GitHubAttachmentRequest(string TaskId, string Url);
public sealed record GitHubAttachmentResponse(bool Ok, string? ContentType, string? Base64, string? IssueUrl, TaskErrorResponse? Error);
public sealed record GitHubSelfAssignmentRequest(string OperationId, string TaskId, bool Assigned);
public sealed record GitHubTaskActionRequest(string OperationId, string TaskId, string ExpectedVersion);
public sealed record GitHubPullRequestDto(string Number, string Title, string State, string Review, string Url, string Repository);
public sealed record GitHubTaskSyncResponse(bool Ok, bool Connected, bool Pending, string? State, TaskErrorResponse? Error, bool? AssignedToMe = null, bool PostDiaryByDefault = false,
    string? LinkVersion = null, bool HasConflict = false, string? SyncError = null, string? IssueUrl = null, string? Repository = null, bool DueDateManaged = false, bool Syncing = false, IReadOnlyList<string>? Assignees = null,
    bool CanManage = false, IReadOnlyList<GitHubPullRequestDto>? PullRequests = null, IReadOnlyList<string>? UnsentAssignees = null, string? PostedAs = null, bool CommentsSigned = false);
public sealed record GitHubConnectRequest(string OperationId, string? SpaceId = null);
public sealed record GitHubCandidatesRequest(string? Cursor, string? SpaceId = null);
public sealed record GitHubLookupRequest(string Owner, string Name, string? SpaceId = null);
public sealed record GitHubChangeRequest(string OperationId, string Id, string ExpectedVersion, bool Paused);
public sealed record GitHubSettingsRequest(string OperationId, string Id, string ExpectedVersion, bool PostDiaryByDefault, bool CreateLabelsForTags);
public sealed record GitHubFilterDto(IReadOnlyList<string> Labels, string LabelMode, string Assignee, IReadOnlyList<string> Milestones, bool NoMilestone, int IncludeClosedDays);
public sealed record GitHubAddRequest(string OperationId, string ConnectionId, string ExpectedVersion, string Owner, string Name, string RepositoryId, string TargetContainerId, string? TargetSectionId, GitHubFilterDto Filter, bool MilestonesAsProjects, string? TaskCategory = null);
public sealed record GitHubUpdateRequest(string OperationId, string Id, string ExpectedVersion, string TargetContainerId, string? TargetSectionId, GitHubFilterDto Filter, bool MilestonesAsProjects, string? TaskCategory = null);
public sealed record GitHubConnectionDto(string Id, string Version, string AccountId, string AccountLogin, string State, bool PostDiaryByDefault, bool CreateLabelsForTags, string? RunnerDeviceName = null, bool IsRunner = false);
public sealed record GitHubRepositoryDto(string Id, string Version, string RepositoryId, string FullName, string State, string TargetContainerId, string? TargetSectionId, GitHubFilterDto Filter, bool MilestonesAsProjects, string TaskCategory, bool IsPrivate = false);
public sealed record GitHubCandidateDto(string RepositoryId, string Owner, string Name, string FullName, bool IsPrivate, bool HasIssues, bool AlreadyAdded);
public sealed record GitHubSectionDto(string Id, string Title);
public sealed record GitHubTargetDto(string Id, string Name, IReadOnlyList<GitHubSectionDto> Sections);
/// <summary><see cref="IsOwner"/> says this person manages the connection; <see cref="MemberCount"/> is who sees what it brings in.</summary>
public sealed record GitHubStatusResponse(bool Ok, GitHubConnectionDto? Connection, IReadOnlyList<GitHubRepositoryDto> Repositories, IReadOnlyList<GitHubTargetDto> Targets, TaskErrorResponse? Error, GitHubSyncDto? Sync = null,
    bool IsOwner = false, string? SpaceId = null, string? SpaceName = null, int MemberCount = 1, int SyncIntervalMinutes = 5);
public sealed record GitHubSyncIntervalRequest(int Minutes);
public sealed record GitHubOperationResponse(bool Ok, TaskErrorResponse? Error);
public sealed record GitHubCandidatesResponse(bool Ok, IReadOnlyList<GitHubCandidateDto> Repositories, string? NextCursor, TaskErrorResponse? Error);

public sealed record GitHubSyncRequest(string? RepositoryId, string? SpaceId = null);
public sealed record GitHubSyncDto(bool Running, string? StartedAtUtc, string? FinishedAtUtc, int? Created, int? Updated, int? CommentChanges, int? Conflicts, bool MorePages, TaskErrorResponse? Error, string? CurrentRepositoryId = null);
public sealed record GitHubSyncResponse(bool Ok, GitHubSyncDto? Sync, TaskErrorResponse? Error);

[NeoRpcService("github", Version = 1)]
public sealed class GitHubRpcService(GitHubConnectionCommands commands, IApplicationStore store, GitHubSyncEngine? sync = null, GitHubCliClient? attachments = null, GitHubSyncScheduler? scheduler = null)
{
    [NeoRpcMethod("status")]
    public ValueTask<GitHubStatusResponse> StatusAsync(GitHubStatusRequest request, CancellationToken ct) =>
        Rpc.Run<GitHubStatusResponse>("github.status", async () => {
            var status = await commands.StatusAsync(request.SpaceId, ct);
            var (targets, members) = await store.QueryAsync(async (s, token) =>
            {
                var (_, space) = await GitHubSpaces.ResolveAsync(s, request.SpaceId, token);
                var result = new List<GitHubTargetDto>();
                foreach (var container in (await s.Containers.ListBySpaceAsync(space.Id, token)).Where(c => c.ArchivedAtUtc is null))
                    result.Add(new(container.Id, container.Name, (await s.Sections.ListByContainerAsync(container.Id, token)).Select(section => new GitHubSectionDto(section.Id, section.Title)).ToArray()));
                return (result, space.Kind == SpaceKind.Shared ? (await s.People.ListAsync(space.Id, token)).Count(person => !person.Former) : 1);
            }, ct);
            return new(true, status.Connection is { } c ? new(c.Id, Number(c.Version), Number(c.AccountId), c.AccountLogin, c.State switch { 0 => "Active", 1 => "Paused", _ => "NeedsSignIn" }, c.PostDiaryByDefault, c.CreateLabelsForTags, c.RunnerDeviceName, status.IsRunner) : null,
                status.Repositories.Select(r => new GitHubRepositoryDto(r.Id, Number(r.Version), Number(r.RepositoryId), r.FullName, r.State switch { 0 => "Active", 1 => "Paused", _ => "Unavailable" }, r.TargetContainerId, r.TargetSectionId, ReadFilter(r.FilterJson), r.MilestonesAsProjects, r.TaskCategory.ToString(), r.IsPrivate)).ToArray(), targets, null, SyncStatus(status.Connection),
                status.IsOwner, status.SpaceId, status.SpaceName, members, await commands.GetSyncIntervalMinutesAsync(ct));
        },
            error => new(false, null, [], [], error));

    [NeoRpcMethod("taskSync")]
    public ValueTask<GitHubTaskSyncResponse> TaskSyncAsync(GitHubTaskSyncRequest request, CancellationToken ct) =>
        Rpc.Run<GitHubTaskSyncResponse>("github.taskSync", async () => {
            return await store.QueryAsync(async (s, token) =>
            {
                var profile = await s.Profiles.GetPrimaryAsync(token) ?? throw AppException.NotFound("Local profile is unavailable.");
                var task = await s.Tasks.GetIncludingDeletedAsync(request.TaskId, token) ?? throw AppException.NotFound("Task was not found.");
                var space = await s.Spaces.GetAsync(task.SpaceId, token) ?? throw AppException.NotFound("Task was not found.");
                var link = await s.GitHub.FindLinkByTaskAsync(task.Id, token);
                if (link is null || link.State == 4) return new GitHubTaskSyncResponse(true, false, false, null, null);
                var c = await s.GitHub.GetConnectionAsync(link.ConnectionId, token);
                if (c is null || c.DeletedAtUtc is not null || !await GitHubSpaces.IsMemberAsync(s, space, profile, token)) return new(true, false, false, null, null);
                var repo = await s.GitHub.GetRepositoryAsync(link.RepositorySubscriptionId, token);
                var state = c.State == 1 || repo?.State == 1 ? "Paused" : c.State == 2 ? "Needs sign-in" : link.State switch { 0 when link.LastErrorKind is not null => "Needs attention", 0 => "Linked", 1 => "Out of scope", 2 => "Unavailable", _ => "Ignored" };
                var baseline = StoredJsonFormats.ReadSnapshot<GitHubIssueSnapshot>(link.BaseJson);
                var assigned = link.LocalAssigneeIntent is { } intent ? intent == 1 : baseline?.AssigneeIds.Contains(c.AccountId);
                var assignees = Assignees(baseline, link.LocalAssigneeIntent, c.AccountLogin);
                var error = link.LastErrorKind is { } kind && Enum.IsDefined((GitHubErrorKind)kind) ? Error(new((GitHubErrorKind)kind)).Message : null;
                var activity = sync?.TaskStatus(task.Id);
                if (link.LocalDirty && error is null && activity?.GitHubError is { } failure) error = Error(new(failure)).Message;
                if (link.LocalDirty && error is null && activity?.AppError is { } appError) error = TaskRpcService.ToErrorResponse(appError).Message;
                var pullRequests = (await s.GitHub.ListPullRequestLinksAsync(link.Id, token))
                    .Select(pr => new GitHubPullRequestDto(Number(pr.Number), pr.Title, PullRequestState(pr.State), ReviewState(pr.ReviewState), pr.Url, pr.RepositoryFullName)).ToArray();
                IReadOnlyList<string> unsent = [];
                if (space.Kind == SpaceKind.Shared)
                {
                    var people = await s.People.ListAsync(space.Id, token);
                    unsent = (await s.Tasks.ListAssigneesAsync(task.Id, token)).Where(row => row.DeletedAtUtc is null)
                        .Select(row => people.FirstOrDefault(person => string.Equals(person.ActorId, "person:" + row.MemberId, StringComparison.OrdinalIgnoreCase)))
                        .Where(person => person is not null && string.IsNullOrEmpty(person.GitHubLogin)).Select(person => person!.DisplayName).ToArray();
                }
                return new(true, true, link.LocalDirty, state, null, assigned, c.PostDiaryByDefault, Number(link.Version), link.ConflictNoticeUtc is not null,
                    error, GitHubIssueAddress.TryParse(link.HtmlUrl, out var address) ? address.WebUrl : null, repo?.FullName, baseline?.MilestoneDue is not null, activity?.Running == true, assignees,
                    await GitHubSpaces.IsOwnerAsync(s, space, profile, token), pullRequests, unsent, c.AccountLogin, space.Kind == SpaceKind.Shared);
            }, ct);
        },
            error => new(false, false, false, null, error));

    /// <summary>Issue assignees as last seen on GitHub, with a pending "Assign me" change already applied. Null when unknown.</summary>
    public static IReadOnlyList<string>? Assignees(GitHubIssueSnapshot? baseline, int? localIntent, string accountLogin)
    {
        if (baseline?.DisplayAssignees() is not { } known) return null;
        var result = known.Where(l => !l.Equals(accountLogin, StringComparison.OrdinalIgnoreCase)).ToList();
        if (localIntent is { } intent ? intent == 1 : known.Contains(accountLogin, StringComparer.OrdinalIgnoreCase)) result.Insert(0, accountLogin);
        return result;
    }

    public static string PullRequestState(int state) => state switch { 1 => "Draft", 2 => "Merged", 3 => "Closed", _ => "Open" };
    public static string ReviewState(int state) => state switch { 1 => "Approved", 2 => "Changes requested", 3 => "Review required", _ => "None" };

    [NeoRpcMethod("attachment")]
    public async ValueTask<GitHubAttachmentResponse> AttachmentAsync(GitHubAttachmentRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.attachment");
        string? issueUrl = null;
        try
        {
            if (attachments is null) throw new AppException(AppErrorKind.UnsupportedCapability, "GitHub attachments are unavailable.");
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || request.Url.Length > 512)
                throw AppException.Validation("url", "Invalid attachment URL.");
            var context = await store.QueryAsync(async (s, token) =>
            {
                var profile = await s.Profiles.GetPrimaryAsync(token) ?? throw AppException.NotFound("Local profile is unavailable.");
                var task = await s.Tasks.GetIncludingDeletedAsync(request.TaskId, token);
                if (task is null || task.DeletedAtUtc is not null || !task.Notes.Contains(request.Url, StringComparison.Ordinal))
                    throw AppException.NotFound("Attachment was not found in this task.");
                var space = await s.Spaces.GetAsync(task.SpaceId, token) ?? throw AppException.NotFound("Task was not found.");
                if (!await GitHubSpaces.IsMemberAsync(s, space, profile, token)) throw AppException.NotFound("Attachment was not found in this task.");
                var link = await s.GitHub.FindLinkByTaskAsync(task.Id, token);
                if (link is null || link.State == 4) throw AppException.NotFound("Task is not connected to GitHub.");
                var connection = await s.GitHub.GetConnectionAsync(link.ConnectionId, token);
                if (connection is null || connection.DeletedAtUtc is not null) throw AppException.NotFound("GitHub connection is unavailable.");
                return (Account: new GitHubAccount(connection.AccountId, connection.AccountLogin), IssueUrl: GitHubIssueAddress.TryParse(link.HtmlUrl, out var address) ? address.WebUrl : null,
                    Owner: await GitHubSpaces.IsOwnerAsync(s, space, profile, token));
            }, ct);
            issueUrl = context.IssueUrl;
            // The connection's account is an owner's: a member's device makes no GitHub CLI call and opens the issue instead.
            if (!context.Owner) throw new AppException(AppErrorKind.UnsupportedCapability, "Open the issue on GitHub to see this image.");
            var image = await attachments.ReadAttachmentAsync(context.Account, url, ct);
            return new(true, image.ContentType, Convert.ToBase64String(image.Data), issueUrl, null);
        }
        catch (AppException e) { return new(false, null, null, issueUrl, TaskRpcService.ToErrorResponse(e)); }
        catch (GitHubApiException e) { return new(false, null, null, issueUrl, Error(e)); }
    }

    [NeoRpcMethod("syncNow")]
    public ValueTask<GitHubSyncResponse> SyncNowAsync(GitHubSyncRequest request, CancellationToken ct) =>
        Rpc.Run<GitHubSyncResponse>("github.syncNow", async () => {
            ct.ThrowIfCancellationRequested();
            var current = await commands.StatusAsync(request.SpaceId, ct);
            var connection = current.Connection ?? throw AppException.NotFound("Connect to GitHub first.");
            if (!current.IsOwner) throw AppException.Validation("spaceId", GitHubSpaces.OwnerOnly(current.SpaceName ?? "this space"));
            if (!current.IsRunner) throw AppException.Validation("runner", "GitHub sync runs on another device. Select this device in GitHub settings first.");
            if (sync is null) throw new AppException(AppErrorKind.UnsupportedCapability, "GitHub sync is not configured in this host.");
            var activity = sync.RequestSync(string.IsNullOrWhiteSpace(request.RepositoryId) ? null : request.RepositoryId, connection.Id);
            return new(true, MapSync(activity), null);
        },
            error => new(false, null, error));

    private GitHubSyncDto? SyncStatus(GitHubConnectionRecord? connection)
    {
        if (sync is null || connection is null) return null;
        var activity = sync.Status;
        if (activity.ConnectionId == connection.Id && activity.StartedAtUtc is not null) return MapSync(activity);
        var error = connection.LastErrorKind is { } kind && Enum.IsDefined((GitHubErrorKind)kind) ? Error(new((GitHubErrorKind)kind)) : null;
        return new(false, Instant(connection.LastSyncStartedUtc), Instant(connection.LastSyncCompletedUtc), null, null, null, null, false, error);
    }
    private GitHubSyncDto MapSync(GitHubSyncActivity state) => new(state.Running, Instant(state.StartedAtUtc), Instant(state.FinishedAtUtc),
        state.Result?.Created, state.Result?.Updated, state.Result?.CommentChanges, state.Result?.Conflicts, state.Result?.MorePages ?? false,
        state.AppError is { } app ? TaskRpcService.ToErrorResponse(app) : state.GitHubError is { } kind ? Error(new(kind)) : null,
        state.Running ? sync?.CurrentRepositoryId : null);
    private static string? Instant(DateTimeOffset? value) => value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    [NeoRpcMethod("connect")]
    public async ValueTask<GitHubOperationResponse> ConnectAsync(GitHubConnectRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.connect");
        return await Run(async () => { await commands.ConnectAsync(new(request.OperationId, request.SpaceId), ct); scheduler?.Wake(); });
    }
    [NeoRpcMethod("runOnThisDevice")]
    public async ValueTask<GitHubOperationResponse> RunOnThisDeviceAsync(GitHubChangeRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.runOnThisDevice");
        return await Run(async () =>
        {
            async Task Select() => await commands.RunOnThisDeviceAsync(Change(request), ct);
            if (sync is null) await Select();
            else await sync.RunPausedAsync(Select, ct);
            scheduler?.Wake();
        });
    }

    [NeoRpcMethod("listRepositories")]
    public async ValueTask<GitHubCandidatesResponse> ListRepositoriesAsync(GitHubCandidatesRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.listRepositories");
        try
        {
            var result = await commands.ListReachableRepositoriesAsync(request.Cursor, request.SpaceId, ct);
            return new(true, result.Repositories.Select(c => Candidate(c.Repository, c.AlreadyAdded)).ToArray(), result.NextCursor, null);
        }
        catch (AppException e) { return new(false, [], null, TaskRpcService.ToErrorResponse(e)); }
        catch (GitHubApiException e) { return new(false, [], null, Error(e)); }
    }
    [NeoRpcMethod("lookupRepository")]
    public async ValueTask<GitHubCandidatesResponse> LookupRepositoryAsync(GitHubLookupRequest request, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.lookupRepository");
        try { var result = await commands.LookupRepositoryAsync(request.Owner, request.Name, request.SpaceId, ct); return new(true, [Candidate(result.Repository, result.AlreadyAdded)], null, null); }
        catch (AppException e) { return new(false, [], null, TaskRpcService.ToErrorResponse(e)); }
        catch (GitHubApiException e) { return new(false, [], null, Error(e)); }
    }
    [NeoRpcMethod("addRepository")]
    public async ValueTask<GitHubOperationResponse> AddRepositoryAsync(GitHubAddRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.addRepository");
        return await Run(async () =>
        {
            var added = await commands.AddRepositoryAsync(new(r.OperationId, r.ConnectionId, Positive(r.ExpectedVersion), r.Owner, r.Name, Positive(r.RepositoryId), r.TargetContainerId, r.TargetSectionId, Filter(r.Filter), r.MilestonesAsProjects, Category(r.TaskCategory)), ct);
            await SyncRepositoryAsync(added, ct);
        });
    }
    [NeoRpcMethod("updateRepository")]
    public async ValueTask<GitHubOperationResponse> UpdateRepositoryAsync(GitHubUpdateRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.updateRepository");
        return await Run(async () =>
        {
            var updated = await commands.UpdateRepositoryAsync(new(r.OperationId, r.Id, Positive(r.ExpectedVersion), r.TargetContainerId, r.TargetSectionId, Filter(r.Filter), r.MilestonesAsProjects, Category(r.TaskCategory)), ct);
            await SyncRepositoryAsync(updated, ct);
        });
    }

    /// <summary>
    /// Syncs only the repository that was just added or changed, when this device runs its connection. Other repositories and
    /// connections keep to the sync schedule; if sync is paused or busy with another connection, the schedule picks this one up.
    /// </summary>
    private async Task SyncRepositoryAsync(GitHubRepositoryRecord repository, CancellationToken ct)
    {
        if (sync is null) return;
        var runs = (await commands.ScheduleAsync(ct)).Any(s => s.Status.Connection?.Id == repository.ConnectionId);
        if (!runs) return;
        try { sync.RequestSync(repository.Id, repository.ConnectionId); }
        catch (AppException) { System.Diagnostics.Trace.TraceInformation("GitHub repository sync deferred to the schedule."); }
    }
    [NeoRpcMethod("pauseConnection")]
    public async ValueTask<GitHubOperationResponse> PauseConnectionAsync(GitHubChangeRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.pauseConnection");
        return await Run(async () => { await Quiesce(async () => { await commands.SetConnectionPausedAsync(Change(r), ct); }, ct); });
    }
    [NeoRpcMethod("pauseRepository")]
    public async ValueTask<GitHubOperationResponse> PauseRepositoryAsync(GitHubChangeRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.pauseRepository");
        return await Run(async () => { await Quiesce(async () => { await commands.SetRepositoryPausedAsync(Change(r), ct); }, ct); });
    }
    [NeoRpcMethod("updateSettings")]
    public async ValueTask<GitHubOperationResponse> UpdateSettingsAsync(GitHubSettingsRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.updateSettings");
        return await Run(async () => { await commands.UpdateSettingsAsync(new(r.OperationId, r.Id, Positive(r.ExpectedVersion), r.PostDiaryByDefault, r.CreateLabelsForTags), ct); });
    }
    [NeoRpcMethod("setSyncInterval")]
    public async ValueTask<GitHubOperationResponse> SetSyncIntervalAsync(GitHubSyncIntervalRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.setSyncInterval");
        return await Run(async () => { await commands.SetSyncIntervalMinutesAsync(r.Minutes, ct); });
    }
    [NeoRpcMethod("setSelfAssignment")]
    public async ValueTask<GitHubOperationResponse> SetSelfAssignmentAsync(GitHubSelfAssignmentRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.setSelfAssignment");
        return await Run(async () => { await commands.SetSelfAssignmentAsync(new(r.OperationId, r.TaskId, r.Assigned), ct); sync?.RequestTaskSync(r.TaskId); });
    }
    [NeoRpcMethod("retryTask")]
    public async ValueTask<GitHubOperationResponse> RetryTaskAsync(GitHubTaskActionRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.retryTask");
        return await Run(async () => { await commands.RetryTaskAsync(new(r.OperationId, r.TaskId, Positive(r.ExpectedVersion)), ct); sync?.RequestTaskSync(r.TaskId, immediate: true); });
    }
    [NeoRpcMethod("dismissConflict")]
    public async ValueTask<GitHubOperationResponse> DismissConflictAsync(GitHubTaskActionRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.dismissConflict");
        return await Run(async () => { await commands.DismissConflictAsync(new(r.OperationId, r.TaskId, Positive(r.ExpectedVersion)), ct); });
    }
    [NeoRpcMethod("keepAsOrdinaryTask")]
    public async ValueTask<GitHubOperationResponse> KeepAsOrdinaryTaskAsync(GitHubTaskActionRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.keepAsOrdinaryTask");
        return await Run(async () => { await Quiesce(async () => { await commands.KeepAsOrdinaryTaskAsync(new(r.OperationId, r.TaskId, Positive(r.ExpectedVersion)), ct); }, ct); });
    }
    [NeoRpcMethod("removeRepository")]
    public async ValueTask<GitHubOperationResponse> RemoveRepositoryAsync(GitHubChangeRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.removeRepository");
        return await Run(async () => { await Quiesce(() => commands.RemoveRepositoryAsync(Change(r), ct), ct); });
    }
    [NeoRpcMethod("disconnect")]
    public async ValueTask<GitHubOperationResponse> DisconnectAsync(GitHubChangeRequest r, CancellationToken ct)
    {
        using var rpcScope = ActivityScope.Rpc("github.disconnect");
        return await Run(async () => { await Quiesce(() => commands.DisconnectAsync(Change(r), ct), ct); });
    }

    private async Task Quiesce(Func<Task> action, CancellationToken ct)
    {
        try { if (sync is null) await action(); else await sync.RunPausedAsync(action, ct); }
        finally { scheduler?.Wake(); }
    }

    private static GitHubFilterDto ReadFilter(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var milestone = root.TryGetProperty("milestone", out var m) ? m : default;
        var numbers = new List<long>();
        if (milestone.ValueKind == JsonValueKind.Number) numbers.Add(milestone.GetInt64());
        if (root.TryGetProperty("milestones", out var many) && many.ValueKind == JsonValueKind.Array) numbers.AddRange(many.EnumerateArray().Select(n => n.GetInt64()));
        return new(root.TryGetProperty("labels", out var labels) ? labels.EnumerateArray().Select(l => l.GetString()!).ToArray() : [],
            root.TryGetProperty("labelMode", out var mode) ? mode.GetString()! : "any",
            root.TryGetProperty("assignee", out var assignee) ? assignee.GetString()! : "any",
            numbers.Distinct().Order().Select(Number).ToArray(),
            milestone.ValueKind == JsonValueKind.String && milestone.GetString() == "none",
            root.TryGetProperty("includeClosedDays", out var days) ? days.GetInt32() : 0);
    }
    private static GitHubCandidateDto Candidate(GitHubRepository r, bool added) => new(Number(r.Id), r.Owner.Login, r.Name, r.FullName, r.Private, r.HasIssues, added);
    private static ChangeGitHubCommand Change(GitHubChangeRequest r) => new(r.OperationId, r.Id, Positive(r.ExpectedVersion), r.Paused);
    private static GitHubFilter Filter(GitHubFilterDto f) => new(f.Labels, f.LabelMode, f.Assignee, f.Milestones.Select(Positive).ToArray(), f.NoMilestone, f.IncludeClosedDays);
    private static CapacityCategory Category(string? value) => value switch { null or "Personal" => CapacityCategory.Personal, "Work" => CapacityCategory.Work, _ => throw AppException.Validation("taskCategory", "Choose Personal or Work.") };
    private static long Positive(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result > 0 ? result : throw AppException.Validation("id", "Use a positive numeric ID or version.");
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static async ValueTask<GitHubOperationResponse> Run(Func<Task> action)
    {
        try { await action(); return new(true, null); }
        catch (AppException e) { return new(false, TaskRpcService.ToErrorResponse(e)); }
        catch (GitHubApiException e) { return new(false, Error(e)); }
    }
    private static TaskErrorResponse Error(GitHubApiException e) => new("github" + e.Kind, e.Kind switch
    {
        GitHubErrorKind.CliUnavailable => "Install GitHub CLI 2.103.3 or newer in Program Files, then sign in with gh auth login.",
        GitHubErrorKind.Unauthorized => "Sign in or refresh your login outside Chaos using GitHub CLI, then connect again.",
        GitHubErrorKind.AccountMismatch => "The GitHub CLI credential does not match the connected account. Sign in to that account again.",
        GitHubErrorKind.Forbidden => "GitHub denied access. Check repository permissions and organization authorization.",
        GitHubErrorKind.NotFound => "GitHub could not find that repository or your account cannot access it.",
        GitHubErrorKind.RateLimited => "GitHub's request limit was reached. Try again after the limit resets.",
        GitHubErrorKind.Network => "GitHub could not be reached. Check your connection and try again.",
        _ => "GitHub could not complete the request. Reload and try again.",
    }, [], Guid.NewGuid().ToString("N"));
}
