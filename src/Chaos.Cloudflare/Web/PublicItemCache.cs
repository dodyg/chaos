using System.Text.Json;
using Chaos.Server.Web;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Web;

/// <summary>
/// A public link is answered from Workers KV, not from the database: the shared item and its secret are kept under the stream, kind and
/// item, and a link is checked against the kept secret. Only a miss reads D1, and only a shared item is kept (an unshared or wrong
/// link is never cached, so it cannot fill KV). Every committed push to a stream drops that stream's entries (<see cref="InvalidateAsync"/>),
/// so editing, locking or stopping sharing shows at once; the expiry is only a backstop. KV is a cache: if it cannot be read, D1 answers.
/// </summary>
internal static class PublicItemCache
{
    private const int KeepSeconds = 60 * 60;

    private static string Prefix(Guid stream) => $"public:{stream:D}:";

    private static string Key(string kind, Guid stream, Guid id) => $"{Prefix(stream)}{kind}:{id:D}";

    public static async Task<WebPublicItem?> GetAsync(CfEnv env, string kind, Guid stream, Guid id, string secret, Func<Task<WebPublicShare?>> load)
    {
        if (kind is not ("page" or "pad")) return null;
        var kv = env.GetKv("FEEDS");
        var key = Key(kind, stream, id);
        var share = await ReadAsync(kv, key);
        if (share is null)
        {
            share = await load();
            if (share is not null) await WriteAsync(kv, key, share);
        }

        return share is not null && share.Matches(secret) ? share.Item : null;
    }

    /// <summary>Forgets what is kept for a stream, because something in it changed.</summary>
    public static async Task InvalidateAsync(CfEnv env, Guid stream)
    {
        try
        {
            var kv = env.GetKv("FEEDS");
            var listed = await kv.ListAsync(Prefix(stream));
            foreach (var name in listed.Keys.Select(entry => entry.Name))
            {
                await kv.DeleteAsync(name);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Console.WriteLine("public cache: invalidation failed: " + error.GetType().Name);
        }
    }

    private static async Task<WebPublicShare?> ReadAsync(CfKvNamespace kv, string key)
    {
        try
        {
            return await kv.GetTextAsync(key) is { Length: > 0 } json ? JsonSerializer.Deserialize(json, WebReadJsonContext.Default.WebPublicShare) : null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task WriteAsync(CfKvNamespace kv, string key, WebPublicShare value)
    {
        try
        {
            await kv.PutAsync(key, JsonSerializer.Serialize(value, WebReadJsonContext.Default.WebPublicShare), new CfKvPutOptions { ExpirationTtl = KeepSeconds });
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A cache that cannot be written is not worth failing the read for.
        }
    }
}
