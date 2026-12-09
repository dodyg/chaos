using Chaos.Cloudflare.Data;
using Chaos.Server.Auth;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Auth;

/// <summary>The OAuth store on D1; every statement comes from <see cref="D1Queries"/>. Times are unix milliseconds, ids lowercase text.</summary>
internal sealed class D1OAuthStore(CfD1Database db) : IOAuthStore
{
    public const string DesktopClientId = "chaos-desktop";

    private static long Ms(DateTimeOffset time) => time.ToUnixTimeMilliseconds();
    private static DateTimeOffset At(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);

    private static OAuthGrant ToGrant(OAuthAuthorizationRowD1 row) => new(Guid.Parse(row.Id), row.ClientId, Guid.Parse(row.AccountId),
        row.DeviceId is null ? null : Guid.Parse(row.DeviceId), row.AgentId is null ? null : Guid.Parse(row.AgentId), row.Scopes, row.RedirectUri,
        row.CodeChallenge, row.CodeHash, At(row.CodeExpiresAt), At(row.CreatedAt), row.RevokedAt is { } revoked ? At(revoked) : null);

    public async Task<OAuthClient?> FindClientAsync(string clientId, CancellationToken ct)
    {
        var rows = (await D1Queries.FindOAuthClientStatement(db, clientId).AllAsync()).DeserializeResults(D1JsonContext.Default.OAuthClientRowD1);
        return rows.Count == 0 ? null : new OAuthClient(rows[0].ClientId, WorkerJson.Strings(rows[0].RedirectUris), rows[0].Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public async Task<OAuthGrant?> FindGrantAsync(Guid id, CancellationToken ct)
    {
        var rows = (await D1Queries.FindOAuthGrantStatement(db, id).AllAsync()).DeserializeResults(D1JsonContext.Default.OAuthAuthorizationRowD1);
        return rows.Count == 0 ? null : ToGrant(rows[0]);
    }

    public async Task<OAuthGrant?> FindGrantByCodeHashAsync(string codeHash, CancellationToken ct)
    {
        var rows = (await D1Queries.FindOAuthGrantByCodeHashStatement(db, codeHash).AllAsync()).DeserializeResults(D1JsonContext.Default.OAuthAuthorizationRowD1);
        return rows.Count == 0 ? null : ToGrant(rows[0]);
    }

    public async Task<OAuthTokenRecord?> FindTokenAsync(string tokenHash, CancellationToken ct)
    {
        var rows = (await D1Queries.FindOAuthTokenStatement(db, tokenHash).AllAsync()).DeserializeResults(D1JsonContext.Default.OAuthTokenRowD1);
        return rows.Count == 0 ? null : new OAuthTokenRecord(rows[0].TokenHash, Guid.Parse(rows[0].AuthorizationId), rows[0].Kind, At(rows[0].CreatedAt), At(rows[0].ExpiresAt),
            rows[0].RedeemedAt is { } redeemed ? At(redeemed) : null);
    }

    public async Task AddGrantAsync(OAuthGrant grant, CancellationToken ct) =>
        await D1Queries.InsertOAuthAuthorizationRowStatement(db, new OAuthAuthorizationRow
        {
            Id = grant.Id, ClientId = grant.ClientId, AccountId = grant.AccountId, DeviceId = grant.DeviceId, AgentId = grant.AgentId, Scopes = grant.Scope,
            RedirectUri = grant.RedirectUri, CodeChallenge = grant.CodeChallenge, CodeHash = grant.CodeHash, CodeExpiresAt = grant.CodeExpiresAt,
            CreatedAt = grant.CreatedAt, RevokedAt = grant.RevokedAt,
        }).RunAsync();

    public async Task<bool> RedeemCodeAsync(Guid grantId, string codeHash, CancellationToken ct) =>
        (await D1Queries.RedeemOAuthCodeStatement(db, grantId, codeHash).RunAsync()).Meta.Changes > 0;

    public async Task AddTokensAsync(IReadOnlyList<OAuthTokenRecord> tokens, CancellationToken ct) =>
        await db.BatchAsync([.. tokens.Select(t => D1Queries.InsertOAuthTokenRowStatement(db, new OAuthTokenRow
        {
            TokenHash = t.TokenHash, AuthorizationId = t.GrantId, Kind = t.Kind, CreatedAt = t.CreatedAt, ExpiresAt = t.ExpiresAt, RedeemedAt = t.RedeemedAt,
        }))]);

    public async Task<bool> RedeemRefreshAsync(string tokenHash, DateTimeOffset now, CancellationToken ct) =>
        (await D1Queries.RedeemOAuthRefreshStatement(db, Ms(now), tokenHash).RunAsync()).Meta.Changes > 0;

    public async Task RevokeGrantAsync(Guid grantId, DateTimeOffset now, CancellationToken ct) =>
        await D1Queries.RevokeOAuthGrantStatement(db, Ms(now), grantId).RunAsync();

    public const string McpClientId = "chaos-mcp";

    /// <summary>The hosted assistant that connects to remote servers from the cloud (Claude's custom connectors).</summary>
    public const string HostedRedirect = "https://claude.ai/api/mcp/auth_callback";

    /// <summary>Creates the desktop and MCP clients on first use (idempotent), as <c>AuthSetup</c> and <c>McpOAuth</c> do at startup.</summary>
    public async Task EnsureDesktopClientAsync(TimeProvider clock, CancellationToken ct)
    {
        await EnsureAsync(DesktopClientId, "Chaos desktop", "chaos offline_access", "[\"http://127.0.0.1/callback\",\"http://[::1]/callback\"]", clock, ct);
        await EnsureAsync(McpClientId, "MCP assistant", "mcp offline_access",
            "[\"http://127.0.0.1/callback\",\"http://127.0.0.1/\",\"http://[::1]/callback\",\"http://[::1]/\",\"http://localhost/callback\",\"http://localhost/\",\"" + HostedRedirect + "\"]", clock, ct);
    }

    private async Task EnsureAsync(string clientId, string name, string scopes, string redirects, TimeProvider clock, CancellationToken ct)
    {
        if (await FindClientAsync(clientId, ct) is not null)
        {
            return;
        }

        await D1Queries.InsertOAuthClientRowStatement(db, new OAuthClientRow
        {
            ClientId = clientId, DisplayName = name, Scopes = scopes, CreatedAt = clock.GetUtcNow(), RedirectUris = redirects,
        }).RunAsync();
    }
}
