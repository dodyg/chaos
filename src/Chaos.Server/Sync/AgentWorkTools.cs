using System.ComponentModel;
using Chaos.Sync;
using Microsoft.Extensions.AI;

namespace Chaos.Server.Sync;

/// <summary>
/// The work tools of PLAN3 12.2, 12.6 as Microsoft.Extensions.AI functions, with the names, descriptions and JSON schemas of
/// the local surface (<c>docs/mcp/tools.json</c>). Only the binding lives here; every rule is in <see cref="AgentWorkService"/>.
/// </summary>
public sealed class AgentWorkTools(AgentWorkService service)
{
    /// <summary>The work tools bound to one agent. Its ID closes over every call; it is never an argument the caller picks.</summary>
    public IReadOnlyList<AIFunction> For(Guid agentId) => new Bound(service, agentId).Functions;

    private sealed class Bound
    {
        private readonly AgentWorkService _service;
        private readonly Guid _agentId;

        public IReadOnlyList<AIFunction> Functions { get; }

        public Bound(AgentWorkService service, Guid agentId)
        {
            _service = service;
            _agentId = agentId;
            var type = typeof(Bound);
            Functions =
            [
                AIFunctionFactory.Create(type.GetMethod(nameof(ListSpacesAsync))!, this, AgentWorkToolNames.ListSpaces, AgentWorkToolNames.ListSpacesDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(ListTasksAsync))!, this, AgentWorkToolNames.ListTasks, AgentWorkToolNames.ListTasksDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(GetTaskAsync))!, this, AgentWorkToolNames.GetTask, AgentWorkToolNames.GetTaskDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(CreateTaskAsync))!, this, AgentWorkToolNames.CreateTask, AgentWorkToolNames.CreateTaskDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(UpdateTaskAsync))!, this, AgentWorkToolNames.UpdateTask, AgentWorkToolNames.UpdateTaskDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(AddUpdateAsync))!, this, AgentWorkToolNames.AddUpdate, AgentWorkToolNames.AddUpdateDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(AskForHelpAsync))!, this, AgentWorkToolNames.AskForHelp, AgentWorkToolNames.AskForHelpDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(HandBackAsync))!, this, AgentWorkToolNames.HandBack, AgentWorkToolNames.HandBackDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(ReadPadAsync))!, this, AgentWorkToolNames.ReadPad, AgentWorkToolNames.ReadPadDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(ProposeTasksAsync))!, this, AgentWorkToolNames.ProposeTasks, AgentWorkToolNames.ProposeTasksDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(ReadPageAsync))!, this, AgentWorkToolNames.ReadPage, AgentWorkToolNames.ReadPageDescription),
                AIFunctionFactory.Create(type.GetMethod(nameof(WritePageAsync))!, this, AgentWorkToolNames.WritePage, AgentWorkToolNames.WritePageDescription),
            ];
        }

        public Task<ListSpacesResult> ListSpacesAsync(CancellationToken cancellationToken) => _service.ListSpacesAsync(_agentId, cancellationToken);

        public Task<ListTasksResult> ListTasksAsync(
            [Description("Only tasks of this list ID.")] string? listId = null,
            [Description("Only this status: not-started, in-progress, waiting, needs-review, done or cancelled.")] string? status = null,
            [Description("Only tasks a person marked Ready for agent.")] bool? readyForAgent = null,
            [Description("Only tasks this agent holds a live claim on.")] bool? claimedByMe = null,
            [Description("Only tasks whose title or notes contain this text.")] string? text = null,
            [Description("Skip this many tasks (paging).")] int offset = 0,
            CancellationToken cancellationToken = default) =>
            _service.ListTasksAsync(_agentId, listId, status, readyForAgent, claimedByMe, text, offset, cancellationToken);

        public Task<GetTaskResult> GetTaskAsync([Description("The ID of the task.")] string taskId, CancellationToken cancellationToken) =>
            _service.GetTaskAsync(_agentId, taskId, cancellationToken);

        public Task<TaskToolResult> CreateTaskAsync(
            [Description("The ID of an allowed list.")] string listId,
            [Description("The task title.")] string title,
            [Description("Notes in Markdown.")] string? notes = null,
            [Description("Planned date, yyyy-MM-dd.")] string? plannedDate = null,
            [Description("Due date, yyyy-MM-dd.")] string? dueDate = null,
            [Description("Estimate in minutes.")] int? estimateMinutes = null,
            [Description("none, low, normal, high or urgent.")] string? priority = null,
            [Description("Titles of subtasks to add.")] string[]? subtasks = null,
            CancellationToken cancellationToken = default) =>
            _service.CreateTaskAsync(_agentId, listId, title, notes, plannedDate, dueDate, estimateMinutes, priority, subtasks, cancellationToken);

        public Task<TaskToolResult> UpdateTaskAsync(
            [Description("The ID of the task. The agent must hold the claim or have created the task.")] string taskId,
            [Description("A new title.")] string? title = null,
            [Description("New notes (Markdown), replacing the old ones.")] string? notes = null,
            [Description("not-started, in-progress, waiting, needs-review, done or cancelled.")] string? status = null,
            [Description("Planned date, yyyy-MM-dd.")] string? plannedDate = null,
            [Description("Due date, yyyy-MM-dd.")] string? dueDate = null,
            [Description("Estimate in minutes.")] int? estimateMinutes = null,
            [Description("none, low, normal, high or urgent.")] string? priority = null,
            CancellationToken cancellationToken = default) =>
            _service.UpdateTaskAsync(_agentId, taskId, title, notes, status, plannedDate, dueDate, estimateMinutes, priority, cancellationToken);

        public Task<TaskToolResult> AddUpdateAsync(
            [Description("The ID of the task.")] string taskId,
            [Description("The diary entry, in Markdown.")] string markdown,
            CancellationToken cancellationToken) =>
            _service.AddUpdateAsync(_agentId, taskId, markdown, cancellationToken);

        public Task<TaskToolResult> AskForHelpAsync(
            [Description("The ID of the task this agent holds the claim on.")] string taskId,
            [Description("The question for the person, in Markdown.")] string question,
            CancellationToken cancellationToken) =>
            _service.AskForHelpAsync(_agentId, taskId, question, cancellationToken);

        public Task<TaskToolResult> HandBackAsync(
            [Description("The ID of the task this agent holds the claim on.")] string taskId,
            [Description("What was done and where to look, in Markdown.")] string summary,
            CancellationToken cancellationToken) =>
            _service.HandBackAsync(_agentId, taskId, summary, cancellationToken);

        public Task<ReadPadResult> ReadPadAsync(
            [Description("The space ID (from list_spaces). Optional when this agent has only one space.")] string? spaceId = null,
            [Description("Skip this many notes (paging).")] int offset = 0,
            CancellationToken cancellationToken = default) =>
            _service.ReadPadAsync(_agentId, spaceId, offset, cancellationToken);

        public Task<ProposeToolResult> ProposeTasksAsync(
            [Description("The suggested tasks, at most 20.")] ProposedTaskArgument[] tasks,
            [Description("The pad note the suggestions come from (from read_pad). Optional.")] string? padItemId = null,
            [Description("The space ID (from list_spaces). Optional when this agent has only one space.")] string? spaceId = null,
            CancellationToken cancellationToken = default) =>
            _service.ProposeTasksAsync(_agentId, tasks, padItemId, spaceId, cancellationToken);

        public Task<ReadPageResult> ReadPageAsync(
            [Description("The page ID. Omit to list pages.")] string? pageId = null,
            [Description("The space ID (from list_spaces). Optional when this agent has only one space.")] string? spaceId = null,
            [Description("Skip this many pages when listing (paging).")] int offset = 0,
            CancellationToken cancellationToken = default) =>
            _service.ReadPageAsync(_agentId, pageId, spaceId, offset, cancellationToken);

        public Task<PageToolResult> WritePageAsync(
            [Description("The page title.")] string title,
            [Description("The page text, in Markdown.")] string markdown,
            [Description("The ID of the page to replace. Omit to create a page.")] string? pageId = null,
            [Description("When creating: the ID of the parent page. Optional.")] string? parentPageId = null,
            [Description("The space ID (from list_spaces). Optional when this agent has only one space.")] string? spaceId = null,
            CancellationToken cancellationToken = default) =>
            _service.WritePageAsync(_agentId, title, markdown, pageId, parentPageId, spaceId, cancellationToken);
    }
}
