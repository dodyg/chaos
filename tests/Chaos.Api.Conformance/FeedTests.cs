using System.Net;

namespace Chaos.Api.Conformance;

/// <summary>Feeds are served by Chaos.Server and dropped on the Worker (CLOUDFLARE.md 1.4): there the four endpoints answer 501 with a problem that names the feature.</summary>
[Conformance]
public sealed class FeedTests
{
    [Test]
    public async Task Feeds_NeedASignIn()
    {
        using var http = Pages.NewBrowser();
        using var list = await http.GetAsync("/v1/web/feeds");

        await Assert.That(list.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Feeds_ForASignedInPerson_AreServed_OrAnswer501ThatNamesFeeds()
    {
        using var web = await WebClient.SignInAsync();
        using var list = await web.Browser.GetAsync("/v1/web/feeds");
        var body = await list.Content.ReadAsStringAsync();

        await Assert.That(list.StatusCode == HttpStatusCode.OK || list.StatusCode == HttpStatusCode.NotImplemented).IsTrue();
        if (list.StatusCode == HttpStatusCode.NotImplemented)
        {
            await Assert.That(body).Contains("feeds-unavailable");
        }
    }
}
