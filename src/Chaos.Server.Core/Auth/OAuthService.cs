using System.Security.Cryptography;
using System.Text;

namespace Chaos.Server.Auth;

/// <summary>An OAuth client (the desktop app, the MCP client, a registered assistant): public, authorization code with PKCE.</summary>
public sealed record OAuthClient(string ClientId, IReadOnlyList<string> RedirectUris, IReadOnlyList<string> Scopes);

/// <summary>One consent. The code is stored only as its hash and is cleared once redeemed.</summary>
public sealed record OAuthGrant(Guid Id, string ClientId, Guid AccountId, Guid? DeviceId, Guid? AgentId, string Scope, string RedirectUri,
    string CodeChallenge, string? CodeHash, DateTimeOffset CodeExpiresAt, DateTimeOffset CreatedAt, DateTimeOffset? RevokedAt);

/// <summary>An opaque token, stored as its SHA-256. A used refresh token stays, marked, so a replay is recognised.</summary>
public sealed record OAuthTokenRecord(string TokenHash, Guid GrantId, string Kind, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? RedeemedAt);

/// <summary>Who a bearer token stands for.</summary>
public sealed record OAuthPrincipal(Guid AccountId, Guid? DeviceId, Guid? AgentId, string ClientId, string Scope, DateTimeOffset? SignedAt = null);

/// <summary>An OAuth error as the token endpoint shows it (<c>error</c>, <c>error_description</c>).</summary>
public sealed record OAuthError(string Error, string Description);

public sealed record TokenResponse(string AccessToken, string? RefreshToken, int ExpiresIn, string Scope);

/// <summary>The store behind <see cref="OAuthService"/>; the Worker backs it with D1, tests with memory.</summary>
public interface IOAuthStore
{
    Task<OAuthClient?> FindClientAsync(string clientId, CancellationToken ct);
    Task<OAuthGrant?> FindGrantAsync(Guid id, CancellationToken ct);
    Task<OAuthGrant?> FindGrantByCodeHashAsync(string codeHash, CancellationToken ct);
    Task<OAuthTokenRecord?> FindTokenAsync(string tokenHash, CancellationToken ct);
    Task AddGrantAsync(OAuthGrant grant, CancellationToken ct);

    /// <summary>Clears the code of a grant that still has it; false when another request got there first.</summary>
    Task<bool> RedeemCodeAsync(Guid grantId, string codeHash, CancellationToken ct);

    Task AddTokensAsync(IReadOnlyList<OAuthTokenRecord> tokens, CancellationToken ct);

    /// <summary>Marks a refresh token used; false when it already was (the atomic check that detects replay).</summary>
    Task<bool> RedeemRefreshAsync(string tokenHash, DateTimeOffset now, CancellationToken ct);

    /// <summary>Ends a grant and with it every token of the family.</summary>
    Task RevokeGrantAsync(Guid grantId, DateTimeOffset now, CancellationToken ct);
}

