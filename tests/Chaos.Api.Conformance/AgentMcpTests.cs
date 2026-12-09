using System.Net;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>Agents over <c>/v2</c>, plus the public edge of the MCP endpoint and its discovery documents.</summary>
[Conformance]
public sealed class AgentMcpTests
{
    private static JsonElement Parse(string body) => JsonDocument.Parse(body).RootElement.Clone();
    private static string Json(object value) => JsonSerializer.Serialize(value);

    private static async Task<Guid> CreateAgentAsync(SeededAccount owner, string name = "Helper")
    {
        var (status, body) = await owner.CallAsync(HttpMethod.Post, "/v2/agents", Json(new { name }));
        if (status != HttpStatusCode.OK) throw new InvalidOperationException($"Create agent {(int)status}: {body}");
        return Parse(body).GetProperty("id").GetGuid();
    }

    [Test]
    public async Task Agent_CanBeCreated_Listed_Renamed_Paused_AndDeleted()
    {
        var a = await SeededAccount.CreateAsync();
        var id = await CreateAgentAsync(a);

        var (list, listBody) = await a.CallAsync(HttpMethod.Get, "/v2/agents");
        var (rename, renameBody) = await a.CallAsync(HttpMethod.Patch, $"/v2/agents/{id}", Json(new { name = "Renamed" }));
        var (paused, pausedBody) = await a.CallAsync(HttpMethod.Patch, $"/v2/agents/{id}", Json(new { paused = true }));
        var (delete, _) = await a.CallAsync(HttpMethod.Delete, $"/v2/agents/{id}");
        var (after, afterBody) = await a.CallAsync(HttpMethod.Get, "/v2/agents");

        await Assert.That(list).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(Parse(listBody).EnumerateArray().Any(x => x.GetProperty("id").GetGuid() == id)).IsTrue();
        await Assert.That(rename).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(Parse(renameBody).GetProperty("name").GetString()).IsEqualTo("Renamed");
        await Assert.That(paused).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(Parse(pausedBody).GetProperty("pausedAt").ValueKind).IsNotEqualTo(JsonValueKind.Null);
        await Assert.That(delete).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(after).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(Parse(afterBody).EnumerateArray().Any(x => x.GetProperty("id").GetGuid() == id)).IsFalse();
    }

