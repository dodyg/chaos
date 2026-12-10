using System.Text;
using System.Text.Json;
using Chaos.Server.Auth;
using Chaos.Server.Ports;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Auth;

/// <summary>
/// Sends mail through Cloudflare Email Service's REST API (D-CF2): <c>POST /accounts/{id}/email/sending/send</c> with a bearer token. The sender
/// domain must be onboarded for Email Sending on the account. Subjects and bodies come from Core, as for the SMTP sender of Chaos.Server.
/// Nothing about a message (address, subject, body) is logged; a refusal throws with the status and Cloudflare's error code only.
/// </summary>
internal sealed class CloudflareEmailSender(string accountId, string apiToken, string from, string fromName) : IEmailSender
{
    public Task SendAsync(string to, string subject, string body, CancellationToken ct) => Post(to, subject, body, null);

    public Task SendHtmlAsync(string to, string subject, string text, string html, CancellationToken ct) => Post(to, subject, text, html);

    private async Task Post(string to, string subject, string text, string? html)
    {
        var json = new MemoryStream();
        using (var writer = new Utf8JsonWriter(json))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("from");
            writer.WriteString("address", from);
            writer.WriteString("name", fromName);
            writer.WriteEndObject();
            writer.WriteString("to", to);
            writer.WriteString("subject", subject);
            writer.WriteString("text", text);
            if (html is not null)
            {
                writer.WriteString("html", html);
            }

            writer.WriteEndObject();
        }

        var init = new CfFetchInit
        {
            Method = "POST",
            TextBody = Encoding.UTF8.GetString(json.ToArray()),
            Headers = new CfHeaders { ["content-type"] = "application/json", ["authorization"] = "Bearer " + apiToken },
        };
        var response = await CfFetch.FetchAsync($"https://api.cloudflare.com/client/v4/accounts/{accountId}/email/sending/send", init);
        if (response.Status is >= 200 and < 300)
        {
            return;
        }

        throw new InvalidOperationException($"Cloudflare Email Service refused the message: {response.Status} {ErrorCode(await response.TextAsync())}");
    }

    /// <summary>The first error code of the API's answer (a number such as 10206), never the message, which can name an address.</summary>
    private static string ErrorCode(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
                && errors[0].TryGetProperty("code", out var code) ? "code " + code.ToString() : "no error code";
        }
        catch (JsonException)
        {
            return "no error code";
        }
    }
}

/// <summary>Chooses the mail sender: the dev outbox when <c>CHAOS_DEV_OUTBOX=1</c> (local runs and the conformance suite), else Cloudflare Email Service when it is configured.</summary>
internal static class MailSenders
{
    public const string Token = "CHAOS_EMAIL_API_TOKEN";

    public static IEmailSender Create(CfEnv env, CfD1Database db)
    {
        if (env.TryGetVar("CHAOS_DEV_OUTBOX") == "1")
        {
            return new DevOutboxEmailSender(db, true, TimeProvider.System);
        }

        var account = env.TryGetVar("CHAOS_MAIL_ACCOUNT_ID");
        var from = env.TryGetVar("CHAOS_MAIL_FROM");
        string? token = null;
        try
        {
            token = env.GetSecret(Token);
        }
        catch (Exception)
        {
            // Not set: the sender below says so when a message is sent.
        }

        return string.IsNullOrEmpty(account) || string.IsNullOrEmpty(from) || string.IsNullOrEmpty(token)
            ? new DevOutboxEmailSender(db, false, TimeProvider.System)
            : new CloudflareEmailSender(account, token, from, env.TryGetVar("CHAOS_MAIL_FROM_NAME") is { Length: > 0 } name ? name : "Chaos");
    }
}
