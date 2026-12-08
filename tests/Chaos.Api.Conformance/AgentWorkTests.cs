using System.Net;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>An assistant working through <c>/mcp</c> as an agent, and the task claim endpoints a person uses beside it.</summary>
[Conformance]
public sealed class AgentWorkTests
{
    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement.Clone();
    private static string Json(object value) => JsonSerializer.Serialize(value);

    private sealed record Setup(SeededAccount Owner, Guid Space, Guid List, Guid Agent);

    /// <summary>An owner with a shared space that allows agents, one list, and an agent added to that list.</summary>
    private static async Task<Setup> SetupAsync()
    {
        var owner = await SeededAccount.CreateAsync();
        var space = Guid.NewGuid();
        var created = await owner.CallAsync(HttpMethod.Post, "/v2/spaces", Json(new { spaceId = space, name = "Work" }));
        if (created.Status != HttpStatusCode.OK) throw new InvalidOperationException($"Space {(int)created.Status}: {created.Body}");

        var list = Guid.NewGuid();
        var pushed = await owner.PushAsync(
            SeededAccount.Change("space", space.ToString("D"), ("settings", new { AgentsAllowed = 1L })),
            SeededAccount.Change("container", list.ToString("D"),
                ("create", new { SpaceId = space.ToString("D"), Kind = 1L, IsInbox = 0L, CreatedAtUtc = SeededAccount.Now() }),
                ("name", new { Name = "Agent list" }), ("position", new { Position = 1L })));
        if (pushed.Status != HttpStatusCode.OK || Parse(pushed.Body).GetProperty("rejected").GetArrayLength() != 0)
            throw new InvalidOperationException($"Push {(int)pushed.Status}: {pushed.Body}");

        var made = await owner.CallAsync(HttpMethod.Post, "/v2/agents", Json(new { name = "Worker bee" }));
        var agent = Parse(made.Body).GetProperty("id").GetGuid();
        var added = await owner.CallAsync(HttpMethod.Post, $"/v2/spaces/{space}/agents", Json(new { agentId = agent, allowedContainerIds = new[] { list } }));
        if (added.Status != HttpStatusCode.OK) throw new InvalidOperationException($"Add agent {(int)added.Status}: {added.Body}");
        return new Setup(owner, space, list, agent);
    }

