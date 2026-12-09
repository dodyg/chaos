using System.Security.Cryptography;
using System.Text;
using Chaos.Server.Auth;

namespace Chaos.Server.Core.Tests;

internal sealed class FakeOAuthStore : IOAuthStore
{
    public Dictionary<string, OAuthClient> Clients { get; } = [];
    public Dictionary<Guid, OAuthGrant> Grants { get; } = [];
    public Dictionary<string, OAuthTokenRecord> Tokens { get; } = [];

    public Task<OAuthClient?> FindClientAsync(string clientId, CancellationToken ct) => Task.FromResult(Clients.GetValueOrDefault(clientId));
    public Task<OAuthGrant?> FindGrantAsync(Guid id, CancellationToken ct) => Task.FromResult(Grants.GetValueOrDefault(id));
    public Task<OAuthGrant?> FindGrantByCodeHashAsync(string codeHash, CancellationToken ct) => Task.FromResult(Grants.Values.FirstOrDefault(g => g.CodeHash == codeHash));
    public Task<OAuthTokenRecord?> FindTokenAsync(string tokenHash, CancellationToken ct) => Task.FromResult(Tokens.GetValueOrDefault(tokenHash));
    public Task AddGrantAsync(OAuthGrant grant, CancellationToken ct) { Grants[grant.Id] = grant; return Task.CompletedTask; }

    public Task<bool> RedeemCodeAsync(Guid grantId, string codeHash, CancellationToken ct)
    {
        if (Grants[grantId].CodeHash != codeHash)
        {
            return Task.FromResult(false);
        }

        Grants[grantId] = Grants[grantId] with { CodeHash = null };
        return Task.FromResult(true);
    }

    public Task AddTokensAsync(IReadOnlyList<OAuthTokenRecord> tokens, CancellationToken ct)
    {
        foreach (var token in tokens)
        {
            Tokens[token.TokenHash] = token;
        }

        return Task.CompletedTask;
    }

    public Task<bool> RedeemRefreshAsync(string tokenHash, DateTimeOffset now, CancellationToken ct)
    {
        if (Tokens[tokenHash].RedeemedAt is not null)
        {
            return Task.FromResult(false);
        }

        Tokens[tokenHash] = Tokens[tokenHash] with { RedeemedAt = now };
        return Task.FromResult(true);
    }

    public Task RevokeGrantAsync(Guid grantId, DateTimeOffset now, CancellationToken ct)
    {
        Grants[grantId] = Grants[grantId] with { RevokedAt = now };
        return Task.CompletedTask;
    }
}

