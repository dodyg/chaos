using System.Text.Json.Serialization;
using SharpFlare;

namespace Chaos.Cloudflare;

/// <summary>The error body of Chaos.Server (ASP.NET Core ProblemDetails, plus <c>code</c> where the server sets one).</summary>
internal sealed record ProblemBody(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("status")] int Status,
    [property: JsonPropertyName("detail")] string? Detail,
    [property: JsonPropertyName("code")] string? Code = null);

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ProblemBody))]
internal partial class ProblemJsonContext : JsonSerializerContext;

internal static class ProblemResults
{
    public static CfResponse Problem(int status, string? detail, string? code = null)
    {
        var (type, title) = status switch
        {
            400 => ("https://tools.ietf.org/html/rfc9110#section-15.5.1", "Bad Request"),
            401 => ("https://tools.ietf.org/html/rfc9110#section-15.5.2", "Unauthorized"),
            403 => ("https://tools.ietf.org/html/rfc9110#section-15.5.4", "Forbidden"),
            404 => ("https://tools.ietf.org/html/rfc9110#section-15.5.5", "Not Found"),
            409 => ("https://tools.ietf.org/html/rfc9110#section-15.5.10", "Conflict"),
            429 => ("https://tools.ietf.org/html/rfc9110#section-15.5.30", "Too Many Requests"),
            503 => ("https://tools.ietf.org/html/rfc9110#section-15.6.4", "Service Unavailable"),
            _ => ("https://tools.ietf.org/html/rfc9110#section-15.6.1", "An error occurred while processing your request."),
        };
        return CfResponse.Json(new ProblemBody(type, title, status, detail, code), ProblemJsonContext.Default.ProblemBody, status)
            .WithHeader("content-type", "application/problem+json");
    }
}
