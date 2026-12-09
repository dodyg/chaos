using System.Runtime.InteropServices.JavaScript;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Server;
using Chaos.Server.Auth;
using Chaos.Server.Blobs;
using Chaos.Server.Data;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Blobs;

/// <summary>The download body: a response of known length that C# writes to chunk by chunk.</summary>
internal static partial class BlobJs
{
    [JSImport("openFixed", "chaos.stream")] internal static partial int OpenFixed(double length);
    [JSImport("responseOf", "chaos.stream")] internal static partial JSObject ResponseOf(int id, int status, string headersJson);
    [JSImport("writeChunk", "chaos.stream")] internal static partial Task<bool> WriteChunk(int id, byte[] bytes);
    [JSImport("finish", "chaos.stream")] internal static partial Task Finish(int id);
    [JSImport("fail", "chaos.stream")] internal static partial Task Fail(int id);
}

/// <summary>Stands in for the malware scan until one is deployed (D-CF3). A host that has not said it accepts unscanned files refuses uploads, as a down scanner does.</summary>
internal sealed class ConfiguredScanner(bool acceptUnscanned) : IMalwareScanner
{
    public Task<ScanResult> ScanAsync(Stream content, CancellationToken ct) =>
        acceptUnscanned ? Task.FromResult(ScanResult.Ok) : throw new IOException("No malware scanner is configured.");

    public Task CheckAsync(CancellationToken ct) => acceptUnscanned ? Task.CompletedTask : throw new IOException("No malware scanner is configured.");
}

/// <summary>
/// The blob endpoints (CF12), over Core's <c>BlobService</c>: metadata in D1, encrypted bytes in R2 one chunk per object, the master key from a Wrangler secret.
/// The account always comes from the token, so another account's hash is simply "not found".
/// </summary>
internal static class BlobEndpoints
{
    public const string StateHeader = "X-Chaos-Blob-State";

    private static readonly BlobOptions Options = new();
    private static readonly LimitsOptions Limits = new();

    public static BlobService Service(CfEnv env, CfD1Database db) => new(new D1BlobMetaStore(db), new R2BlobStore(env.GetRawBinding("BLOBS")!),
        new ConfiguredScanner(env.TryGetVar("CHAOS_BLOB_SCAN") == "none"), new AesKeyWrapper(Convert.FromBase64String(env.GetSecret("CHAOS_BLOB_MASTER_KEY"))),
        Options, Limits, TimeProvider.System, new NullLog());

    public static CfRouter Map(CfRouter router) => router
        .Any("/v1/blobs/:sha256", ctx => ctx.Request.Method switch
        {
            "HEAD" => ApiEndpoints.Guard(ctx, Head),
            "GET" => ApiEndpoints.Guard(ctx, Download),
            "POST" => ApiEndpoints.Guard(ctx, Start),
            "PUT" => ApiEndpoints.Guard(ctx, PutPart),
            _ => Task.FromResult(CfResponse.Text("", 405)),
        })
        .Post("/v1/blobs/:sha256/complete", ctx => ApiEndpoints.Guard(ctx, Complete));

    private static CfResponse Failure(BlobFailure failure) => failure switch
    {
        BlobFailure.InvalidHash => ProblemResults.Problem(400, "A blob is addressed by the lowercase hex SHA-256 of its bytes.", "invalid-hash"),
        BlobFailure.TooLarge => ProblemResults.Problem(413, "That file is larger than the service accepts.", "too-large"),
        BlobFailure.Quota => ProblemResults.Problem(413, "The account has no room for that file.", "quota"),
        BlobFailure.NoUpload => ProblemResults.Problem(404, "No upload was started for that file.", "no-upload"),
        BlobFailure.BadPart => ProblemResults.Problem(400, "That part is not the size or position the upload expects.", "bad-part"),
        BlobFailure.Incomplete => ProblemResults.Problem(409, "Some parts have not arrived.", "incomplete"),
        BlobFailure.HashMismatch => ProblemResults.Problem(422, "The bytes do not match their SHA-256. Upload the file again.", "hash-mismatch"),
        BlobFailure.ScannerUnavailable => ProblemResults.Problem(503, "The malware check is not available right now. Try again later.", "scanner-unavailable"),
        _ => ProblemResults.Problem(500, "The request failed.", "error"),
    };