public class OAuthServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private const string Redirect = "http://127.0.0.1:5000/callback";
    private readonly FakeClock _clock = new(T0);
    private readonly FakeOAuthStore _store = new();
    private readonly Guid _account = Guid.NewGuid();
    private readonly Guid _device = Guid.NewGuid();

    public OAuthServiceTests() =>
        _store.Clients["chaos-desktop"] = new OAuthClient("chaos-desktop", ["http://127.0.0.1/callback", "http://[::1]/callback"], ["chaos"]);

    private OAuthService Service() => new(_store, _clock);

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = OAuthService.NewSecret();
        return (verifier, Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
    }

    private async Task<(string Code, string Verifier)> CodeAsync(string scope = "chaos offline_access")
    {
        var (verifier, challenge) = Pkce();
        var (client, error) = await Service().ValidateAuthorizeAsync("chaos-desktop", Redirect, challenge, "S256", scope, default);
        await Assert.That(error).IsNull();
        return (await Service().IssueCodeAsync(client!, _account, _device, null, scope, Redirect, challenge, default), verifier);
    }

    [Test]
    public async Task Authorize_NeedsPkceS256_AKnownClientAndRedirect_AndAllowedScopes()
    {
        var (_, challenge) = Pkce();

        await Assert.That((await Service().ValidateAuthorizeAsync("chaos-desktop", Redirect, null, null, "chaos", default)).Error!.Error).IsEqualTo("invalid_request");
        await Assert.That((await Service().ValidateAuthorizeAsync("chaos-desktop", Redirect, challenge, "plain", "chaos", default)).Error!.Error).IsEqualTo("invalid_request");
        await Assert.That((await Service().ValidateAuthorizeAsync("nobody", Redirect, challenge, "S256", "chaos", default)).Error!.Error).IsEqualTo("invalid_request");
        await Assert.That((await Service().ValidateAuthorizeAsync("chaos-desktop", "http://evil.example/callback", challenge, "S256", "chaos", default)).Error!.Error).IsEqualTo("invalid_request");
        await Assert.That((await Service().ValidateAuthorizeAsync("chaos-desktop", Redirect, challenge, "S256", "chaos admin", default)).Error!.Error).IsEqualTo("invalid_scope");
        await Assert.That((await Service().ValidateAuthorizeAsync("chaos-desktop", Redirect, challenge, "S256", "chaos offline_access", default)).Error).IsNull();
    }

    [Test]
    public async Task Loopback_RedirectsMatchOnAnyPort_ButNotOnAnotherPathOrHost()
    {
        var client = _store.Clients["chaos-desktop"];

        await Assert.That(OAuthService.RedirectAllowed(client, "http://127.0.0.1:49152/callback")).IsTrue();
        await Assert.That(OAuthService.RedirectAllowed(client, "http://[::1]:7/callback")).IsTrue();
        await Assert.That(OAuthService.RedirectAllowed(client, "http://127.0.0.1:5000/other")).IsFalse();
        await Assert.That(OAuthService.RedirectAllowed(client, "http://localhost:5000/callback")).IsFalse();
        await Assert.That(OAuthService.RedirectAllowed(client, "https://127.0.0.1/callback")).IsFalse();
    }

    [Test]
    public async Task Code_ExchangesOnce_ForAnAccessAndARefreshToken_StoredOnlyAsHashes()
    {
        var (code, verifier) = await CodeAsync();

        var (tokens, error) = await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, Redirect, default);

        await Assert.That(error).IsNull();
        await Assert.That(tokens!.ExpiresIn).IsEqualTo(900);
        await Assert.That(tokens.RefreshToken).IsNotNull();
        await Assert.That(_store.Tokens.Keys).DoesNotContain(tokens.AccessToken);
        var principal = await Service().AuthenticateAsync(tokens.AccessToken, default);
        await Assert.That(principal!.AccountId).IsEqualTo(_account);
        await Assert.That(principal.DeviceId).IsEqualTo(_device);
        var again = await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, Redirect, default);
        await Assert.That(again.Error!.Error).IsEqualTo("invalid_grant");
    }

    [Test]
    public async Task Code_WithTheWrongVerifier_OrRedirect_OrAfterItExpires_IsRefused()
    {
        var (code, verifier) = await CodeAsync();

        await Assert.That((await Service().ExchangeCodeAsync("chaos-desktop", code, OAuthService.NewSecret(), Redirect, default)).Error!.Error).IsEqualTo("invalid_grant");
        await Assert.That((await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, "http://127.0.0.1:1/callback", default)).Error!.Error).IsEqualTo("invalid_grant");
        _clock.Advance(OAuthService.CodeLifetime + TimeSpan.FromSeconds(1));
        await Assert.That((await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, Redirect, default)).Error!.Error).IsEqualTo("invalid_grant");
    }

    [Test]
    public async Task NoRefreshToken_WithoutOfflineAccess_AndTheAccessTokenExpires()
    {
        var (code, verifier) = await CodeAsync("chaos");
        var (tokens, _) = await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, Redirect, default);

        await Assert.That(tokens!.RefreshToken).IsNull();
        _clock.Advance(OAuthService.AccessLifetime + TimeSpan.FromSeconds(1));
        await Assert.That(await Service().AuthenticateAsync(tokens.AccessToken, default)).IsNull();
    }

    [Test]
    public async Task Refresh_Rotates_AndReusingTheOldTokenRevokesTheFamily()
    {
        var (code, verifier) = await CodeAsync();
        var (first, _) = await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, Redirect, default);

        var (rotated, error) = await Service().RefreshAsync("chaos-desktop", first!.RefreshToken, default);
        var replay = await Service().RefreshAsync("chaos-desktop", first.RefreshToken, default);
        var afterReplay = await Service().RefreshAsync("chaos-desktop", rotated!.RefreshToken, default);

        await Assert.That(error).IsNull();
        await Assert.That(rotated.RefreshToken).IsNotEqualTo(first.RefreshToken);
        await Assert.That(replay.Error!.Error).IsEqualTo("invalid_grant");
        await Assert.That(afterReplay.Error!.Error).IsEqualTo("invalid_grant");
        await Assert.That(await Service().AuthenticateAsync(rotated.AccessToken, default)).IsNull();
    }

    [Test]
    public async Task Refresh_ForAnotherClient_OrAfter90Days_IsRefused()
    {
        _store.Clients["other"] = new OAuthClient("other", [Redirect], ["chaos"]);
        var (code, verifier) = await CodeAsync();
        var (tokens, _) = await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, Redirect, default);

        await Assert.That((await Service().RefreshAsync("other", tokens!.RefreshToken, default)).Error!.Error).IsEqualTo("invalid_grant");
        _clock.Advance(OAuthService.RefreshLifetime + TimeSpan.FromSeconds(1));
        await Assert.That((await Service().RefreshAsync("chaos-desktop", tokens.RefreshToken, default)).Error!.Error).IsEqualTo("invalid_grant");
    }

    [Test]
    public async Task Revocation_EndsTheSignIn_AndAnUnknownTokenIsStillFine()
    {
        var (code, verifier) = await CodeAsync();
        var (tokens, _) = await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, Redirect, default);

        await Service().RevokeAsync("chaos-desktop", "not-a-token", default);
        await Service().RevokeAsync("chaos-desktop", tokens!.RefreshToken, default);

        await Assert.That((await Service().RefreshAsync("chaos-desktop", tokens.RefreshToken, default)).Error!.Error).IsEqualTo("invalid_grant");
        await Assert.That(await Service().AuthenticateAsync(tokens.AccessToken, default)).IsNull();
    }

    [Test]
    public async Task ARefreshToken_IsNotABearerToken()
    {
        var (code, verifier) = await CodeAsync();
        var (tokens, _) = await Service().ExchangeCodeAsync("chaos-desktop", code, verifier, Redirect, default);

        await Assert.That(await Service().AuthenticateAsync(tokens!.RefreshToken, default)).IsNull();
        await Assert.That(await Service().AuthenticateAsync(null, default)).IsNull();
    }
}
