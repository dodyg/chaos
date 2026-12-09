using Chaos.Server.Auth;
using Chaos.Server.Data;
using Chaos.Server.Ports;

namespace Chaos.Server.Core.Tests;

internal sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

internal sealed class FakeMail : IEmailSender
{
    public List<(string To, string Body)> Sent { get; } = [];

    public bool Fail { get; set; }

    public Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        if (Fail)
        {
            throw new InvalidOperationException("smtp down");
        }

        Sent.Add((to, body));
        return Task.CompletedTask;
    }
}

internal sealed class FakeLog : IChaosLog
{
    public List<string> Warnings { get; } = [];

    public void Warning(Exception? error, string message) => Warnings.Add(message);
}

internal sealed class FakeEmailCodeStore : IEmailCodeStore
{
    public List<EmailCode> Codes { get; } = [];

    public Task<int> CountSinceAsync(string email, DateTimeOffset since, CancellationToken ct) =>
        Task.FromResult(Codes.Count(c => c.Email == email && c.CreatedAt > since));

    public Task AddAsync(EmailCode code, CancellationToken ct)
    {
        Codes.Add(code);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid id, CancellationToken ct)
    {
        Codes.RemoveAll(c => c.Id == id);
        return Task.CompletedTask;
    }

    public Task<EmailCode?> FindLiveAsync(string email, DateTimeOffset now, CancellationToken ct) =>
        Task.FromResult(Codes.Where(c => c.Email == email && c.ConsumedAt == null && c.ExpiresAt > now && c.Attempts < EmailCode.MaxAttempts)
            .OrderByDescending(c => c.CreatedAt).FirstOrDefault());

    public Task<bool> CountAttemptAsync(Guid id, CancellationToken ct)
    {
        var code = Codes.FirstOrDefault(c => c.Id == id && c.ConsumedAt == null && c.Attempts < EmailCode.MaxAttempts);
        if (code is null)
        {
            return Task.FromResult(false);
        }

        code.Attempts++;
        return Task.FromResult(true);
    }

    public Task<bool> ConsumeAsync(Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var code = Codes.FirstOrDefault(c => c.Id == id && c.ConsumedAt == null);
        if (code is null)
        {
            return Task.FromResult(false);
        }

        code.ConsumedAt = now;
        return Task.FromResult(true);
    }
}

internal sealed class FakeAccountStore : IAccountStore
{
    public List<Account> Accounts { get; } = [];
    public List<AccountLogin> Logins { get; } = [];
    public List<SyncStream> Streams { get; } = [];
    public List<AuditEvent> Audit { get; } = [];

    /// <summary>When set, the next commit that creates an account loses the race to this account.</summary>
    public Account? RaceWinner { get; set; }

    public Task<Account?> FindByEmailAsync(string email, CancellationToken ct)
    {
        var account = Accounts.FirstOrDefault(a => a.PrimaryEmail == email);
        if (account is not null)
        {
            account.Logins.Clear();
            account.Logins.AddRange(Logins.Where(l => l.AccountId == account.Id));
        }

        return Task.FromResult(account);
    }

    public Task<bool> EmailExistsAsync(string email, CancellationToken ct) => Task.FromResult(Accounts.Any(a => a.PrimaryEmail == email));

    public Task<AccountLogin?> FindLoginAsync(string provider, string subject, CancellationToken ct) =>
        Task.FromResult(Logins.FirstOrDefault(l => l.Provider == provider && l.Subject == subject));

    public Task<bool> LoginExistsAsync(string provider, string subject, CancellationToken ct) =>
        Task.FromResult(Logins.Any(l => l.Provider == provider && l.Subject == subject));

    public Task<Account?> FindLiveAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Accounts.FirstOrDefault(a => a.Id == id && a.DeletedAt == null));

    public Task<bool> CommitAsync(AccountCommit commit, CancellationToken ct)
    {
        if (commit.NewAccount is not null)
        {
            if (RaceWinner is { } winner)
            {
                RaceWinner = null;
                Accounts.Add(winner);
                if (commit.RaceIsExpected)
                {
                    return Task.FromResult(false);
                }
            }

            Accounts.Add(commit.NewAccount);
        }

        if (commit.NewStream is not null)
        {
            Streams.Add(commit.NewStream);
        }

        Logins.AddRange(commit.NewLogins);
        if (commit.Audit is not null)
        {
            Audit.Add(commit.Audit);
        }

        return Task.FromResult(true);
    }
}

internal sealed class FakeDeviceStore : IDeviceStore
{
    public List<Device> Devices { get; } = [];
    public List<AuditEvent> Audit { get; } = [];
    public bool LoseRace { get; set; }

    public Task<Device?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(Devices.FirstOrDefault(d => d.Id == id));

    public Task<bool> AddAsync(Device device, AuditEvent audit, CancellationToken ct)
    {
        if (LoseRace)
        {
            return Task.FromResult(false);
        }

        Devices.Add(device);
        Audit.Add(audit);
        return Task.FromResult(true);
    }

    public Task UpdateAsync(Guid id, string name, string platform, string clientVersion, int clientSchema, DateTimeOffset lastSeenAt, CancellationToken ct)
    {
        var device = Devices.First(d => d.Id == id);
        (device.Name, device.Platform, device.ClientVersion, device.ClientSchema, device.LastSeenAt) = (name, platform, clientVersion, clientSchema, lastSeenAt);
        return Task.CompletedTask;
    }
}