    private static string Sha(CfRouteContext ctx) => ctx.GetRequiredParam("sha256");

    private static Guid? StreamOf(CfRouteContext ctx) => Guid.TryParse(ctx.Request.Query.GetValueOrDefault("stream"), out var id) ? id : null;

    private static async Task<BlobRow?> Find(BlobService blobs, ApiEndpoints.Caller caller, Guid? stream, string sha256) =>
        stream is { } streamId ? await blobs.FindReadableInStreamAsync(caller.AccountId, streamId, sha256, default) : await blobs.FindAsync(caller.AccountId, sha256, default);

    private static async Task<CfResponse> Head(CfRouteContext ctx, ApiEndpoints.Caller caller, CfD1Database db)
    {
        if (!BlobService.IsHash(Sha(ctx)))
        {
            return Failure(BlobFailure.InvalidHash);
        }

        return await Find(Service(ctx.Env, db), caller, StreamOf(ctx), Sha(ctx)) is { } blob
            ? CfResponse.Text("", 200).WithHeader(StateHeader, blob.State).WithHeader("Content-Length", blob.ByteSize.ToString())
            : CfResponse.Text("", 404);
    }

    private static async Task<bool> CanUpload(BlobService blobs, ApiEndpoints.Caller caller, CfRouteContext ctx) =>
        StreamOf(ctx) is not { } stream || await blobs.CanUploadToStreamAsync(caller.AccountId, stream, Sha(ctx), ctx.Request.Query.GetValueOrDefault("attachment"), default);

    private static async Task<CfResponse> Start(CfRouteContext ctx, ApiEndpoints.Caller caller, CfD1Database db)
    {
        var blobs = Service(ctx.Env, db);
        if (!await CanUpload(blobs, caller, ctx))
        {
            return CfResponse.Text("", 404);
        }

        StartUploadRequest? body;
        try
        {
            body = JsonSerializer.Deserialize(await ctx.Request.TextAsync(), ServerJsonContext.Default.StartUploadRequest);
        }
        catch (JsonException)
        {
            body = null;
        }

        if (body is null)
        {
            return ProblemResults.Problem(400, "The request body is not valid.");
        }

        var outcome = await blobs.StartAsync(caller.AccountId, caller.DeviceId, StreamOf(ctx) ?? caller.AccountId, Sha(ctx), body.Size, default);
        return outcome.Succeeded
            ? CfResponse.Json(new UploadStatusResponse(outcome.Value!.BlobState, outcome.Value.PartSize, outcome.Value.PartCount, outcome.Value.Received), ServerJsonContext.Default.UploadStatusResponse)
            : Failure(outcome.Failure);
    }

    private static async Task<CfResponse> PutPart(CfRouteContext ctx, ApiEndpoints.Caller caller, CfD1Database db)
    {
        var blobs = Service(ctx.Env, db);
        if (!await CanUpload(blobs, caller, ctx))
        {
            return CfResponse.Text("", 404);
        }

        if (!int.TryParse(ctx.Request.Query.GetValueOrDefault("part"), out var part))
        {
            return Failure(BlobFailure.BadPart);
        }

        if (long.TryParse(ctx.Request.Headers["Content-Length"], out var announced) && announced > Options.PartSize)
        {
            return Failure(BlobFailure.BadPart);
        }

        var failure = await blobs.PutPartAsync(caller.AccountId, StreamOf(ctx) ?? caller.AccountId, Sha(ctx), part, new MemoryStream(await ctx.Request.BytesAsync(), writable: false), default);
        return failure == BlobFailure.None ? CfResponse.Text("", 204) : Failure(failure);
    }

