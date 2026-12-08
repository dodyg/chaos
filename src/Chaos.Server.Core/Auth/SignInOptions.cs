namespace Chaos.Server.Auth;

/// <summary>Sign-in limits and timings (PLAN2 §8.4, §8.5). Defaults are the plan's numbers; tests tighten them.</summary>
public sealed class SignInOptions
{
    public const string Section = "SignIn";

    /// <summary>How long an emailed code works.</summary>
    public TimeSpan CodeLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Codes one address may be sent per hour.</summary>
    public int MaxCodesPerEmailPerHour { get; set; } = 5;

    /// <summary>Sign-in form posts one IP address may make per hour.</summary>
    public int MaxAttemptsPerIpPerHour { get; set; } = 20;

    /// <summary>PBKDF2-SHA256 iterations for code hashes.</summary>
    public int Pbkdf2Iterations { get; set; } = 100_000;
}
