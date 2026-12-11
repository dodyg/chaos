using Chaos.Server.Web;

namespace Chaos.Server.Tests;

/// <summary>What a chat app sees when it unfurls a public link: the page's title and its description property, escaped, and nothing from a locked page.</summary>
public sealed class PublicSharePreviewTests
{
    private const string Stream = "de22954f-594c-4975-b220-6aef20c2b882";
    private const string Id = "718e7b5d-81d0-4a16-8af9-a9fb6b63ee9c";

    private static string Preview(WebPublicItem item, string kind = "page") => PublicSharePreview.Html(item, kind, Stream, Id, "sec_ret-1", "https://chaos.example");

    [Test]
    public async Task Page_GivesItsTitleAndDescriptionAsOpenGraphTags_AndSendsBrowsersToTheApp()
    {
        var html = Preview(new("page", "Bon <Bon>", "---\nicon: 🍬\ndescription: \"Sweets & more\"\nbackground: tide\n---\nBody text"));

        await Assert.That(html).Contains("<meta property=\"og:title\" content=\"Bon &lt;Bon&gt;\" />");
        await Assert.That(html).Contains("<meta property=\"og:description\" content=\"Sweets &amp; more\" />");
        await Assert.That(html).Contains($"<meta property=\"og:url\" content=\"https://chaos.example/share/page/{Stream}/{Id}/sec_ret-1\" />");
        await Assert.That(html).Contains($"http-equiv=\"refresh\" content=\"0;url=/app/#share/page/{Stream}/{Id}/sec_ret-1\"");
        await Assert.That(html).DoesNotContain("Body text");
    }

    [Test]
    public async Task PageWithoutDescription_HasNoDescriptionTag()
    {
        await Assert.That(Preview(new("page", "Plain", "Just text"))).DoesNotContain("og:description");
        await Assert.That(Preview(new("page", "Plain", "---\nicon: x\n---\ndescription: not front matter"))).DoesNotContain("og:description");
    }

    [Test]
    public async Task LockedPage_ShowsOnlyItsTitle()
    {
        var html = Preview(new("page", "Vault", "chaos-lock:1:32768:3:1:AAAA:BBBB:CCCC"));

        await Assert.That(html).Contains("og:title\" content=\"Vault\"");
        await Assert.That(html).DoesNotContain("og:description");
        await Assert.That(html).DoesNotContain("chaos-lock");
    }

    [Test]
    public async Task Note_IsTitledByItsFirstLine_AndALockedNoteSaysSo()
    {
        await Assert.That(Preview(new("pad", "", "## Shopping list\n- milk"), "pad")).Contains("og:title\" content=\"Shopping list\"");
        await Assert.That(Preview(new("pad", "", "chaos-lock:1:1:1:1:a:b:c"), "pad")).Contains("og:title\" content=\"Locked note\"");
    }
}
