namespace Chaos.Server.Auth;

/// <summary>Sharing limits from PLAN3 E8. Hosts may lower or raise them without changing the permission rules.</summary>
public sealed class SharingOptions
{
    public const string Section = "Sharing";
    public int MaxPeoplePerSpace { get; set; } = 50;
    public int MaxAgentsPerSpace { get; set; } = 10;
    public int MaxSpacesPerAccount { get; set; } = 100;
    public int MaxOpenInvitesPerSpace { get; set; } = 50;
    public int MaxInviteEmailsPerAccountPerDay { get; set; } = 20;
    public int InviteAcceptsPerAccountPerHour { get; set; } = 20;
    public int InviteAcceptsPerIpPerHour { get; set; } = 20;

    /// <summary>
    /// The service's public address, such as <c>https://chaos.example.com</c>. Invite links are built from it, never
    /// from the request's Host header, which the caller controls. Required outside development.
    /// </summary>
    public string? PublicBaseUrl { get; set; }

    public static bool IsValidPublicBaseUrl(string? value) =>
        value is null
        || (Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
            && string.IsNullOrEmpty(uri.UserInfo));
}
