using SharpFlare;

namespace Chaos.Cloudflare.Sync;

/// <summary>
/// One instance per account, named by the account ID. It runs the account's pushes one at a time (CLOUDFLARE.md 3.4): a Durable
/// Object does not serialize requests across an <c>await</c> on D1, so the whole push is inside a semaphore (spike S7.2).
/// </summary>
[DurableObject("PushDO")]
public sealed class PushDurableObject : DurableObjectBase
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public override async Task<CfResponse> FetchAsync(CfRequest request)
    {
        await _gate.WaitAsync();
        try
        {
            return await SyncPushEndpoints.RunInDurableObjectAsync(request, Env);
        }
        finally
        {
            _gate.Release();
        }
    }
}
