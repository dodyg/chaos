using Chaos.Domain.Time;
using Chaos.Server.Data;

namespace Chaos.Server.Ports;

/// <summary>Where the services report problems that are not errors for the caller. Never pass secrets or content.</summary>
public interface IChaosLog
{
    void Warning(Exception? error, string message);
}

/// <summary>Looks up time zones by IANA ID (CLOUDFLARE.md section 1.4). The default source uses the generated table.</summary>
public interface ITimeZoneSource
{
    bool TryFind(string? id, out ChaosZone zone);

    IReadOnlyList<string> Ids { get; }
}

public sealed class ChaosZoneSource : ITimeZoneSource
{
    public bool TryFind(string? id, out ChaosZone zone)
    {
        var found = ChaosZone.TryFindById(id, out var result);
        zone = result!;
        return found;
    }

    public IReadOnlyList<string> Ids => ChaosZone.SupportedIds;
}

/// <summary>One-time email sign-in codes. Each method is one storage operation; the rules stay in <c>EmailCodeService</c>.</summary>
public interface IEmailCodeStore
{
    Task<int> CountSinceAsync(string email, DateTimeOffset since, CancellationToken ct);

    Task AddAsync(EmailCode code, CancellationToken ct);

    Task DeleteAsync(Guid id, CancellationToken ct);

    /// <summary>The newest code for the address that is unused, unexpired and has attempts left.</summary>
    Task<EmailCode?> FindLiveAsync(string email, DateTimeOffset now, CancellationToken ct);

    /// <summary>Counts one attempt, atomically; false when the code is no longer live (used, or out of attempts).</summary>
    Task<bool> CountAttemptAsync(Guid id, CancellationToken ct);

    /// <summary>Marks the code used, atomically; false when someone else already did.</summary>
    Task<bool> ConsumeAsync(Guid id, DateTimeOffset now, CancellationToken ct);
}

/// <summary>
/// Everything one sign-in writes, committed together. <paramref name="NewAccount"/> is added with its
/// <paramref name="NewStream"/>; every login being added is listed in <paramref name="NewLogins"/> (an instance may also sit in the account's <c>Logins</c>).
/// </summary>
public sealed record AccountCommit(
    Account? NewAccount,
    SyncStream? NewStream,
    IReadOnlyList<AccountLogin> NewLogins,
    AuditEvent? Audit,
    bool RaceIsExpected = false);

public interface IAccountStore
{
    /// <summary>The account with its logins, or null. Deleted accounts are returned (check <c>DeletedAt</c>).</summary>
    Task<Account?> FindByEmailAsync(string email, CancellationToken ct);

    Task<bool> EmailExistsAsync(string email, CancellationToken ct);

    Task<AccountLogin?> FindLoginAsync(string provider, string subject, CancellationToken ct);

    Task<bool> LoginExistsAsync(string provider, string subject, CancellationToken ct);

    /// <summary>The account when it exists and is not deleted.</summary>
    Task<Account?> FindLiveAsync(Guid id, CancellationToken ct);

    /// <summary>
    /// Writes the commit as one unit. Returns false only when <see cref="AccountCommit.RaceIsExpected"/> is set, a new account
    /// was being created, and another request created the same address first; any other failure throws.
    /// </summary>
    Task<bool> CommitAsync(AccountCommit commit, CancellationToken ct);
}

public interface IDeviceStore
{
    Task<Device?> FindAsync(Guid id, CancellationToken ct);

    /// <summary>Adds the device and its audit row; false when a device with that ID appeared in the meantime.</summary>
    Task<bool> AddAsync(Device device, AuditEvent audit, CancellationToken ct);

    Task UpdateAsync(Guid id, string name, string platform, string clientVersion, int clientSchema, DateTimeOffset lastSeenAt, CancellationToken ct);
}
