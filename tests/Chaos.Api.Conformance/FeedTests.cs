using System.Net;

namespace Chaos.Api.Conformance;

/// <summary>Feeds are served by Chaos.Server and by the Worker; both parse with Chaos.Feeds (XmlEssentials).</summary>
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
    public async Task Feeds_ForASignedInPerson_AreServed()
    {
        using var web = await WebClient.SignInAsync();
        using var list = await web.Browser.GetAsync("/v1/web/feeds");

        await Assert.That(list.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }
}