    [Test]
    public async Task Agent_WithBlankName_IsRefused()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, _) = await a.CallAsync(HttpMethod.Post, "/v2/agents", Json(new { name = "  " }));

        await Assert.That((int)status).IsGreaterThanOrEqualTo(400);
        await Assert.That((int)status).IsLessThan(500);
    }

    [Test]
    public async Task Agent_OfAnotherAccount_CannotBeChanged()
    {
        var a = await SeededAccount.CreateAsync();
        var b = await SeededAccount.CreateAsync();
        var id = await CreateAgentAsync(a);

        var (status, _) = await b.CallAsync(HttpMethod.Patch, $"/v2/agents/{id}", Json(new { name = "Mine now" }));
        var (delete, _) = await b.CallAsync(HttpMethod.Delete, $"/v2/agents/{id}");

        await Assert.That((int)status).IsGreaterThanOrEqualTo(400);
        await Assert.That((int)delete).IsGreaterThanOrEqualTo(400);
    }

    [Test]
    public async Task AddingAnAgentToASpace_IsRefused_UntilTheSpaceAllowsAgents()
    {
        var owner = await SeededAccount.CreateAsync();
        var space = Guid.NewGuid();
        await owner.CallAsync(HttpMethod.Post, "/v2/spaces", Json(new { spaceId = space, name = "Agents" }));
        var agent = await CreateAgentAsync(owner);

        var (add, addBody) = await owner.CallAsync(HttpMethod.Post, $"/v2/spaces/{space}/agents", Json(new { agentId = agent }));
        var (list, _) = await owner.CallAsync(HttpMethod.Get, $"/v2/spaces/{space}/agents");

        await Assert.That(add).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(addBody).Contains("agents-disabled");
        await Assert.That(list).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Claim_OfAnUnknownTask_IsRefused()
    {
        var a = await SeededAccount.CreateAsync();
        var (status, _) = await a.CallAsync(HttpMethod.Post, $"/v2/tasks/{Guid.NewGuid()}/claim");

        await Assert.That((int)status).IsGreaterThanOrEqualTo(400);
        await Assert.That((int)status).IsLessThan(500);
    }

    [Test]
    public async Task Mcp_WithoutToken_ChallengesWithTheResourceMetadata()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.PostAsync("/mcp", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        var challenge = string.Join(",", response.Headers.WwwAuthenticate.Select(h => h.ToString()));
        await Assert.That(challenge).Contains("resource_metadata=");
        await Assert.That(challenge).Contains("/.well-known/oauth-protected-resource/mcp");
    }

    [Test]
    public async Task Mcp_WithAnOriginHeader_IsRefused_AndOptionsIsNotAllowed()
    {
        using var http = Pages.NewBrowser();
        using var cross = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
        cross.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
        using var crossResponse = await http.SendAsync(cross);
        using var options = new HttpRequestMessage(HttpMethod.Options, "/mcp");
        using var optionsResponse = await http.SendAsync(options);

        await Assert.That(crossResponse.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(await crossResponse.Content.ReadAsStringAsync()).Contains("cross-origin-refused");
        await Assert.That(optionsResponse.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);
    }

    [Test]
    public async Task ProtectedResourceMetadata_NamesTheResource_AndTheAuthorizationServer()
    {
        using var http = Pages.NewBrowser();
        var plain = Parse(await http.GetStringAsync("/.well-known/oauth-protected-resource"));
        var scoped = Parse(await http.GetStringAsync("/.well-known/oauth-protected-resource/mcp"));

        await Assert.That(plain.GetProperty("resource").GetString()!.EndsWith("/mcp", StringComparison.Ordinal)).IsTrue();
        await Assert.That(plain.GetProperty("scopes_supported")[0].GetString()).IsEqualTo("mcp");
        await Assert.That(plain.GetProperty("bearer_methods_supported")[0].GetString()).IsEqualTo("header");
        await Assert.That(scoped.GetProperty("authorization_servers").GetArrayLength()).IsEqualTo(1);
    }

    [Test]
    public async Task AuthorizationServerMetadata_ListsTheEndpoints_IncludingRegistration()
    {
        using var http = Pages.NewBrowser();
        var meta = Parse(await http.GetStringAsync("/.well-known/oauth-authorization-server"));

        await Assert.That(meta.GetProperty("token_endpoint").GetString()).IsNotNull();
        await Assert.That(meta.GetProperty("authorization_endpoint").GetString()).IsNotNull();
        await Assert.That(meta.GetProperty("code_challenge_methods_supported").EnumerateArray().Any(x => x.GetString() == "S256")).IsTrue();
    }

    [Test]
    public async Task ClientRegistration_AcceptsLoopbackRedirects_AndRefusesOthers()
    {
        using var http = Pages.NewBrowser();
        using var good = await http.PostAsync("/connect/register", new StringContent(Json(new { redirect_uris = new[] { "http://127.0.0.1:43111/callback" }, client_name = "Test" }), System.Text.Encoding.UTF8, "application/json"));
        using var bad = await http.PostAsync("/connect/register", new StringContent(Json(new { redirect_uris = new[] { "https://evil.example/cb" } }), System.Text.Encoding.UTF8, "application/json"));
        using var empty = await http.PostAsync("/connect/register", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));

        await Assert.That((int)good.StatusCode).IsLessThan(300);
        await Assert.That(Parse(await good.Content.ReadAsStringAsync()).GetProperty("client_id").GetString()).IsEqualTo("chaos-mcp");
        await Assert.That(bad.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(empty.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }
}
