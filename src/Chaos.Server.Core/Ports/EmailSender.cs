namespace Chaos.Server.Auth;

/// <summary>Sends one plain-text email. Implementations never log the body (it holds a sign-in code).</summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken ct);
    Task SendHtmlAsync(string to, string subject, string text, string html, CancellationToken ct) =>
        SendAsync(to, subject, text, ct);
}
