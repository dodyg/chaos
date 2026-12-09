using TUnit.Core;

namespace Chaos.Api.Conformance;

/// <summary>Where the suite points: <c>CHAOS_CONFORMANCE_BASE_URL</c> and <c>CHAOS_CONFORMANCE_MAILBOX</c> (<c>mailpit:URL</c> or <c>worker-outbox:URL</c>).</summary>
internal static class Target
{
    public static readonly string? BaseUrl = Environment.GetEnvironmentVariable("CHAOS_CONFORMANCE_BASE_URL")?.TrimEnd('/');
    public static readonly string? MailboxSetting = Environment.GetEnvironmentVariable("CHAOS_CONFORMANCE_MAILBOX");

    public static bool Configured => !string.IsNullOrWhiteSpace(BaseUrl);

    public const string SkipReason = "CHAOS_CONFORMANCE_BASE_URL is not set, so there is no backend to test. Run eng/conformance-server.ps1 or eng/conformance-worker.ps1.";

    public static Uri Uri(string path = "") => new(BaseUrl! + path);

    /// <summary>The mailbox adapter, or an exception that says how to configure it (a configured target without a mailbox is an error, not a skip).</summary>
    public static IMailbox Mailbox => _mailbox.Value;

    private static readonly Lazy<IMailbox> _mailbox = new(() => MailboxSetting switch
    {
        { } s when s.StartsWith("mailpit:", StringComparison.Ordinal) => new MailpitMailbox(s["mailpit:".Length..]),
        { } s when s.StartsWith("worker-outbox:", StringComparison.Ordinal) => new WorkerOutboxMailbox(s["worker-outbox:".Length..]),
        _ => throw new InvalidOperationException("CHAOS_CONFORMANCE_MAILBOX must be mailpit:<url> or worker-outbox:<url>."),
    });
}

/// <summary>Marks a test class as part of the conformance suite: skipped (never passed) when no target is configured.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class ConformanceAttribute : SkipAttribute
{
    public ConformanceAttribute() : base(Target.SkipReason)
    {
    }

    public override Task<bool> ShouldSkip(TestRegisteredContext context) => Task.FromResult(!Target.Configured);
}
