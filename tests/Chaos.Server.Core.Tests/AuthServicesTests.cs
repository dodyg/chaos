using Chaos.Server.Api;
using Chaos.Server.Auth;
using Chaos.Server.Data;

namespace Chaos.Server.Core.Tests;

public class EmailCodeServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
    private readonly FakeClock _clock = new(T0);
    private readonly FakeMail _mail = new();
    private readonly FakeLog _log = new();
    private readonly FakeEmailCodeStore _store = new();
    private readonly SignInOptions _options = new() { Pbkdf2Iterations = 1000 };

    private EmailCodeService Service() => new(_store, _mail, _clock, _options, _log);

    private string LastCode() => _mail.Sent[^1].Body.Split("code is ")[1][..6];

    [Test]
    public async Task A_code_is_sent_stored_hashed_and_accepted_once()
    {
        var service = Service();
        await Assert.That(await service.IssueAsync("a@example.com", default)).IsEqualTo(CodeIssue.Sent);
        var code = LastCode();
        await Assert.That(_store.Codes[0].CodeHash).DoesNotContain(code);

        await Assert.That(await service.VerifyAsync("a@example.com", code, default)).IsEqualTo(CodeCheck.Accepted);
        await Assert.That(await service.VerifyAsync("a@example.com", code, default)).IsEqualTo(CodeCheck.NoLiveCode);
    }

    [Test]
    public async Task A_wrong_code_counts_an_attempt_and_five_attempts_burn_the_code()
    {
        var service = Service();
        await service.IssueAsync("a@example.com", default);
        var good = LastCode();
        var bad = good == "000000" ? "111111" : "000000";
        for (var i = 0; i < EmailCode.MaxAttempts; i++)
        {
            await Assert.That(await service.VerifyAsync("a@example.com", bad, default)).IsEqualTo(CodeCheck.Wrong);
        }

        await Assert.That(await service.VerifyAsync("a@example.com", good, default)).IsEqualTo(CodeCheck.NoLiveCode);
    }

    [Test]
    public async Task Codes_expire_and_the_hourly_limit_applies()
    {
        var service = Service();
        await service.IssueAsync("a@example.com", default);
        var code = LastCode();
        _clock.Now = T0 + _options.CodeLifetime + TimeSpan.FromSeconds(1);
        await Assert.That(await service.VerifyAsync("a@example.com", code, default)).IsEqualTo(CodeCheck.NoLiveCode);

        _clock.Now = T0;
        for (var i = 1; i < _options.MaxCodesPerEmailPerHour; i++)
        {
            await service.IssueAsync("a@example.com", default);
        }

        await Assert.That(await service.IssueAsync("a@example.com", default)).IsEqualTo(CodeIssue.RateLimited);
    }

    [Test]
    public async Task A_failed_send_removes_the_code_and_logs_without_it()
    {
        _mail.Fail = true;
        var result = await Service().IssueAsync("a@example.com", default);
        await Assert.That(result).IsEqualTo(CodeIssue.SendFailed);
        await Assert.That(_store.Codes.Count).IsEqualTo(0);
        await Assert.That(_log.Warnings.Count).IsEqualTo(1);
    }
}

