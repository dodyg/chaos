using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using Chaos.Server.Blobs;
using Chaos.Server.Ports;
using SharpFlare;

namespace Chaos.Cloudflare.Blobs;

/// <summary>The R2 calls <c>stream.mjs</c> makes through the raw binding. A missing object reads as zero bytes, which no stored piece or part ever is.</summary>
internal static partial class R2Js
{
    [JSImport("r2Put", "chaos.stream")] internal static partial Task Put(JSObject bucket, string key, byte[] bytes);
    [JSImport("r2Get", "chaos.stream")] internal static partial Task<byte[]> Get(JSObject bucket, string key);
    [JSImport("r2Keys", "chaos.stream")] internal static partial Task<string> Keys(JSObject bucket, string prefix);
    [JSImport("r2DeleteMany", "chaos.stream")] internal static partial Task DeleteMany(JSObject bucket, string keysJson);
}

/// <summary>
/// <see cref="IBlobStore"/> on an R2 bucket. An encrypted blob (key under <c>blobs/</c>) is kept as one R2 object per encrypted chunk, named
/// <c>{key}/{chunk:D5}</c>, so a request holds one chunk at a time and a range read fetches only the chunks it needs (spike S8). Anything else
/// (an upload part, the health probe) is one object.
/// </summary>
internal sealed class R2BlobStore(JSObject bucket) : IBlobStore
{
    private const int Stride = BlobCrypto.ChunkSize + BlobCrypto.Overhead;

    private static bool Chunked(string key) => key.StartsWith("blobs/", StringComparison.Ordinal);

    private static string Piece(string key, long index) => $"{key}/{index:D5}";

    public async Task PutAsync(string key, Stream content, CancellationToken ct)
    {
        if (!Chunked(key))
        {
            using var all = new MemoryStream();
            await content.CopyToAsync(all, ct);
            await R2Js.Put(bucket, key, all.ToArray());
            return;
        }

        await using var sink = new PieceSink(bucket, key);
        await content.CopyToAsync(sink, ct);
        await sink.FinishAsync();
    }

    public async Task PutFromAsync(string key, Func<Stream, Task> produce, CancellationToken ct)
    {
        await using var sink = new PieceSink(bucket, key);
        await produce(sink);
        await sink.FinishAsync();
    }

    public async Task<bool> ExistsAsync(string key, CancellationToken ct) => (await R2Js.Get(bucket, Chunked(key) ? Piece(key, 0) : key)).Length > 0;

    public async Task<Stream?> OpenReadAsync(string key, long offset, CancellationToken ct)
    {
        if (!Chunked(key))
        {
            var bytes = await R2Js.Get(bucket, key);
            if (bytes.Length == 0)
            {
                return null;
            }

            return new MemoryStream(bytes, (int)offset, bytes.Length - (int)offset, writable: false);
        }

        var first = offset / Stride;
        var firstBytes = await R2Js.Get(bucket, Piece(key, first));
        return firstBytes.Length == 0 ? null : new PieceReadStream(bucket, key, first, firstBytes, (int)(offset % Stride));
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        if (Chunked(key))
        {
            await DeletePrefixAsync(key + "/", ct);
        }
        else
        {
            await R2Js.DeleteMany(bucket, JsonSerializer.Serialize([key], Auth.WorkerJsonContext.Default.StringArray));
        }
    }

    public async Task DeletePrefixAsync(string prefix, CancellationToken ct)
    {
        var keys = await R2Js.Keys(bucket, prefix);
        if (keys.Length > 2)
        {
            await R2Js.DeleteMany(bucket, keys);
        }
    }

    public async Task CheckAsync(CancellationToken ct)
    {
        var key = "health/" + Guid.NewGuid().ToString("N");
        await R2Js.Put(bucket, key, [1]);
        var back = await R2Js.Get(bucket, key);
        await DeleteAsync(key, ct);
        if (back.Length != 1)
        {
            throw new IOException("The blob store did not return what was written.");
        }
    }

    /// <summary>Receives the encrypted bytes and stores every <see cref="Stride"/> of them as one piece. <c>BlobCrypto</c> writes one chunk at a time.</summary>
    private sealed class PieceSink(JSObject bucket, string key) : Stream
    {
        private readonly byte[] _buffer = new byte[Stride];
        private int _filled;
        private long _index;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
        {
            while (!source.IsEmpty)
            {
                var take = Math.Min(Stride - _filled, source.Length);
                source.Span[..take].CopyTo(_buffer.AsSpan(_filled));
                _filled += take;
                source = source[take..];
                if (_filled == Stride)
                {
                    await FlushPieceAsync();
                }
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        private async Task FlushPieceAsync()
        {
            await R2Js.Put(bucket, Piece(key, _index++), _buffer.AsSpan(0, _filled).ToArray());
            _filled = 0;
        }

        public async Task FinishAsync()
        {
            if (_filled > 0)
            {
                await FlushPieceAsync();
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>Reads the pieces of one object in order, fetching the next only when the current one is used up.</summary>
    private sealed class PieceReadStream(JSObject bucket, string key, long index, byte[] current, int position) : Stream
    {
        private byte[] _current = current;
        private int _position = position;
        private long _index = index;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            while (_position >= _current.Length)
            {
                _current = await R2Js.Get(bucket, Piece(key, ++_index));
                _position = 0;
                if (_current.Length == 0)
                {
                    return 0;
                }
            }

            var take = Math.Min(buffer.Length, _current.Length - _position);
            _current.AsSpan(_position, take).CopyTo(buffer.Span);
            _position += take;
            return take;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush()
        {
        }

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
