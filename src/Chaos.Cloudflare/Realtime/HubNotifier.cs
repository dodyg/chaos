using Chaos.Cloudflare.Data;
using Chaos.Server.Ports;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Realtime;

/// <summary>
/// Tells every person in a space (or the stream itself, when it has none left) that a stream's head moved, through their account hubs
/// (PLAN3 7.8, as <c>StreamNotifications</c> does in Chaos.Server), and tells an account's hub about a new membership version. A hub that cannot
/// be reached does not fail the change that was already committed: the client's next pull catches up.
/// </summary>
internal sealed class HubNotifier(CfEnv env, CfD1Database db) : IStreamNotifier, IMembershipNotifier
{
    public async Task NotifyAsync(Guid streamId, CancellationToken ct)
    {
        // A committed change may edit, lock or unshare a public page of this stream, so what is kept for its public links is dropped.
        await Web.PublicItemCache.InvalidateAsync(env, streamId);
        try
        {
            var head = await new D1SyncReadStore(db).NextSeqAsync(streamId, ct) - 1;
            var accounts = (await D1Queries.PersonAccountsOfSpaceStatement(db, streamId).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow)
                .Select(row => Guid.Parse(row.Id)).ToList();
            if (accounts.Count == 0)
            {
                accounts.Add(streamId);
            }

            foreach (var account in accounts.Distinct())
            {
                await AccountHub.PublishStream(env, account, streamId, head);
            }
        }
        catch (Exception error)
        {
            Console.WriteLine("hub: stream notification failed: " + error.GetType().Name);
        }
    }

    public async Task NotifyMembershipAsync(Guid accountId, long version, CancellationToken ct)
    {
        try
        {
            await AccountHub.PublishMembership(env, accountId, version);
        }
        catch (Exception error)
        {
            Console.WriteLine("hub: membership notification failed: " + error.GetType().Name);
        }
    }
}
