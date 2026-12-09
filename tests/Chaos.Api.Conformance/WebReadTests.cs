using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>The <c>/v1/web</c> reads for a signed-in account: status codes and the shape of every body (checked against the PWA contract).</summary>
[Conformance]
public sealed class WebReadTests
{
    private static async Task<JsonElement> OkAsync(WebClient web, string path, string shape)
    {
        using var response = await web.GetAsync(path);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        await Assert.That(ContractShape.Problems(shape, json)).IsEmpty();
        return json;
    }

    [Test]
    public async Task Today_Lists_Week_AndViews_MatchTheContract()
    {
        using var web = await WebClient.SeededAsync();

        await OkAsync(web, "/today", "WebToday");
        await OkAsync(web, "/lists", "WebLists");
        await OkAsync(web, "/week", "WebWeek");
        await OkAsync(web, "/appearance", "WebAppearance");
        await OkAsync(web, "/assigned", "WebAssigned");
        await OkAsync(web, "/calendar", "WebCalendar");
    }

    [Test]
    public async Task StandardViews_AreReadable_AndAnUnknownNameIsNotFound()
    {
        using var web = await WebClient.SeededAsync();

        using var unknown = await web.GetAsync("/standard-views/no-such-view");
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        foreach (var name in new[] { "important", "planned", "all", "completed" })
        {
            using var response = await web.GetAsync($"/standard-views/{name}");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var json = await response.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
                await Assert.That(ContractShape.Problems("WebStandardViewPage", json)).IsEmpty();
            }
            else
            {
                await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
            }
        }
    }

    [Test]
    public async Task Search_FindsACapturedTask_AndMatchesTheContract()
    {
        using var web = await WebClient.SeededAsync();
        var marker = "conformance" + Guid.NewGuid().ToString("N")[..10];
        using var captured = await web.PostAsync("/tasks", new { title = marker, requestId = Guid.NewGuid() });
        await Assert.That(captured.StatusCode).IsEqualTo(HttpStatusCode.OK);

        var found = await OkAsync(web, $"/search?q={marker}", "WebSearchResult");

        await Assert.That(found.GetProperty("items").GetArrayLength()).IsGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task Search_WithNoQuery_DoesNotFail()
    {
        using var web = await WebClient.SeededAsync();
        using var response = await web.GetAsync("/search?q=");

        await Assert.That((int)response.StatusCode).IsLessThan(500);
    }

    [Test]
    public async Task Unknown_Ids_AreNotFound()
    {
        using var web = await WebClient.SeededAsync();
        var missing = Guid.NewGuid();
        foreach (var path in new[] { $"/tasks/{missing}", $"/lists/{missing}/tasks", $"/pages/{missing}", $"/pad/{missing}", $"/views/{missing}", $"/attachments/{missing}" })
        {
            using var response = await web.GetAsync(path);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
    }

    [Test]
    public async Task Pages_And_Pad_AreReadable()
    {
        using var web = await WebClient.SeededAsync();

        using var pages = await web.GetAsync("/pages");
        using var pad = await web.GetAsync("/pad");

        await Assert.That(pages.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(pad.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Reads_OfOneAccount_AreNotVisibleToAnother()
    {
        using var one = await WebClient.SeededAsync();
        using var two = await WebClient.SeededAsync();
        var marker = "private" + Guid.NewGuid().ToString("N")[..10];
        var taskId = Guid.NewGuid();
        using var captured = await one.PostAsync("/tasks", new { title = marker, requestId = taskId });
        await Assert.That(captured.StatusCode).IsEqualTo(HttpStatusCode.OK);

        using var detail = await two.GetAsync($"/tasks/{taskId}");
        var search = await OkAsync(two, $"/search?q={marker}", "WebSearchResult");

        await Assert.That(detail.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(search.GetProperty("items").GetArrayLength()).IsEqualTo(0);
    }
}
