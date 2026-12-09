using System.Net;
using System.Text.RegularExpressions;

namespace Chaos.Api.Conformance;

/// <summary>The hosted PWA files under <c>/app</c>, the health endpoints and the security headers every response carries.</summary>
[Conformance]
public sealed class StaticHealthTests
{
    [Test]
    public async Task Health_LiveAndReady_AreOk()
    {
        using var http = Pages.NewBrowser();
        using var live = await http.GetAsync("/health/live");
        using var ready = await http.GetAsync("/health/ready");

        await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task App_ServesTheIndexPage_AtTheFolderAndAtIndexHtml()
    {
        using var http = Pages.NewBrowser();
        using var folder = await http.GetAsync("/app/");
        using var index = await http.GetAsync("/app/index.html");

        await Assert.That(folder.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(folder.Content.Headers.ContentType?.MediaType).IsEqualTo("text/html");
        // Cloudflare static assets redirect /app/index.html to /app/ (the same page); Chaos.Server serves it in place.
        await Assert.That(index.StatusCode == HttpStatusCode.OK || (index.StatusCode is HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect && index.Headers.Location?.OriginalString == "/app/")).IsTrue();
        await Assert.That(await folder.Content.ReadAsStringAsync()).Contains("<div id=\"root\"");
    }

    [Test]
    public async Task App_ServesTheManifest_WithItsContentType_AndTheServiceWorker()
    {
        using var http = Pages.NewBrowser();
        using var manifest = await http.GetAsync("/app/manifest.webmanifest");
        using var worker = await http.GetAsync("/app/sw.js");

        await Assert.That(manifest.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(manifest.Content.Headers.ContentType?.MediaType).IsEqualTo("application/manifest+json");
        await Assert.That(worker.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(worker.Content.Headers.ContentType?.MediaType).Contains("javascript");
    }

    [Test]
    public async Task App_ServesTheAssetsTheIndexPageNames()
    {
        using var http = Pages.NewBrowser();
        var html = await http.GetStringAsync("/app/");
        var assets = Regex.Matches(html, "(?:src|href)=\"(/app/assets/[^\"]+)\"").Select(m => m.Groups[1].Value).Distinct().ToArray();

        await Assert.That(assets.Length).IsGreaterThanOrEqualTo(1);
        foreach (var asset in assets)
        {
            using var response = await http.GetAsync(asset);
            await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(response.Content.Headers.ContentLength ?? 1).IsGreaterThan(0L);
        }
    }

    [Test]
    public async Task App_UnknownFile_IsNotFound()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync("/app/assets/does-not-exist-" + Guid.NewGuid().ToString("N") + ".js");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Responses_CarrySecurityHeaders()
    {
        using var http = Pages.NewBrowser();
        using var app = await http.GetAsync("/app/");
        using var api = await http.GetAsync("/v1/account");

        foreach (var response in new[] { app, api })
        {
            await Assert.That(response.Headers.GetValues("X-Content-Type-Options").Single()).IsEqualTo("nosniff");
            await Assert.That(response.Headers.GetValues("Referrer-Policy").Single()).IsEqualTo("no-referrer");
            await Assert.That(response.Headers.Contains("Content-Security-Policy")).IsTrue();
        }
    }

    [Test]
    public async Task Revocation_OfAnUnknownToken_StillAnswersOk()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.PostAsync("/connect/revocation", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "chaos-desktop",
            ["token"] = "not-a-real-token",
        }));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }
}
