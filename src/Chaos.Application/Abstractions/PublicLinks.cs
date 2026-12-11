namespace Chaos.Application.Abstractions;

/// <summary>
/// The web address anyone can open to read a page or note that was shared publicly, or null while this device has no account and
/// service address to build one from. <paramref name="kind"/> is "page" or "pad".
/// </summary>
public interface IPublicLinks
{
    Task<string?> LinkAsync(string kind, string spaceId, string id, string token, CancellationToken ct);
}
