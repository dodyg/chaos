using Chaos.Server.Ports;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Server.Data;

/// <summary>EF Core adapter for <see cref="IEmailCodeStore"/>.</summary>
public sealed class EfEmailCodeStore(ChaosDbContext db) : IEmailCodeStore
{
    public Task<int> CountSinceAsync(string email, DateTimeOffset since, CancellationToken ct) =>
        db.EmailCodes.CountAsync(c => c.Email == email && c.CreatedAt > since, ct);

    public async Task AddAsync(EmailCode code, CancellationToken ct)
    {
        db.EmailCodes.Add(code);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct) =>
        await db.EmailCodes.Where(c => c.Id == id).ExecuteDeleteAsync(ct);

    public Task<EmailCode?> FindLiveAsync(string email, DateTimeOffset now, CancellationToken ct) =>
        db.EmailCodes.AsNoTracking()
            .Where(c => c.Email == email && c.ConsumedAt == null && c.ExpiresAt > now && c.Attempts < EmailCode.MaxAttempts)
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public async Task<bool> CountAttemptAsync(Guid id, CancellationToken ct) =>
        await db.EmailCodes
            .Where(c => c.Id == id && c.ConsumedAt == null && c.Attempts < EmailCode.MaxAttempts)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Attempts, c => c.Attempts + 1), ct) > 0;

    public async Task<bool> ConsumeAsync(Guid id, DateTimeOffset now, CancellationToken ct) =>
        await db.EmailCodes.Where(c => c.Id == id && c.ConsumedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConsumedAt, now), ct) == 1;
}

/// <summary>EF Core adapter for <see cref="IAccountStore"/>.</summary>
public sealed class EfAccountStore(ChaosDbContext db) : IAccountStore
{
    public Task<Account?> FindByEmailAsync(string email, CancellationToken ct) =>
        db.Accounts.AsNoTracking().Include(a => a.Logins).FirstOrDefaultAsync(a => a.PrimaryEmail == email, ct);

    public Task<bool> EmailExistsAsync(string email, CancellationToken ct) =>
        db.Accounts.AsNoTracking().AnyAsync(a => a.PrimaryEmail == email, ct);

    public Task<AccountLogin?> FindLoginAsync(string provider, string subject, CancellationToken ct) =>
        db.AccountLogins.AsNoTracking().FirstOrDefaultAsync(l => l.Provider == provider && l.Subject == subject, ct);

    public Task<bool> LoginExistsAsync(string provider, string subject, CancellationToken ct) =>
        db.AccountLogins.AnyAsync(l => l.Provider == provider && l.Subject == subject, ct);

    public Task<Account?> FindLiveAsync(Guid id, CancellationToken ct) =>
        db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id && a.DeletedAt == null, ct);

    public async Task<bool> CommitAsync(AccountCommit commit, CancellationToken ct)
    {
        if (commit.NewAccount is not null)
        {
            db.Accounts.Add(commit.NewAccount);
        }

        if (commit.NewStream is not null)
        {
            db.SyncStreams.Add(commit.NewStream);
        }

        foreach (var login in commit.NewLogins)
        {
            if (db.Entry(login).State == EntityState.Detached)
            {
                db.AccountLogins.Add(login);
            }
        }

        if (commit.Audit is not null)
        {
            db.AuditEvents.Add(commit.Audit);
        }

        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException) when (commit.RaceIsExpected && commit.NewAccount is not null)
        {
            // Two first sign-ins may have raced; if the other one made the account, the caller uses it.
            db.ChangeTracker.Clear();
            if (await db.Accounts.AsNoTracking().AnyAsync(a => a.PrimaryEmail == commit.NewAccount.PrimaryEmail, CancellationToken.None))
            {
                return false;
            }

            throw;
        }
    }
}

/// <summary>EF Core adapter for <see cref="IDeviceStore"/>.</summary>
public sealed class EfDeviceStore(ChaosDbContext db) : IDeviceStore
{
    public Task<Device?> FindAsync(Guid id, CancellationToken ct) =>
        db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);

    public async Task<bool> AddAsync(Device device, AuditEvent audit, CancellationToken ct)
    {
        db.Devices.Add(device);
        db.AuditEvents.Add(audit);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task UpdateAsync(Guid id, string name, string platform, string clientVersion, int clientSchema, DateTimeOffset lastSeenAt, CancellationToken ct) =>
        await db.Devices.Where(d => d.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(d => d.Name, name).SetProperty(d => d.Platform, platform)
            .SetProperty(d => d.ClientVersion, clientVersion).SetProperty(d => d.ClientSchema, clientSchema)
            .SetProperty(d => d.LastSeenAt, lastSeenAt), ct);
}

/// <summary>Reports warnings through <c>ILogger</c>.</summary>
public sealed class LoggerChaosLog(ILogger<LoggerChaosLog> logger) : IChaosLog
{
    public void Warning(Exception? error, string message) => logger.LogWarning(error, "{Message}", message);
}