/// <summary>
/// The OAuth server of CLOUDFLARE.md 3.6 without OpenIddict: authorization code with PKCE (S256 only), opaque access and
/// refresh tokens stored as SHA-256, refresh rotation where reuse revokes the whole family, revocation. Lifetimes equal
/// <c>AuthSetup</c>: 15 minutes and 90 days, code 5 minutes.
/// </summary>
public sealed class OAuthService(IOAuthStore store, TimeProvider clock)
{
    public const string Access = "access";
    public const string Refresh = "refresh";
    public const string OfflineAccess = "offline_access";
    public static readonly TimeSpan AccessLifetime = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(90);
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    public static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Exact match, except that a loopback address (127.0.0.1 or [::1]) matches on any port (RFC 8252).</summary>
    public static bool RedirectAllowed(OAuthClient client, string redirectUri)
    {
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var wanted) || wanted.Fragment.Length > 0)
        {
            return false;
        }

        foreach (var registered in client.RedirectUris)
        {
            if (registered == redirectUri)
            {
                return true;
            }

            if (Uri.TryCreate(registered, UriKind.Absolute, out var known) && IsLoopback(known) && IsLoopback(wanted) &&
                known.Scheme == wanted.Scheme && known.Host == wanted.Host && known.PathAndQuery == wanted.PathAndQuery)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsLoopback(Uri uri) => uri.Scheme == "http" && uri.UserInfo.Length == 0 && (uri.Host is "127.0.0.1" or "[::1]" or "::1" or "localhost");

    /// <summary>Checks an authorize request; the error says what to send back, or null when it can proceed.</summary>
    public async Task<(OAuthClient? Client, OAuthError? Error)> ValidateAuthorizeAsync(string? clientId, string? redirectUri, string? challenge, string? method, string? scope, CancellationToken ct)
    {
        var client = clientId is null ? null : await store.FindClientAsync(clientId, ct);
        if (client is null || redirectUri is null || !RedirectAllowed(client, redirectUri))
        {
            return (null, new OAuthError("invalid_request", "The client or the redirect address is not known."));
        }

        if (string.IsNullOrEmpty(challenge) || method != "S256")
        {
            return (client, new OAuthError("invalid_request", "The required 'code_challenge' parameter is missing, or 'code_challenge_method' is not S256."));
        }

        if (scope is not null && scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(s => s != OfflineAccess && !client.Scopes.Contains(s)))
        {
            return (client, new OAuthError("invalid_scope", "A requested scope is not allowed for this client."));
        }

        return (client, null);
    }

    /// <summary>Records the consent and returns the one-time code to send to the redirect address.</summary>
    public async Task<string> IssueCodeAsync(OAuthClient client, Guid accountId, Guid? deviceId, Guid? agentId, string scope, string redirectUri, string challenge, CancellationToken ct)
    {
        var code = NewSecret();
        var now = clock.GetUtcNow();
        await store.AddGrantAsync(new OAuthGrant(Guid.NewGuid(), client.ClientId, accountId, deviceId, agentId, scope, redirectUri, challenge, Hash(code), now + CodeLifetime, now, null), ct);
        return code;
    }

    public async Task<(TokenResponse? Tokens, OAuthError? Error)> ExchangeCodeAsync(string? clientId, string? code, string? verifier, string? redirectUri, CancellationToken ct)
    {
        if (clientId is null || code is null || verifier is null)
        {
            return (null, new OAuthError("invalid_request", "client_id, code and code_verifier are required."));
        }

        var invalid = (null as TokenResponse, new OAuthError("invalid_grant", "The authorization code is invalid, expired or already used."));
        var grant = await store.FindGrantByCodeHashAsync(Hash(code), ct);
        var now = clock.GetUtcNow();
        if (grant is null || grant.ClientId != clientId || grant.RevokedAt is not null || grant.CodeExpiresAt <= now || grant.RedirectUri != redirectUri)
        {
            return invalid;
        }

        var computed = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(computed), Encoding.ASCII.GetBytes(grant.CodeChallenge)))
        {
            return invalid;
        }

        if (!await store.RedeemCodeAsync(grant.Id, Hash(code), ct))
        {
            // Lost the race to redeem the same code: two parties hold it, so the sign-in ends.
            await store.RevokeGrantAsync(grant.Id, now, ct);
            return invalid;
        }

        return (await IssueTokensAsync(grant, now, ct), null);
    }

    public async Task<(TokenResponse? Tokens, OAuthError? Error)> RefreshAsync(string? clientId, string? refreshToken, CancellationToken ct)
    {
        var invalid = (null as TokenResponse, new OAuthError("invalid_grant", "The refresh token is invalid, expired or already used."));
        if (clientId is null || refreshToken is null)
        {
            return (null, new OAuthError("invalid_request", "client_id and refresh_token are required."));
        }

        var now = clock.GetUtcNow();
        var hash = Hash(refreshToken);
        var token = await store.FindTokenAsync(hash, ct);
        if (token is null || token.Kind != Refresh)
        {
            return invalid;
        }

        var grant = await store.FindGrantAsync(token.GrantId, ct);
        if (grant is null || grant.ClientId != clientId || grant.RevokedAt is not null || token.ExpiresAt <= now)
        {
            return invalid;
        }

        // Reuse of a rotated token revokes the whole family at once, with no grace window.
        if (token.RedeemedAt is not null || !await store.RedeemRefreshAsync(hash, now, ct))
        {
            await store.RevokeGrantAsync(grant.Id, now, ct);
            return invalid;
        }

        return (await IssueTokensAsync(grant, now, ct), null);
    }

    /// <summary>Revokes the grant a token belongs to. Always succeeds, as RFC 7009 asks, even for an unknown token.</summary>
    public async Task RevokeAsync(string? clientId, string? token, CancellationToken ct)
    {
        if (token is null || await store.FindTokenAsync(Hash(token), ct) is not { } record || await store.FindGrantAsync(record.GrantId, ct) is not { } grant)
        {
            return;
        }

        if (clientId is null || grant.ClientId == clientId)
        {
            await store.RevokeGrantAsync(grant.Id, clock.GetUtcNow(), ct);
        }
    }

    /// <summary>The principal of a bearer token, or null when it is unknown, expired, not an access token or its grant ended.</summary>
    public async Task<OAuthPrincipal?> AuthenticateAsync(string? accessToken, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(accessToken) || await store.FindTokenAsync(Hash(accessToken), ct) is not { Kind: Access } token || token.ExpiresAt <= clock.GetUtcNow())
        {
            return null;
        }

        return await store.FindGrantAsync(token.GrantId, ct) is { RevokedAt: null } grant
            ? new OAuthPrincipal(grant.AccountId, grant.DeviceId, grant.AgentId, grant.ClientId, grant.Scope, grant.CreatedAt)
            : null;
    }

    private async Task<TokenResponse> IssueTokensAsync(OAuthGrant grant, DateTimeOffset now, CancellationToken ct)
    {
        var access = NewSecret();
        var records = new List<OAuthTokenRecord> { new(Hash(access), grant.Id, Access, now, now + AccessLifetime, null) };
        string? refresh = null;
        if (grant.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(OfflineAccess))
        {
            refresh = NewSecret();
            records.Add(new(Hash(refresh), grant.Id, Refresh, now, now + RefreshLifetime, null));
        }

        await store.AddTokensAsync(records, ct);
        return new TokenResponse(access, refresh, (int)AccessLifetime.TotalSeconds, grant.Scope);
    }
}
