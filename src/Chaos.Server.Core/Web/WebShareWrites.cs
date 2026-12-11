using System.Security.Cryptography;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Web;

internal sealed partial class WebTaskWrites
{
    /// <summary>Shares a page publicly, or stops sharing it. Sharing again while it is shared keeps the same link.</summary>
    public Task<WriteOutcome> SetPageSharedAsync(WebCaller caller, Guid pageId, WebShareRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) return InvalidText("Send a request ID.");
        return PushAsync(caller, null, async (scope, token) =>
        {
            if (await read.PageAsync(scope, pageId, token) is not { } page) return Refuse("not-found");
            if (!page.CanChange || page.SpaceId is not { } space) return Refuse(SyncRejection.Forbidden);
            return await ShareChangeAsync(scope, scope.StreamOf(space), "page", pageId, page.PublicPath, request, token);
        }, ct);
    }

    /// <summary>Shares a pad note publicly, or stops sharing it. A drawing is not text and cannot be shared.</summary>
    public Task<WriteOutcome> SetPadSharedAsync(WebCaller caller, Guid noteId, WebShareRequest request, CancellationToken ct)
    {
        if (request.RequestId == Guid.Empty) return InvalidText("Send a request ID.");
        return PushAsync(caller, null, async (scope, token) =>
        {
            if (await read.PadItemAsync(scope, noteId, token) is not { } note) return Refuse("not-found");
            if (note.Kind != 0 || !note.CanChange || note.SpaceId is not { } space) return Refuse(SyncRejection.Forbidden);
            return await ShareChangeAsync(scope, scope.StreamOf(space), "pad", noteId, note.PublicPath, request, token);
        }, ct);
    }

    private async Task<PreparedPush> ShareChangeAsync(ReadScope scope, Guid stream, string kind, Guid id, string? currentPath,
        WebShareRequest request, CancellationToken token)
    {
        var operation = Operation($"{kind}-share", scope, request.RequestId, id.ToString("D"));
        if (await LoggedAsync(stream, operation, token)) return new([]);
        var shared = currentPath is not null;
        if (shared == request.Enabled) return new([]);

        var key = id.ToString("D");
        var hlc = await changes.NextHlcAsync(stream, kind, key, token);
        // 128 random bits, so the link cannot be guessed; the page's own ID is already in the link and is not a secret.
        var secret = request.Enabled ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_') : null;
        return new([WithId(operation, kind, key, new() { ["share"] = Group(hlc, ("ShareToken", secret)) })], Atomic: true);
    }
}
