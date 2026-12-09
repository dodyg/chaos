using System.Text.Json;
using System.Text.Json.Serialization;

namespace Chaos.Cloudflare.Auth;

/// <summary>The OAuth token endpoint's JSON (RFC 6749 5.1 and 5.2).</summary>
internal sealed record TokenWire(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken);

internal sealed record ErrorWire(
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("error_description")] string ErrorDescription);

/// <summary>One message of the development outbox, as <c>GET /__dev/outbox</c> lists it.</summary>
internal sealed record OutboxWire(
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("body")] string Body);

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TokenWire))]
[JsonSerializable(typeof(ErrorWire))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(OutboxWire[]))]
internal partial class WorkerJsonContext : JsonSerializerContext;

internal static class WorkerJson
{
    public static string[] Strings(string json) => JsonSerializer.Deserialize(json, WorkerJsonContext.Default.StringArray) ?? [];
}
