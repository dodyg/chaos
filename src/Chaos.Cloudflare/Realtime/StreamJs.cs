using System.Runtime.InteropServices.JavaScript;
using SharpFlare;

namespace Chaos.Cloudflare.Realtime;

/// <summary>
/// The open response stream a Durable Object keeps writing to (spike S4): a JS <c>ReadableStream</c> owned by <c>stream.mjs</c>,
/// addressed by a small integer. <c>patch-shim.mjs</c> registers the module in the generated shim after every build.
/// </summary>
internal static partial class StreamJs
{
    [JSImport("open", "chaos.stream")] private static partial int Open();
    [JSImport("response", "chaos.stream")] private static partial JSObject Response(int id, string contentType);
    [JSImport("write", "chaos.stream")] internal static partial bool Write(int id, string text);
    [JSImport("close", "chaos.stream")] internal static partial void Close(int id);

    /// <summary>A <c>text/event-stream</c> response that stays open; write to it with <see cref="Write"/> by the returned id.</summary>
    public static CfResponse StartEvents(out int id)
    {
        id = Open();
        return SecurityHeaders.Apply(new CfResponse(Response(id, "text/event-stream")), "/v1/events");
    }
}
