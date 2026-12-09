using Chaos.Cloudflare.Data;
using Chaos.Server.Auth;
using Chaos.Server.Data;
using Chaos.Server.Ports;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Auth;

internal static class D1Convert
{
    public static long Ms(DateTimeOffset time) => time.ToUnixTimeMilliseconds();
    public static DateTimeOffset At(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);
    public static DateTimeOffset? At(long? ms) => ms is { } value ? At(value) : null;
    public static Guid? Id(string? text) => text is null ? null : Guid.Parse(text);
}

/// <summary><see cref="IEmailCodeStore"/> on D1.</summary>
internal sealed class D1EmailCodeStore(CfD1Database db) : IEmailCodeStore
{
    public async Task<int> CountSinceAsync(string email, DateTimeOffset since, CancellationToken ct) =>
        (int)(await D1Queries.CountEmailCodesSinceStatement(db, email, D1Convert.Ms(since)).AllAsync()).DeserializeResults(D1JsonContext.Default.ValueRow)[0].Value;

    public async Task AddAsync(EmailCode code, CancellationToken ct) => await D1Queries.InsertEmailCodeStatement(db, code).RunAsync();

    public async Task DeleteAsync(Guid id, CancellationToken ct) => await D1Queries.DeleteEmailCodeByIdStatement(db, id).RunAsync();

    public async Task<EmailCode?> FindLiveAsync(string email, DateTimeOffset now, CancellationToken ct)
    {
        var rows = (await D1Queries.FindLiveEmailCodeStatement(db, email, D1Convert.Ms(now)).AllAsync()).DeserializeResults(D1JsonContext.Default.EmailCodeD1);
        return rows.Count == 0 ? null : new EmailCode
        {
            Id = Guid.Parse(rows[0].Id), Email = rows[0].Email, CodeHash = rows[0].CodeHash, ExpiresAt = D1Convert.At(rows[0].ExpiresAt),
            Attempts = (int)rows[0].Attempts, ConsumedAt = D1Convert.At(rows[0].ConsumedAt), CreatedAt = D1Convert.At(rows[0].CreatedAt),
        };
    }

    public async Task<bool> CountAttemptAsync(Guid id, CancellationToken ct) => (await D1Queries.CountEmailCodeAttemptStatement(db, id).RunAsync()).Meta.Changes > 0;

    public async Task<bool> ConsumeAsync(Guid id, DateTimeOffset now, CancellationToken ct) => (await D1Queries.ConsumeEmailCodeStatement(db, D1Convert.Ms(now), id).RunAsync()).Meta.Changes == 1;
}

/// <summary><see cref="IAccountStore"/> on D1.</summary>
internal sealed class D1AccountStore(CfD1Database db) : IAccountStore
{
    private static AccountLogin ToLogin(AccountLoginD1 row) => new()
    {
        AccountId = Guid.Parse(row.AccountId), Provider = row.Provider, Subject = row.Subject, Email = row.Email, LinkedAt = D1Convert.At(row.LinkedAt),
    };

    private static Account ToAccount(AccountD1 row) => new()
    {
        Id = Guid.Parse(row.Id), CreatedAt = D1Convert.At(row.CreatedAt), PrimaryEmail = row.PrimaryEmail, DisplayName = row.DisplayName,
        ProfileId = D1Convert.Id(row.ProfileId), PersonalSpaceId = D1Convert.Id(row.PersonalSpaceId), InboxId = D1Convert.Id(row.InboxId),
        StorageBytes = row.StorageBytes, MembershipVersion = row.MembershipVersion, DeletedAt = D1Convert.At(row.DeletedAt),
    };

    public async Task<Account?> FindByEmailAsync(string email, CancellationToken ct)
    {
        var rows = (await D1Queries.FindAccountByEmailStatement(db, email).AllAsync()).DeserializeResults(D1JsonContext.Default.AccountD1);
        if (rows.Count == 0)
        {
            return null;
        }

        var account = ToAccount(rows[0]);
        var logins = (await D1Queries.FindLoginsOfAccountStatement(db, account.Id).AllAsync()).DeserializeResults(D1JsonContext.Default.AccountLoginD1);
        account.Logins.AddRange(logins.Select(ToLogin));
        return account;
    }

