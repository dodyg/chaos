namespace Chaos.Server.Web;

/// <summary>The caller of a web write: the signed-in account and its web device.</summary>
internal readonly record struct WebCaller(Guid AccountId, Guid DeviceId);

/// <summary>What the web device row looks like to the sync service.</summary>
public static class WebClient
{
    public const string Platform = "web";
    public const int ClientSchema = 18;
}

/// <summary>The outcome of a web write, independent of the HTTP stack: a status, a problem message and the task for a 200.</summary>
internal sealed record WriteOutcome(int Status, string? Detail = null, WebTask? Task = null)
{
    public static WriteOutcome Ok(WebTask task) => new(200, null, task);
    public static WriteOutcome NoContent { get; } = new(204);
    public static WriteOutcome NotFound { get; } = new(404);
    public static WriteOutcome Unauthorized { get; } = new(401);
    public static WriteOutcome Problem(string detail, int status) => new(status, detail);
}
