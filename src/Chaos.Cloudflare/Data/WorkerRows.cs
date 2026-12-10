using Chaos.Server.Data;

namespace Chaos.Cloudflare.Data;

// Rows of the tables that exist only on the Worker (CLOUDFLARE.md 3.4, 3.6, CF4). Hashes are lowercase hex SHA-256 text, so
// they bind and read back as plain strings. The model is in src/Chaos.Cloudflare.Schema/D1SchemaContext.cs.

/// <summary>A signed-in PWA browser: the cookie value is random; only its SHA-256 is stored, with that of the antiforgery token.</summary>
public sealed class WebSessionRow
{
    public required string TokenHash { get; set; }
    public Guid AccountId { get; set; }
    public Guid DeviceId { get; set; }
    public required string AntiforgeryHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>An OAuth public client: the desktop app, the MCP client and clients registered through <c>/connect/register</c>.</summary>
public sealed class OAuthClientRow
{
    public required string ClientId { get; set; }
    public required string DisplayName { get; set; }

    /// <summary>JSON array of the exact redirect URIs (loopback addresses match any port).</summary>
    public required string RedirectUris { get; set; }

    /// <summary>The scopes the client may ask for, separated by spaces.</summary>
    public required string Scopes { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One consent: an account lets a client act, as a device or an agent, and the one-time code that redeems it.</summary>
public sealed class OAuthAuthorizationRow
{
    public Guid Id { get; set; }
    public required string ClientId { get; set; }
    public Guid AccountId { get; set; }
    public Guid? DeviceId { get; set; }
    public Guid? AgentId { get; set; }
    public required string Scopes { get; set; }
    public required string RedirectUri { get; set; }
    public required string CodeChallenge { get; set; }

    /// <summary>SHA-256 of the authorization code; null once it is redeemed.</summary>
    public string? CodeHash { get; set; }

    public DateTimeOffset CodeExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

/// <summary>An opaque access or refresh token of an authorization, stored as its SHA-256. A used refresh token is kept, marked, to detect replay.</summary>
public sealed class OAuthTokenRow
{
    public const string Access = "access";
    public const string Refresh = "refresh";

    public required string TokenHash { get; set; }
    public Guid AuthorizationId { get; set; }
    public required string Kind { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RedeemedAt { get; set; }
}

/// <summary>The state of a sign-in that waits for the person to confirm linking an external account (replaces Data Protection's cookie).</summary>
public sealed class PendingLinkRow
{
    public required string Id { get; set; }

    /// <summary>JSON: provider, subject, email and display name from the external sign-in.</summary>
    public required string Payload { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>The hash of an access token of an account that was deleted, kept until the token would have expired, so a device that still holds it is told <c>account-deleted</c> and not just 401.</summary>
public sealed class DeletedTokenRow
{
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>A fixed-window counter for a limit shared by every Worker instance (sign-in posts and invite accepts per address; CF15 follow-up).</summary>
public sealed class RateCounterRow
{
    public required string Key { get; set; }

    /// <summary>When the current window began, in Unix milliseconds.</summary>
    public long WindowStart { get; set; }

    public long Count { get; set; }
}

/// <summary>A short lease that serializes an operation across several streams (3.4 point 2).</summary>
public sealed class StreamLeaseRow
{
    public Guid StreamId { get; set; }
    public required string Holder { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>Outgoing mail, written instead of sent when <c>CHAOS_DEV_OUTBOX=1</c> (local development only).</summary>
public sealed class DevOutboxRow
{
    public long Id { get; set; }
    public required string ToAddress { get; set; }
    public required string Subject { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
