using Chaos.Server.Data;
using Chaos.Sync;

namespace Chaos.Server.Blobs;

// Wire types moved from Chaos.Server (CLOUDFLARE.md CF3). Serialized by ServerJsonContext.

public sealed record StartUploadRequest(long Size);
/// <summary>The answer to starting or resuming an upload: the part layout and the parts already held, or the finished blob's state.</summary>
public sealed record UploadStatus(string? BlobState, int PartSize, int PartCount, IReadOnlyList<int> Received);

public sealed record UploadStatusResponse(string? State, int PartSize, int PartCount, IReadOnlyList<int> Received);

public sealed record BlobCompleteResponse(string State, long Size, string? Detail);
