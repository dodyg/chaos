namespace Chaos.Server.Sync;

public sealed record IncomingChange(string ChangeId, Chaos.Sync.SyncChange? Change, string? Rejection);

internal sealed record PreparedPush(IReadOnlyList<IncomingChange> Changes, string? Refusal = null, bool Atomic = false,
    IReadOnlySet<string>? DelegationReturnChanges = null);

public sealed record PullPage(string Json);
