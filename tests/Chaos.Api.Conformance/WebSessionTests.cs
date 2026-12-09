using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>The PWA cookie session on <c>/v1/web</c>: session, antiforgery, sign-out and the event stream.</summary>
[Conformance]
public sealed class WebSessionTests
{
    [Test]
    public async Task Session_WithoutSignIn_IsUnauthorized()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync("/v1/web/session");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Session_AfterSignIn_NamesTheDeviceAndTheAntiforgeryToken()
    {
        using var web = await WebClient.SignInAsync();

        await Assert.That(web.Session.DeviceId).IsNotEqualTo(Guid.Empty);
        await Assert.That(web.Session.AntiforgeryHeader).IsNotEmpty();
        await Assert.That(web.Session.AntiforgeryToken).IsNotEmpty();
    }

    [Test]
    public async Task SignOut_RequiresAntiforgery_AndInvalidatesTheSession()
    {
        using var web = await WebClient.SignInAsync();

        using var missingToken = await web.PostAsync("/signout", antiforgery: false);
        using var signedOut = await web.PostAsync("/signout");
        using var afterSignOut = await web.GetAsync("/session");

        await Assert.That(missingToken.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(signedOut.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(afterSignOut.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Events_WithoutSession_IsUnauthorized()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync($"/v1/web/events?device={Guid.NewGuid():D}");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Events_ForAnotherDevice_IsAConflict()
    {
        using var web = await WebClient.SignInAsync();
        using var response = await web.GetAsync($"/events?device={Guid.NewGuid():D}");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
    }

    [Test]
    public async Task Events_OpensAnEventStreamThatStartsAtZero()
    {
        using var web = await WebClient.SignInAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/web/events?device={web.Session.DeviceId:D}");
        using var response = await web.Browser.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        await Assert.That(await reader.ReadLineAsync(timeout.Token)).IsEqualTo("data: 0");
        await Assert.That(await reader.ReadLineAsync(timeout.Token)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Reads_WithoutSession_AreUnauthorized()
    {
        using var http = Pages.NewBrowser();
        foreach (var path in new[] { "/today", "/lists", "/calendar", "/appearance", "/pad", "/pages", "/search?q=x", "/assigned" })
        {
            using var response = await http.GetAsync("/v1/web" + path);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        }
    }

    [Test]
    public async Task Reads_OfANewAccount_MatchTheContract()
    {
        using var web = await WebClient.SignInAsync();
        var checks = new (string Path, string Shape)[]
        {
            ("/appearance", "WebAppearance"), ("/assigned", "WebAssigned"), ("/calendar", "WebCalendar"),
        };

        foreach (var (path, shape) in checks)
        {
            using var response = await web.GetAsync(path);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
            await Assert.That(ContractShape.Problems(shape, json)).IsEmpty();
        }
    }
}
