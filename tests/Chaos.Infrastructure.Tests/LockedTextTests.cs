using Chaos.Application.Abstractions;
using Chaos.Application.Pad;
using Chaos.Application.Pages;
using Chaos.Infrastructure.Bootstrap;
using Chaos.Infrastructure.Tests.Testing;

namespace Chaos.Infrastructure.Tests;

/// <summary>
/// Pages and pad notes that the app locked with a password (the text is an envelope starting with "chaos-lock:"), and sharing
/// them publicly: locked text is left out of search and history, is never appended to, and a share is just a token on the item.
/// </summary>
public sealed class LockedTextTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 14, 9, 0, 0, TimeSpan.Zero);
    private const string Envelope = "chaos-lock:1:32768:3:1:AAAAAAAAAAAAAAAAAAAAAA:AAAAAAAAAAAAAAAA:QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVo";

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance() => Now = Now.AddMinutes(1);
    }

    private sealed class GuidIds : IIdGenerator
    {
        public Guid NewId() => Guid.NewGuid();
    }

    private sealed class Host : IDisposable
    {
        public required ChaosStorageHandle Storage { get; init; }
        public required ManualClock Clock { get; init; }
        public required PageCommands Pages { get; init; }
        public required PadCommands Pad { get; init; }

        public static async Task<Host> StartAsync()
        {
            var clock = new ManualClock(Start);
            var ids = new GuidIds();
            var storage = await StorageBootstrap.StartAsync(StorageOptions.FromDataRoot(TestPaths.NewDataRoot()), "0.1.0", ids, clock, CancellationToken.None);
            return new Host { Storage = storage, Clock = clock, Pages = new PageCommands(storage.Store, ids, clock), Pad = new PadCommands(storage.Store, ids, clock) };
        }

        public void Dispose() => Storage.Dispose();
    }

    private static string Op() => Guid.NewGuid().ToString();

    private static async Task<AppException> ThrowsAsync(Func<Task> action)
    {
        try { await action(); }
        catch (AppException error) { return error; }
        throw new InvalidOperationException("Expected an AppException.");
    }

    [Test]
    public async Task LockedPage_IsFoundByTitleOnly_KeepsNoHistory_AndIsNeverAppendedTo()
    {
        using var host = await Host.StartAsync();
        var page = (await host.Pages.CreateAsync(new(Op(), null, "Vault", "the secret-sauce recipe"))).Page;
        await Assert.That((await host.Pages.SearchAsync("secret-sauce", 10)).Select(p => p.Id)).IsEquivalentTo([page.Id]);
        await Assert.That((await host.Pages.ListRevisionsAsync(page.Id)).Count).IsGreaterThan(0);

        host.Clock.Advance();
        var locked = await host.Pages.SaveAsync(new(page.Id, 2, "Vault", Envelope));

        await Assert.That(locked.Applied).IsTrue();
        await Assert.That((await host.Pages.SearchAsync("secret-sauce", 10)).Count).IsEqualTo(0); // the old text is out of the index
        await Assert.That((await host.Pages.SearchAsync("QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVo", 10)).Count).IsEqualTo(0); // and the envelope is not indexed
        await Assert.That((await host.Pages.SearchAsync("Vault", 10)).Select(p => p.Id)).IsEquivalentTo([page.Id]); // the title still finds it
        await Assert.That((await host.Pages.ListRevisionsAsync(page.Id)).Count).IsEqualTo(0); // every earlier version held the text

        host.Clock.Advance();
        await host.Pages.SaveAsync(new(page.Id, 3, "Vault", Envelope + "x"));
        await Assert.That((await host.Pages.ListRevisionsAsync(page.Id)).Count).IsEqualTo(0); // and none is kept from now on

        // A locked daily page cannot be written to, and locked text cannot be written onto a day.
        var day = new DateOnly(2026, 11, 14);
        var daily = (await host.Pages.CreateDailyAsync(new(Op(), day, "Today"))).Page;
        host.Clock.Advance();
        await host.Pages.SaveAsync(new(daily.Id, 2, daily.Title, Envelope));
        var intoLocked = await ThrowsAsync(() => host.Pages.AppendToDailyAsync(new(Op(), day, "more")));
        var lockedText = await ThrowsAsync(() => host.Pages.AppendToDailyAsync(new(Op(), day.AddDays(1), Envelope)));
        await Assert.That(intoLocked.Message).Contains("locked");
        await Assert.That(lockedText.Message).Contains("locked");
    }

    [Test]
    public async Task LockedNote_IsNotSearchable_AndCannotBecomeOrJoinAPage()
    {
        using var host = await Host.StartAsync();
        var note = (await host.Pad.CreateAsync(new(Op(), "quince jam recipe"))).Item;
        await Assert.That((await host.Pad.SearchAsync("quince", 10)).Select(n => n.Item.Id)).IsEquivalentTo([note.Id]);

        host.Clock.Advance();
        var locked = await host.Pad.SaveTextAsync(new(note.Id, 2, Envelope));

        await Assert.That(locked.Applied).IsTrue();
        await Assert.That((await host.Pad.SearchAsync("quince", 10)).Count).IsEqualTo(0);
        await Assert.That((await host.Pad.SearchAsync("QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVo", 10)).Count).IsEqualTo(0);
        var toPage = await ThrowsAsync(() => host.Pages.MovePadNoteAsync(new(Op(), note.Id, locked.Item.Version, null, null)));
        var toDay = await ThrowsAsync(() => host.Pages.AppendPadNoteAsync(new(Op(), note.Id, locked.Item.Version, new DateOnly(2026, 11, 14))));
        await Assert.That(toPage.Message).Contains("locked");
        await Assert.That(toDay.Message).Contains("locked");
    }

    [Test]
    public async Task SharingAPage_SetsAToken_KeepsItWhenRepeated_AndClearsItWhenStopped()
    {
        using var host = await Host.StartAsync();
        var page = (await host.Pages.CreateAsync(new(Op(), null, "Menu", "Soup"))).Page;
        await Assert.That(page.ShareToken).IsNull();

        host.Clock.Advance();
        var shared = (await host.Pages.SetSharedAsync(new(Op(), page.Id, page.Version, true))).Page;
        await Assert.That(shared.ShareToken).IsNotNull();
        await Assert.That(shared.ShareToken!.Length).IsGreaterThanOrEqualTo(20);

        host.Clock.Advance();
        var again = (await host.Pages.SetSharedAsync(new(Op(), page.Id, shared.Version, true))).Page;
        await Assert.That(again.ShareToken).IsEqualTo(shared.ShareToken); // the same link
        await Assert.That(again.Version).IsEqualTo(shared.Version); // and nothing changed

        // Editing the text keeps the page public.
        host.Clock.Advance();
        var edited = (await host.Pages.SaveAsync(new(page.Id, 2, "Menu", "Soup and bread"))).Page;
        await Assert.That(edited.ShareToken).IsEqualTo(shared.ShareToken);

        host.Clock.Advance();
        var stopped = (await host.Pages.SetSharedAsync(new(Op(), page.Id, edited.Version, false))).Page;
        await Assert.That(stopped.ShareToken).IsNull();
        var stale = await ThrowsAsync(() => host.Pages.SetSharedAsync(new(Op(), page.Id, shared.Version, true)));
        await Assert.That(stale.Message).IsNotEmpty(); // an out-of-date version is refused, not applied
    }

    [Test]
    public async Task SharingANote_SetsAndClearsItsToken()
    {
        using var host = await Host.StartAsync();
        var note = (await host.Pad.CreateAsync(new(Op(), "A public thought"))).Item;

        host.Clock.Advance();
        var shared = (await host.Pad.SetSharedAsync(new(Op(), note.Id, note.Version, true))).Item;
        await Assert.That(shared.ShareToken).IsNotNull();

        host.Clock.Advance();
        var stopped = (await host.Pad.SetSharedAsync(new(Op(), note.Id, shared.Version, false))).Item;
        await Assert.That(stopped.ShareToken).IsNull();
    }
}
