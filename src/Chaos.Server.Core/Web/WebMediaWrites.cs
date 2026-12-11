using System.Security.Cryptography;
using Chaos.Server.Blobs;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using Chaos.Sync;

namespace Chaos.Server.Web;

/// <summary>A photo or voice recording sent from the PWA as one request: the bytes are the body, the rest comes from the query.</summary>
public sealed record WebPadMedia(Guid RequestId, string FileName, string MediaType, string? Title, int? Width, int? Height);

internal sealed partial class WebTaskWrites
{
    /// <summary>Most bytes one PWA upload may carry; the PWA shrinks photos before sending, and a voice note this size is many minutes.</summary>
    public const int MaxMediaBytes = 10 * 1024 * 1024;

    private static readonly HashSet<string> PadImageTypes = new(StringComparer.OrdinalIgnoreCase) { "image/png", "image/jpeg", "image/gif", "image/webp" };

    /// <summary>
    /// Stores the file as a blob in the account's stream (hashing, scanning and encrypting as for any upload), then creates the pad note,
    /// its attachment row and the link between them in one atomic write, so the desktop sees a note and a file it can download. Sending
    /// the same request ID again finds the blob and the note already there and changes nothing.
    /// </summary>
    public async Task<WriteOutcome> CreatePadMediaAsync(WebCaller caller, BlobService blobs, WebPadMedia media, byte[] bytes, CancellationToken ct)
    {
        var type = media.MediaType.Split(';')[0].Trim().ToLowerInvariant();
        if (media.RequestId == Guid.Empty || bytes.Length == 0 || bytes.Length > MaxMediaBytes)
            return WriteOutcome.Problem("Choose a photo or recording of up to 10 MB.", 400);
        if (!PadImageTypes.Contains(type) && !type.StartsWith("audio/", StringComparison.Ordinal))
            return WriteOutcome.Problem("Only photos and audio recordings can be added here.", 400);

        var name = FileNameOf(media.FileName, type);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var stored = await StoreBlobAsync(caller, blobs, sha, bytes, ct);
        if (stored is not null) return stored;

        return await PushAsync(caller, null, async (scope, token) =>
        {
            if (scope.Account.PersonalSpaceId is not { } space || scope.Account.ProfileId is null) return Refuse("setup-required");
            var operation = Operation("pad-media", scope, media.RequestId);
            if (await LoggedAsync(scope.AccountId, operation, token)) return new([]);

            var attachment = NameBasedId.Create($"pwa:{scope.AccountId:D}:pad-media-file:{media.RequestId:D}");
            var escaped = name.Replace("\\", "\\\\").Replace("[", "\\[").Replace("]", "\\]");
            var link = $"{(PadImageTypes.Contains(type) ? "!" : "")}[{escaped}](chaos:attachment/{attachment:D})";
            var title = media.Title?.Trim() is { Length: > 0 } text ? $"{text}\n\n" : "";
            if (!TryMarkdown(title + link + "\n", out var body)) return Refuse("not-found");

            var now = time.GetUtcNow();
            var pad = await CreatePadAsync(scope, space, operation, body, now, token);
            if (pad.Changes.Count == 0) return pad;

            var key = attachment.ToString("D");
            var hlc = await changes.NextHlcAsync(scope.AccountId, "attachment", key, token);
            var file = WithId(NameBasedId.Create($"pwa:{scope.AccountId:D}:pad-media-change:{media.RequestId:D}"), "attachment", key, new()
            {
                ["create"] = Group(hlc, ("SpaceId", space.ToString("D")), ("OwnerKind", 3L), ("OwnerId", operation.ToString("D")), ("CreatedAtUtc", Instant(now))),
                ["name"] = Group(hlc, ("FileName", name), ("OriginalFileName", name)),
                ["file"] = Group(hlc, ("MediaType", type), ("ByteSize", (long)bytes.Length), ("Sha256", sha), ("Width", media.Width is > 0 ? media.Width : null),
                    ("Height", media.Height is > 0 ? media.Height : null), ("DurationMs", null)),
                ["deleted"] = Group(hlc, ("DeletedAtUtc", null)),
            });
            return pad with { Changes = [.. pad.Changes, file] };
        }, ct);
    }

    /// <summary>Uploads the bytes in the blob service's parts and completes the upload; null when the blob is stored and clean.</summary>
    private static async Task<WriteOutcome?> StoreBlobAsync(WebCaller caller, BlobService blobs, string sha, byte[] bytes, CancellationToken ct)
    {
        var started = await blobs.StartAsync(caller.AccountId, caller.DeviceId, caller.AccountId, sha, bytes.Length, ct);
        if (!started.Succeeded) return BlobProblem(started.Failure);

        var status = started.Value!;
        if (status.BlobState is null)
        {
            for (var part = 0; part < status.PartCount; part++)
            {
                if (status.Received.Contains(part)) continue;
                var offset = (long)part * status.PartSize;
                var length = (int)Math.Min(status.PartSize, bytes.Length - offset);
                var failure = await blobs.PutPartAsync(caller.AccountId, caller.AccountId, sha, part, new MemoryStream(bytes, (int)offset, length, writable: false), ct);
                if (failure != BlobFailure.None) return BlobProblem(failure);
            }
        }

        var done = await blobs.CompleteAsync(caller.AccountId, caller.DeviceId, caller.AccountId, sha, null, ct);
        if (!done.Succeeded) return BlobProblem(done.Failure);
        return done.Value!.State == BlobStates.Clean ? null : WriteOutcome.Problem("This file was blocked by the malware check.", 422);
    }

    private static WriteOutcome BlobProblem(BlobFailure failure) => failure switch
    {
        BlobFailure.TooLarge => WriteOutcome.Problem("That file is larger than the service accepts.", 413),
        BlobFailure.Quota => WriteOutcome.Problem("The account has no room for that file.", 413),
        BlobFailure.ScannerUnavailable => WriteOutcome.Problem("The malware check is not available right now. Try again later.", 503),
        BlobFailure.HashMismatch => WriteOutcome.Problem("The file did not arrive intact. Try again.", 422),
        _ => WriteOutcome.Problem("The file could not be stored. Try again.", 400),
    };

    /// <summary>A plain file name: no folders, no control characters, at most 120 characters, with a sensible fallback.</summary>
    private static string FileNameOf(string? name, string type)
    {
        var last = (name ?? "").Replace('\\', '/').Split('/').Last();
        var clean = new string([.. last.Where(c => !char.IsControl(c))]).Trim();
        if (clean.Length > 120) clean = clean[..120];
        if (clean.Length > 0) return clean;
        return type.StartsWith("audio/", StringComparison.Ordinal) ? "voice-note.webm" : "photo.jpg";
    }
}