    [Test]
    public async Task Connect_AsAnAgent_ListsTheFifteenTools()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);

        var (status, reply) = await mcp.RpcAsync("tools/list");
        var names = reply.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToHashSet();

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(names.Count).IsEqualTo(15);
        foreach (var expected in new[] { "list_spaces", "list_tasks", "get_task", "create_task", "update_task", "add_update", "ask_for_help", "hand_back", "claim_task", "release_task", "heartbeat" })
        {
            await Assert.That(names.Contains(expected)).IsTrue();
        }
    }

    [Test]
    public async Task Initialize_NamesTheServer_AsChaos()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);

        var (status, reply) = await mcp.RpcAsync("initialize", new { protocolVersion = "2025-03-26", capabilities = new { }, clientInfo = new { name = "conformance", version = "1" } });

        await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(reply.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString()).IsEqualTo("Chaos");
    }

    [Test]
    public async Task ADesktopToken_NeverReachesTheTools()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);

        var (status, _) = await mcp.RpcAsync("tools/list", token: s.Owner.Token);

        await Assert.That(status == HttpStatusCode.Forbidden || status == HttpStatusCode.Unauthorized).IsTrue();
    }

    [Test]
    public async Task Agent_SeesItsSpaces_AndWhenPausedCannotCreateTasks()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);
        var (_, spaces) = await mcp.CallToolAsync("list_spaces", new { });

        await s.Owner.CallAsync(HttpMethod.Patch, $"/v2/agents/{s.Agent}", Json(new { paused = true }));
        var (paused, result) = await mcp.CallToolAsync("create_task", new { listId = s.List.ToString("D"), title = "Should not exist" });

        await Assert.That(spaces.ToString()).Contains(s.Space.ToString("D"));
        await Assert.That(paused || result.ToString().Contains("paused", StringComparison.OrdinalIgnoreCase)).IsTrue();
    }

    [Test]
    public async Task Agent_CreatesATask_InAnAllowedList_AndCanReadItBack()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);

        var (error, created) = await mcp.CallToolAsync("create_task", new { listId = s.List.ToString("D"), title = "Made by the agent", notes = "from MCP" });
        var taskId = created.GetProperty("taskId").GetString()!;
        var (_, fetched) = await mcp.CallToolAsync("get_task", new { taskId });
        var (_, listed) = await mcp.CallToolAsync("list_tasks", new { listId = s.List.ToString("D") });

        await Assert.That(error).IsFalse();
        await Assert.That(fetched.ToString()).Contains("Made by the agent");
        await Assert.That(listed.ToString()).Contains(taskId);
    }

    [Test]
    public async Task Agent_CannotCreateATask_InAListItWasNotAdded_To()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);

        var (error, result) = await mcp.CallToolAsync("create_task", new { listId = Guid.NewGuid().ToString("D"), title = "Nope" });

        await Assert.That(error || result.ToString().Contains("forbidden", StringComparison.OrdinalIgnoreCase) || result.ToString().Contains("not", StringComparison.OrdinalIgnoreCase)).IsTrue();
    }

    [Test]
    public async Task Claim_Heartbeat_AndRelease_WorkForAPerson()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);
        var (_, created) = await mcp.CallToolAsync("create_task", new { listId = s.List.ToString("D"), title = "Claim me" });
        var taskId = created.GetProperty("taskId").GetString()!;

        var (claim, claimBody) = await s.Owner.CallAsync(HttpMethod.Post, $"/v2/tasks/{taskId}/claim");
        var (beat, _) = await s.Owner.CallAsync(HttpMethod.Post, $"/v2/tasks/{taskId}/heartbeat");
        var (release, _) = await s.Owner.CallAsync(HttpMethod.Post, $"/v2/tasks/{taskId}/release");

        await Assert.That(claim).IsEqualTo(HttpStatusCode.OK).Because(claimBody);
        await Assert.That(beat).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(release).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task APerson_CanTakeOver_ATaskAnAgentClaimed()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);
        var (_, created) = await mcp.CallToolAsync("create_task", new { listId = s.List.ToString("D"), title = "Take over" });
        var taskId = created.GetProperty("taskId").GetString()!;
        var (claimError, _) = await mcp.CallToolAsync("claim_task", new { taskId });

        var (takeover, body) = await s.Owner.CallAsync(HttpMethod.Post, $"/v2/tasks/{taskId}/takeover");

        await Assert.That(claimError).IsFalse();
        await Assert.That(takeover).IsEqualTo(HttpStatusCode.OK).Because(body);
    }

    [Test]
    public async Task AnotherAccount_CannotClaim_ATaskInASpaceItIsNotIn()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);
        var (_, created) = await mcp.CallToolAsync("create_task", new { listId = s.List.ToString("D"), title = "Private" });
        var taskId = created.GetProperty("taskId").GetString()!;
        var stranger = await SeededAccount.CreateAsync();

        var (status, _) = await stranger.CallAsync(HttpMethod.Post, $"/v2/tasks/{taskId}/claim");

        await Assert.That(status == HttpStatusCode.Forbidden || status == HttpStatusCode.NotFound).IsTrue();
    }

    [Test]
    public async Task Agent_AddUpdate_AndHandBack_ChangeTheTask()
    {
        var s = await SetupAsync();
        using var mcp = await McpClient.ConnectAsync(s.Owner, s.Agent);
        var (_, created) = await mcp.CallToolAsync("create_task", new { listId = s.List.ToString("D"), title = "Report back" });
        var taskId = created.GetProperty("taskId").GetString()!;

        var (updateError, _) = await mcp.CallToolAsync("add_update", new { taskId, markdown = "Halfway there." });
        var (handError, _) = await mcp.CallToolAsync("hand_back", new { taskId, summary = "Done for now." });

        await Assert.That(updateError).IsFalse();
        await Assert.That(handError).IsFalse();
    }
}
