using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chaos.Api.Conformance;

/// <summary>Reads the mail a backend sent: a sign-in code or an invitation link.</summary>
internal interface IMailbox
{
    /// <summary>The newest message sent to the address, polled for up to ten seconds.</summary>
    Task<MailMessage> WaitForAsync(string to, CancellationToken ct = default);
}

internal sealed record MailMessage(string To, string Subject, string Body)
{
    public string Code => Regex.Match(Body, @"\b\d{6}\b") is { Success: true } m ? m.Value : throw new InvalidOperationException("The message has no six digit code: " + Body);
}

/// <summary>Chaos.Server in development sends SMTP to Mailpit; this reads it through the Mailpit HTTP API.</summary>
internal sealed class MailpitMailbox(string baseUrl) : IMailbox
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };

    public async Task<MailMessage> WaitForAsync(string to, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var search = await _http.GetFromJsonAsync<JsonElement>($"api/v1/search?query={Uri.EscapeDataString("to:\"" + to + "\"")}&limit=1", ct);
            if (search.TryGetProperty("messages", out var messages) && messages.GetArrayLength() > 0)
            {
                var id = messages[0].GetProperty("ID").GetString();
                var full = await _http.GetFromJsonAsync<JsonElement>($"api/v1/message/{id}", ct);
                return new MailMessage(to, full.GetProperty("Subject").GetString() ?? string.Empty, full.GetProperty("Text").GetString() ?? string.Empty);
            }

            await Task.Delay(200, ct);
        }

        throw new TimeoutException($"No mail for {to} arrived in Mailpit.");
    }
}

/// <summary>The Worker in local development writes outgoing mail to a D1 table and serves <c>GET /__dev/outbox?to=</c> (CF6); never enabled in production.</summary>
internal sealed class WorkerOutboxMailbox(string baseUrl) : IMailbox
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };

    public async Task<MailMessage> WaitForAsync(string to, CancellationToken ct = default)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var response = await _http.GetAsync($"__dev/outbox?to={Uri.EscapeDataString(to)}", ct);
            if (response.IsSuccessStatusCode)
            {
                var list = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                if (list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
                {
                    var last = list[list.GetArrayLength() - 1];
                    return new MailMessage(to, last.GetProperty("subject").GetString() ?? string.Empty, last.GetProperty("body").GetString() ?? string.Empty);
                }
            }

            await Task.Delay(200, ct);
        }

        throw new TimeoutException($"No mail for {to} arrived in the Worker outbox.");
    }
}