    public async Task<bool> EmailExistsAsync(string email, CancellationToken ct) =>
        (await D1Queries.FindAccountByEmailStatement(db, email).AllAsync()).DeserializeResults(D1JsonContext.Default.AccountD1).Count > 0;

    public async Task<AccountLogin?> FindLoginAsync(string provider, string subject, CancellationToken ct)
    {
        var rows = (await D1Queries.FindAccountLoginStatement(db, provider, subject).AllAsync()).DeserializeResults(D1JsonContext.Default.AccountLoginD1);
        return rows.Count == 0 ? null : ToLogin(rows[0]);
    }

    public async Task<bool> LoginExistsAsync(string provider, string subject, CancellationToken ct) => await FindLoginAsync(provider, subject, ct) is not null;

    public async Task<Account?> FindLiveAsync(Guid id, CancellationToken ct)
    {
        var rows = (await D1Queries.FindLiveAccountStatement(db, id).AllAsync()).DeserializeResults(D1JsonContext.Default.AccountD1);
        return rows.Count == 0 ? null : ToAccount(rows[0]);
    }

    public async Task<bool> CommitAsync(AccountCommit commit, CancellationToken ct)
    {
        var statements = new List<CfD1PreparedStatement>();
        if (commit.NewAccount is not null)
        {
            statements.Add(D1Queries.InsertAccountStatement(db, commit.NewAccount));
        }

        if (commit.NewStream is not null)
        {
            statements.Add(D1Queries.InsertSyncStreamStatement(db, commit.NewStream));
        }

        statements.AddRange(commit.NewLogins.Select(login => D1Queries.InsertAccountLoginStatement(db, login)));
        if (commit.Audit is not null)
        {
            statements.Add(D1Queries.InsertAuditEventStatement(db, commit.Audit));
        }

        if (statements.Count == 0)
        {
            return true;
        }

        try
        {
            // One batch is one transaction in D1: a unique-email clash rolls all of it back.
            await db.BatchAsync([.. statements]);
            return true;
        }
        catch (Exception) when (commit.RaceIsExpected && commit.NewAccount is not null)
        {
            if (await EmailExistsAsync(commit.NewAccount.PrimaryEmail, CancellationToken.None))
            {
                return false;
            }

            throw;
        }
    }
}

/// <summary><see cref="IDeviceStore"/> on D1.</summary>
internal sealed class D1DeviceStore(CfD1Database db) : IDeviceStore
{
    public static Device ToDevice(DeviceD1 row) => new()
    {
        Id = Guid.Parse(row.Id), AccountId = Guid.Parse(row.AccountId), Name = row.Name, Platform = row.Platform, ClientVersion = row.ClientVersion,
        ClientSchema = (int)row.ClientSchema, CreatedAt = D1Convert.At(row.CreatedAt), LastSeenAt = D1Convert.At(row.LastSeenAt), RevokedAt = D1Convert.At(row.RevokedAt),
    };

    public async Task<Device?> FindAsync(Guid id, CancellationToken ct)
    {
        var rows = (await D1Queries.FindDeviceStatement(db, id).AllAsync()).DeserializeResults(D1JsonContext.Default.DeviceD1);
        return rows.Count == 0 ? null : ToDevice(rows[0]);
    }

    public async Task<bool> AddAsync(Device device, AuditEvent audit, CancellationToken ct)
    {
        try
        {
            await db.BatchAsync([D1Queries.InsertDeviceStatement(db, device), D1Queries.InsertAuditEventStatement(db, audit)]);
            return true;
        }
        catch (Exception)
        {
            // Another request registered the same device first (the batch rolled back); anything else is an error.
            if (await FindAsync(device.Id, CancellationToken.None) is not null)
            {
                return false;
            }

            throw;
        }
    }

    public async Task UpdateAsync(Guid id, string name, string platform, string clientVersion, int clientSchema, DateTimeOffset lastSeenAt, CancellationToken ct) =>
        await D1Queries.UpdateDeviceDetailsStatement(db, name, platform, clientVersion, clientSchema, D1Convert.Ms(lastSeenAt), id).RunAsync();
}