    private static async Task<CfResponse> Complete(CfRouteContext ctx, ApiEndpoints.Caller caller, CfD1Database db)
    {
        var blobs = Service(ctx.Env, db);
        if (!await CanUpload(blobs, caller, ctx))
        {
            return CfResponse.Text("", 404);
        }

        var outcome = await blobs.CompleteAsync(caller.AccountId, caller.DeviceId, StreamOf(ctx) ?? caller.AccountId, Sha(ctx), ctx.Request.Query.GetValueOrDefault("attachment"), default);
        return outcome.Succeeded
            ? CfResponse.Json(new BlobCompleteResponse(outcome.Value!.State, outcome.Value.ByteSize, outcome.Value.Detail), ServerJsonContext.Default.BlobCompleteResponse)
            : Failure(outcome.Failure);
    }

    private static async Task<CfResponse> Download(CfRouteContext ctx, ApiEndpoints.Caller caller, CfD1Database db)
    {
        if (!BlobService.IsHash(Sha(ctx)))
        {
            return Failure(BlobFailure.InvalidHash);
        }

        var blobs = Service(ctx.Env, db);
        if (await Find(blobs, caller, StreamOf(ctx), Sha(ctx)) is not { } blob)
        {
            return CfResponse.Text("", 404);
        }

        if (blob.State != BlobStates.Clean)
        {
            // Never served. The state header lets the client show why.
            return ProblemResults.Problem(409, "This file was blocked by the malware check.", "blocked").WithHeader(StateHeader, blob.State);
        }

        return Serve(ctx.Request.Headers["Range"], blobs, blob, "application/octet-stream", "attachment");
    }

    /// <summary>Streams the decrypted range of a clean blob. A chunk that fails its tag ends the response short of its length, so tampered bytes are never delivered as complete.</summary>
    public static CfResponse Serve(string? rangeHeader, BlobService blobs, BlobRow blob, string contentType, string disposition)
    {
        var range = ByteRanges.Parse(rangeHeader ?? "", blob.ByteSize);
        if (range is { Satisfiable: false })
        {
            return CfResponse.Text("", 416).WithHeader("Content-Range", $"bytes */{blob.ByteSize}");
        }

        var start = range?.Start ?? 0;
        var end = range?.End ?? Math.Max(blob.ByteSize - 1, 0);
        var length = blob.ByteSize == 0 ? 0 : end - start + 1;
        var id = BlobJs.OpenFixed(length);
        var headers = new Dictionary<string, string>
        {
            ["Content-Type"] = contentType,
            ["Accept-Ranges"] = "bytes",
            [StateHeader] = blob.State,
            ["ETag"] = $"\"{blob.Sha256}\"",
            ["X-Content-Type-Options"] = "nosniff",
            ["Content-Disposition"] = disposition,
            ["Cache-Control"] = "private, no-store",
        };
        if (range is not null)
        {
            headers["Content-Range"] = $"bytes {start}-{end}/{blob.ByteSize}";
        }

        _ = Pump(id, blobs, blob, start, end, length);
        return new CfResponse(BlobJs.ResponseOf(id, range is not null ? 206 : 200, Headers(headers)));
    }

    private static string Headers(Dictionary<string, string> headers)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in headers)
            {
                writer.WriteString(name, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static async Task Pump(int id, BlobService blobs, BlobRow blob, long start, long end, long length)
    {
        try
        {
            if (length > 0)
            {
                await using var sink = new ChunkSink(id);
                await blobs.WriteRangeAsync(blob, start, end, sink, default);
            }

            await BlobJs.Finish(id);
        }
        catch (Exception error) when (error is CryptographicException or IOException)
        {
            await BlobJs.Fail(id);
        }
    }

    /// <summary>Sends each write to the client's response and waits for it to be taken.</summary>
    private sealed class ChunkSink(int id) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!await BlobJs.WriteChunk(id, buffer.ToArray()))
            {
                throw new IOException("The client went away.");
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
