namespace Chaos.Domain.Validation;

/// <summary>
/// Text of a page or pad note that its owner locked with a password. The app encrypts it on the device (see <c>lock.ts</c> in the desktop
/// frontend), so what the stores hold is an envelope that starts with <see cref="Prefix"/>, never the text. Anything that reads page or
/// note text on the server side (search, history, appending, summaries) has to treat such text as opaque.
/// </summary>
public static class LockedText
{
    public const string Prefix = "chaos-lock:";

    public static bool IsLocked(string? text) => text?.StartsWith(Prefix, StringComparison.Ordinal) == true;
}
