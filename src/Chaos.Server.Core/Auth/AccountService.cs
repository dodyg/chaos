using Chaos.Server.Data;
using Chaos.Server.Ports;

namespace Chaos.Server.Auth;

public enum ExternalLoginOutcome
{
    SignedIn,

    /// <summary>The provider's email belongs to an existing account: the person must confirm with an email code first (PLAN2 §8.4 step 5).</summary>
    NeedsEmailConfirmation,

    /// <summary>The provider gave no verified email, so no account can be made from it.</summary>
    Rejected,
}

public sealed record ExternalLoginResult(ExternalLoginOutcome Outcome, Account? Account);

/// <summary>Finds, creates and links accounts. Accounts are created on first sign-in.</summary>
public sealed class AccountService(IAccountStore store, TimeProvider clock)
{
    public static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    /// <summary>A sign-in proved by an email code. Null when the account was deleted.</summary>
    public Task<Account?> SignInWithEmailAsync(string email, CancellationToken ct) => SignInWithEmailAsync(email, retry: true, ct);

    private async Task<Account?> SignInWithEmailAsync(string email, bool retry, CancellationToken ct)
    {
        email = NormalizeEmail(email);
        var account = await store.FindByEmailAsync(email, ct);
        if (account is { DeletedAt: not null })
        {
            return null;
        }

        var isNew = account is null;
        Account? created = null;
        SyncStream? stream = null;
        if (account is null)
        {
            (created, stream) = CreateAccount(email);
            account = created;
        }

        // The code proved the address, so the email login exists on every account that owns it.
        var logins = new List<AccountLogin>();
        if (isNew || !account.Logins.Any(l => l.Provider == LoginProviders.Email && l.Subject == email))
        {
            var login = NewLogin(account.Id, LoginProviders.Email, email, email);
            logins.Add(login);
            account.Logins.Add(login);
        }

        // On a race the store reports it (false) only for a new account; the other request's account is then used.
        if (!await store.CommitAsync(new AccountCommit(created, stream, logins, SignInAudit(account.Id), RaceIsExpected: isNew && retry), ct))
        {
            return await SignInWithEmailAsync(email, retry: false, ct);
        }

        return account;
    }

    public async Task<ExternalLoginResult> SignInExternalAsync(string provider, string subject, string? email, bool emailVerified, CancellationToken ct)
    {
        var existing = await store.FindLoginAsync(provider, subject, ct);
        if (existing is not null)
        {
            var linked = await store.FindLiveAsync(existing.AccountId, ct);
            if (linked is null)
            {
                return new(ExternalLoginOutcome.Rejected, null);
            }

            await store.CommitAsync(new AccountCommit(null, null, [], SignInAudit(linked.Id)), ct);
            return new(ExternalLoginOutcome.SignedIn, linked);
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            return new(ExternalLoginOutcome.Rejected, null);
        }

        email = NormalizeEmail(email);
        // Whether or not the provider vouches for the address, an existing account is never joined without an email code.
        if (await store.EmailExistsAsync(email, ct))
        {
            return new(ExternalLoginOutcome.NeedsEmailConfirmation, null);
        }

        if (!emailVerified)
        {
            return new(ExternalLoginOutcome.Rejected, null);
        }

        var (account, stream) = CreateAccount(email);
        var login = NewLogin(account.Id, provider, subject, email);
        await store.CommitAsync(new AccountCommit(account, stream, [login], SignInAudit(account.Id)), ct);
        account.Logins.Add(login);
        return new(ExternalLoginOutcome.SignedIn, account);
    }

    /// <summary>Adds a provider login to the account that owns <paramref name="email"/>, after the email code was accepted.</summary>
    public async Task<Account?> LinkExternalAsync(string email, string provider, string subject, CancellationToken ct)
    {
        var account = await SignInWithEmailAsync(email, ct);
        if (account is null)
        {
            return null;
        }

        if (!await store.LoginExistsAsync(provider, subject, ct))
        {
            await store.CommitAsync(new AccountCommit(null, null, [NewLogin(account.Id, provider, subject, NormalizeEmail(email))], null), ct);
        }

        return account;
    }

    private (Account Account, SyncStream Stream) CreateAccount(string email)
    {
        var account = new Account { Id = Guid.NewGuid(), CreatedAt = clock.GetUtcNow(), PrimaryEmail = email };
        var stream = new SyncStream { Id = account.Id, AccountId = account.Id, Kind = 1, CreatedAt = account.CreatedAt };
        return (account, stream);
    }

    private AccountLogin NewLogin(Guid accountId, string provider, string subject, string? email) =>
        new() { AccountId = accountId, Provider = provider, Subject = subject, Email = email, LinkedAt = clock.GetUtcNow() };

    private AuditEvent SignInAudit(Guid accountId) =>
        new() { AccountId = accountId, Kind = AuditKinds.SignIn, At = clock.GetUtcNow() };
}
