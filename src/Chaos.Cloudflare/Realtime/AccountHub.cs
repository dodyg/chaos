using System.Text;
using SharpFlare;

namespace Chaos.Cloudflare.Realtime;

/// <summary>
/// How the Worker, the push path and the presence object reach an account's hub (CLOUDFLARE.md 3.5). A Durable Object stub can only carry a
/// URL here, so each call puts what it says in the path: <c>/events/{v1|v2|web}/{account}/{device}</c> opens a stream, and
/// <c>/publish/stream/{id}/{seq}</c>, <c>/publish/membership/{version}</c> and <c>/publish/presence/{base64url}</c> tell the open ones.
/// </summary>
internal static class AccountHub
{
    private static Task<CfResponse> Call(CfEnv env, Guid account, string path) =>
        env.GetDurableObject("HUB").GetByName(account.ToString("D")).FetchAsync("https://hub" + path);

    public static Task<CfResponse> Open(CfEnv env, string mode, Guid account, Guid device) => Call(env, account, $"/events/{mode}/{account:D}/{device:D}");

    public static Task PublishStream(CfEnv env, Guid account, Guid stream, long seq) => Call(env, account, $"/publish/stream/{stream:D}/{seq}");

    public static Task PublishMembership(CfEnv env, Guid account, long version) => Call(env, account, $"/publish/membership/{version}");

    public static Task PublishPresence(CfEnv env, Guid account, string payload) =>
        Call(env, account, "/publish/presence/" + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)).TrimEnd('=').Replace('+', '-').Replace('/', '_'));

    public static string DecodePayload(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Encoding.UTF8.GetString(Convert.FromBase64String(padded + new string('=', (4 - padded.Length % 4) % 4)));
    }
}