public class AccountServiceTests
{
    private readonly FakeAccountStore _store = new();
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));

    private AccountService Service() => new(_store, _clock);

    [Test]
    public async Task First_email_sign_in_creates_the_account_its_stream_login_and_audit_row()
    {
        var account = await Service().SignInWithEmailAsync(" Person@Example.COM ", default);
        await Assert.That(account!.PrimaryEmail).IsEqualTo("person@example.com");
        await Assert.That(_store.Streams.Single().Id).IsEqualTo(account.Id);
        await Assert.That(_store.Logins.Single().Provider).IsEqualTo(LoginProviders.Email);
        await Assert.That(_store.Audit.Single().Kind).IsEqualTo(AuditKinds.SignIn);

        await Service().SignInWithEmailAsync("person@example.com", default);
        await Assert.That(_store.Accounts.Count).IsEqualTo(1);
        await Assert.That(_store.Logins.Count).IsEqualTo(1);
        await Assert.That(_store.Audit.Count).IsEqualTo(2);
    }

    [Test]
    public async Task A_deleted_account_cannot_sign_in()
    {
        await Service().SignInWithEmailAsync("gone@example.com", default);
        _store.Accounts[0].DeletedAt = _clock.Now;
        await Assert.That(await Service().SignInWithEmailAsync("gone@example.com", default)).IsNull();
    }

    [Test]
    public async Task Losing_the_first_sign_in_race_uses_the_winners_account()
    {
        var winner = new Account { Id = Guid.NewGuid(), CreatedAt = _clock.Now, PrimaryEmail = "race@example.com" };
        _store.RaceWinner = winner;
        var account = await Service().SignInWithEmailAsync("race@example.com", default);
        await Assert.That(account!.Id).IsEqualTo(winner.Id);
        await Assert.That(_store.Accounts.Count).IsEqualTo(1);
    }

    [Test]
    public async Task An_external_login_never_joins_an_existing_address_without_an_email_code()
    {
        await Service().SignInWithEmailAsync("person@example.com", default);
        var result = await Service().SignInExternalAsync(LoginProviders.Google, "g-1", "Person@Example.com", true, default);
        await Assert.That(result.Outcome).IsEqualTo(ExternalLoginOutcome.NeedsEmailConfirmation);
        await Assert.That(_store.Logins.Count(l => l.Provider == LoginProviders.Google)).IsEqualTo(0);
    }

    [Test]
    public async Task An_external_login_needs_a_verified_address_to_create_an_account_and_then_signs_in_again()
    {
        var service = Service();
        await Assert.That((await service.SignInExternalAsync(LoginProviders.Google, "g-2", "new@example.com", false, default)).Outcome)
            .IsEqualTo(ExternalLoginOutcome.Rejected);
        await Assert.That((await service.SignInExternalAsync(LoginProviders.Google, "g-2", null, true, default)).Outcome)
            .IsEqualTo(ExternalLoginOutcome.Rejected);

        var created = await service.SignInExternalAsync(LoginProviders.Google, "g-2", "new@example.com", true, default);
        await Assert.That(created.Outcome).IsEqualTo(ExternalLoginOutcome.SignedIn);
        var again = await service.SignInExternalAsync(LoginProviders.Google, "g-2", null, false, default);
        await Assert.That(again.Account!.Id).IsEqualTo(created.Account!.Id);
    }

    [Test]
    public async Task Linking_adds_a_provider_login_once()
    {
        var service = Service();
        await service.LinkExternalAsync("person@example.com", LoginProviders.GitHub, "gh-1", default);
        await service.LinkExternalAsync("person@example.com", LoginProviders.GitHub, "gh-1", default);
        await Assert.That(_store.Logins.Count(l => l.Provider == LoginProviders.GitHub)).IsEqualTo(1);
        await Assert.That(_store.Accounts.Count).IsEqualTo(1);
    }
}

public class DeviceRegistrationTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private readonly FakeDeviceStore _store = new();
    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero));

    private Task<DeviceRegistrationResult> Register(Guid device, Guid token, string name = "Laptop", int schema = 15, Guid? account = null) =>
        new DeviceRegistration(_store, _clock).RegisterAsync(account ?? Owner, token, new RegisterDeviceRequest(device, name, "windows", "1.0", schema), default);

    [Test]
    public async Task A_new_device_is_registered_with_an_audit_row_then_updated()
    {
        var id = Guid.NewGuid();
        var first = await Register(id, id);
        await Assert.That(first.Outcome).IsEqualTo(DeviceRegistrationOutcome.Registered);
        await Assert.That(_store.Audit.Single().Kind).IsEqualTo(AuditKinds.DeviceAdded);

        _clock.Now += TimeSpan.FromHours(1);
        var second = await Register(id, id, name: "Renamed", schema: 16);
        await Assert.That(second.Outcome).IsEqualTo(DeviceRegistrationOutcome.Updated);
        await Assert.That(second.Device!.Name).IsEqualTo("Renamed");
        await Assert.That(_store.Devices.Single().ClientSchema).IsEqualTo(16);
        await Assert.That(_store.Audit.Count).IsEqualTo(1);
    }

    [Test]
    public async Task The_refusals_are_distinct()
    {
        var id = Guid.NewGuid();
        await Assert.That((await Register(id, Guid.NewGuid())).Outcome).IsEqualTo(DeviceRegistrationOutcome.WrongDevice);
        await Assert.That((await Register(id, id, name: " ")).Outcome).IsEqualTo(DeviceRegistrationOutcome.Invalid);
        await Assert.That((await Register(id, id, schema: -1)).Outcome).IsEqualTo(DeviceRegistrationOutcome.Invalid);

        await Register(id, id);
        await Assert.That((await Register(id, id, account: Guid.NewGuid())).Outcome).IsEqualTo(DeviceRegistrationOutcome.OtherAccount);
        _store.Devices[0].RevokedAt = _clock.Now;
        await Assert.That((await Register(id, id)).Outcome).IsEqualTo(DeviceRegistrationOutcome.Removed);
    }

    [Test]
    public async Task Losing_the_first_registration_race_is_busy()
    {
        _store.LoseRace = true;
        var id = Guid.NewGuid();
        await Assert.That((await Register(id, id)).Outcome).IsEqualTo(DeviceRegistrationOutcome.Busy);
    }
}
