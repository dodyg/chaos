namespace Chaos.Server.Auth;


/// <summary>Outgoing mail through an SMTP relay (<c>Smtp</c> section). No host means mail cannot be sent.</summary>
public sealed class SmtpOptions
{
    public const string Section = "Smtp";

    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "Chaos <no-reply@localhost>";
    public bool EnableSsl { get; set; }
}

/// <summary>
/// Token signing and encryption keys. Outside development both certificates must be configured
/// (<c>Auth:SigningCertificatePath</c>, <c>Auth:EncryptionCertificatePath</c> and passwords); development
/// uses ephemeral keys, so a restart signs the devices out.
/// </summary>
public sealed class KeyOptions
{
    public const string Section = "Auth";

    public string? SigningCertificatePath { get; set; }
    public string? SigningCertificatePassword { get; set; }
    public string? EncryptionCertificatePath { get; set; }
    public string? EncryptionCertificatePassword { get; set; }
}
