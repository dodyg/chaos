using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chaos.Api.Conformance;

/// <summary>Health, the sign-in pages and the desktop OAuth flow (PKCE authorization code, rotating refresh tokens).</summary>
[Conformance]
public sealed class AuthTests
{
    private static object Registration(Guid id, string name = "Laptop") => new { deviceId = id, name, platform = "windows", clientVersion = "0.2.1", clientSchema = 1 };

    [Test]
    public async Task Health_Ready_IsOk()
    {
        using var http = Pages.NewBrowser();
        using var ready = await http.GetAsync("/health/ready");
        using var live = await http.GetAsync("/health/live");

        await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task SignInPage_NeverLoadsScripts()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync("/signin?ReturnUrl=%2Fapp");
        var html = await response.Content.ReadAsStringAsync();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(html).DoesNotContain("<script");
        await Assert.That(Pages.Hidden(html, "returnUrl")).IsNotNull();
    }

    [Test]
    public async Task Forms_WithoutAnAntiforgeryToken_AreRefused()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.PostAsync("/signin/email", new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = Pages.Unique() }));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task ExternalSignIn_ForAProviderThatIsNotConfigured_IsNotFound()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync("/signin/external/nonesuch");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task SignIn_EmailCode_ReachesTheAccountAndRegistersTheDevice()
    {
        var email = Pages.Unique("desktop");
        var flow = new DesktopClient();
        var tokens = await flow.SignInAsync(email);
        using var http = Pages.NewBrowser();

        using var registered = await http.SendAsync(flow.Api(HttpMethod.Post, "/v1/devices", tokens.AccessToken, Registration(flow.DeviceId)));
        using var account = await http.SendAsync(flow.Api(HttpMethod.Get, "/v1/account", tokens.AccessToken));

        await Assert.That(tokens.ExpiresIn).IsBetween(880, 900);
        await Assert.That(registered.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(account.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var body = await account.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        await Assert.That(body.GetProperty("email").GetString()).IsEqualTo(email);
        await Assert.That(body.GetProperty("devices").GetArrayLength()).IsEqualTo(1);
        await Assert.That(body.GetProperty("devices")[0].GetProperty("id").GetGuid()).IsEqualTo(flow.DeviceId);
        await Assert.That(body.GetProperty("devices")[0].GetProperty("current").GetBoolean()).IsTrue();
        await Assert.That(body.GetProperty("storageQuotaBytes").GetInt64()).IsEqualTo(5L * 1024 * 1024 * 1024);
    }

    [Test]
    public async Task Api_WithoutToken_IsUnauthorized()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync("/v1/account");

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Authorize_WithoutPkce_IsRefused()
    {
        using var http = Pages.NewBrowser();
        using var response = await http.GetAsync(new DesktopClient().AuthorizeUrl(pkce: false));

        var location = response.Headers.Location?.OriginalString ?? string.Empty;
        var body = await response.Content.ReadAsStringAsync();
        await Assert.That(location + body).Contains("invalid_request");
        await Assert.That(location).DoesNotContain("code=");
    }

    [Test]
    public async Task Token_WrongCodeVerifier_IsRefused()
    {
        var flow = new DesktopClient();
        using var browser = Pages.NewBrowser();
        var code = await flow.SignInForCodeAsync(browser, Pages.Unique("desktop"));

        using var response = await flow.ExchangeCodeAsync(browser, code, verifier: Pages.Base64Url(new byte[32]));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await response.Content.ReadAsStringAsync()).Contains("invalid_grant");
    }

    [Test]
    public async Task Refresh_RotatesTheTokenAndReuseRevokesTheFamily()
    {
        var tokens = await new DesktopClient().SignInAsync();
        using var http = Pages.NewBrowser();

        using var first = await DesktopClient.RefreshAsync(http, tokens.RefreshToken);
        var rotated = DesktopClient.Parse(await first.Content.ReadAsStringAsync());
        using var replay = await DesktopClient.RefreshAsync(http, tokens.RefreshToken);
        using var afterReplay = await DesktopClient.RefreshAsync(http, rotated.RefreshToken);

        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(rotated.RefreshToken).IsNotEqualTo(tokens.RefreshToken);
        await Assert.That(replay.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        // Using the old token a second time signed the whole family out, including the newest token.
        await Assert.That(afterReplay.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Revocation_OfARefreshToken_EndsTheSignIn()
    {
        var tokens = await new DesktopClient().SignInAsync();
        using var http = Pages.NewBrowser();

        using var revoked = await http.PostAsync("/connect/revocation", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = "chaos-desktop", ["token"] = tokens.RefreshToken, ["token_type_hint"] = "refresh_token",
        }));
        using var refresh = await DesktopClient.RefreshAsync(http, tokens.RefreshToken);

        await Assert.That(revoked.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(refresh.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task RegisterDevice_ForAnotherDeviceId_IsForbidden()
    {
        var flow = new DesktopClient();
        var tokens = await flow.SignInAsync();
        using var http = Pages.NewBrowser();

        using var response = await http.SendAsync(flow.Api(HttpMethod.Post, "/v1/devices", tokens.AccessToken, Registration(Guid.NewGuid())));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task RegisterDevice_Twice_UpdatesTheSameDevice()
    {
        var flow = new DesktopClient();
        var tokens = await flow.SignInAsync();
        using var http = Pages.NewBrowser();

        (await http.SendAsync(flow.Api(HttpMethod.Post, "/v1/devices", tokens.AccessToken, Registration(flow.DeviceId, "Old name")))).Dispose();
        using var again = await http.SendAsync(flow.Api(HttpMethod.Post, "/v1/devices", tokens.AccessToken, Registration(flow.DeviceId, "New name")));
        using var account = await http.SendAsync(flow.Api(HttpMethod.Get, "/v1/account", tokens.AccessToken));

        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var body = await account.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        await Assert.That(body.GetProperty("devices").GetArrayLength()).IsEqualTo(1);
        await Assert.That(body.GetProperty("devices")[0].GetProperty("name").GetString()).IsEqualTo("New name");
    }

    [Test]
    public async Task RevokedDevice_LosesApiAccessAndRefresh()
    {
        var email = Pages.Unique("desktop");
        var first = new DesktopClient();
        var second = new DesktopClient();
        var firstTokens = await first.SignInAsync(email);
        var secondTokens = await second.SignInAsync(email);
        using var http = Pages.NewBrowser();
        (await http.SendAsync(first.Api(HttpMethod.Post, "/v1/devices", firstTokens.AccessToken, Registration(first.DeviceId, "One")))).Dispose();
        (await http.SendAsync(second.Api(HttpMethod.Post, "/v1/devices", secondTokens.AccessToken, Registration(second.DeviceId, "Two")))).Dispose();

        using var revoke = await http.SendAsync(first.Api(HttpMethod.Delete, $"/v1/devices/{second.DeviceId}", firstTokens.AccessToken));
        using var api = await http.SendAsync(second.Api(HttpMethod.Get, "/v1/account", secondTokens.AccessToken));
        using var refresh = await DesktopClient.RefreshAsync(http, secondTokens.RefreshToken);
        using var stillWorks = await http.SendAsync(first.Api(HttpMethod.Get, "/v1/account", firstTokens.AccessToken));

        await Assert.That(revoke.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(api.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
        await Assert.That(refresh.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(stillWorks.StatusCode).IsEqualTo(HttpStatusCode.OK);
        var listed = await stillWorks.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        await Assert.That(listed.GetProperty("devices").EnumerateArray().Select(d => d.GetProperty("name").GetString()!).ToArray()).IsEquivalentTo(new[] { "One" });
    }

    [Test]
    public async Task Accounts_AreIsolated()
    {
        var one = new DesktopClient();
        var two = new DesktopClient();
        var tokensOne = await one.SignInAsync();
        var tokensTwo = await two.SignInAsync();
        using var http = Pages.NewBrowser();
        (await http.SendAsync(one.Api(HttpMethod.Post, "/v1/devices", tokensOne.AccessToken, Registration(one.DeviceId, "Mine")))).Dispose();

        using var otherAccount = await http.SendAsync(two.Api(HttpMethod.Get, "/v1/account", tokensTwo.AccessToken));
        using var revokeOthers = await http.SendAsync(two.Api(HttpMethod.Delete, $"/v1/devices/{one.DeviceId}", tokensTwo.AccessToken));

        var body = await otherAccount.Content.ReadFromJsonAsync<JsonElement>(WebClient.Json);
        await Assert.That(body.GetProperty("devices").GetArrayLength()).IsEqualTo(0);
        await Assert.That(revokeOthers.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }
}
