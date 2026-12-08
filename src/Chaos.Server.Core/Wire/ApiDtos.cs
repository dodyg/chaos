using Chaos.Server.Data;
using Chaos.Sync;

namespace Chaos.Server.Api;

// Wire types moved from Chaos.Server (CLOUDFLARE.md CF3). Serialized by ServerJsonContext.

public sealed record RegisterDeviceRequest(Guid DeviceId, string Name, string Platform, string ClientVersion, int ClientSchema);
public sealed record DeviceDto(Guid Id, string Name, string Platform, string ClientVersion, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, bool Current);
/// <summary>The account's canonical profile, Personal space and Inbox IDs (PLAN2 §7.13); absent until the first device binds them.</summary>
public sealed record CanonicalIds(Guid ProfileId, Guid PersonalSpaceId, Guid InboxId);
/// <summary>What the account holds right now, for the join dialog's "on the account" side (counts of live entities, content-free).</summary>
public sealed record AccountCounts(long Tasks, long Lists, long Tags, long Pages);
public sealed record AccountDto(Guid Id, string Email, string? DisplayName, long StorageBytes, long StorageQuotaBytes, IReadOnlyList<DeviceDto> Devices,
    CanonicalIds? Canonical = null, AccountCounts? Counts = null);
public sealed record BindAccountRequest(Guid ProfileId, Guid PersonalSpaceId, Guid InboxId);
/// <summary>Whether this call bound the IDs (the first device) and the IDs the account now has.</summary>
public sealed record BindAccountResponse(bool Bound, CanonicalIds Canonical);
/// <summary>What the person typed to confirm deleting the account (PLAN2 §8.6); the desktop asks for it and the service checks it too.</summary>
public sealed record DeleteAccountRequest(string Confirmation);
public sealed record AccountDeletionResult(bool Deleted, IReadOnlyList<string> TransferFirst);
