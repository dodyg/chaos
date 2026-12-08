namespace Chaos.Server.Auth;

/// <summary>Per-account limits (PLAN2 D5).</summary>
public sealed class LimitsOptions
{
    public const string Section = "Limits";

    public long AccountQuotaBytes { get; set; } = 5L * 1024 * 1024 * 1024;

    /// <summary>Requests one device may make per minute (PLAN2 §8.5).</summary>
    public int RequestsPerMinutePerDevice { get; set; } = 600;
}
