using Chaos.Server.Data;
using Chaos.Server.Ports;
using Chaos.Sync;

namespace Chaos.Server.Sync;

/// <summary>Attachment custody rules shared by the push path, space moves and blob completion.</summary>
internal static class AttachmentBinding
{
    public static bool IsHash(string? value) => value is { Length: 64 } && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>
    /// Records that <paramref name="custodian"/>'s blob holds the bytes of an attachment in a space stream, because that
    /// account wrote its current <c>file</c> group. The account stream needs no binding: only the account's own devices write it.
    /// </summary>
    public static async Task BindAsync(IAttachmentStore db, Guid streamId, string attachmentId, SyncGroupState file,
        Guid custodian, CancellationToken ct)
    {
        var binding = await db.FindBindingAsync(streamId, attachmentId, ct);
        var sha = file.Values.Values.GetValueOrDefault("Sha256") as string;
        if (sha is null || !IsHash(sha))
        {
            if (binding is not null)
            {
                db.RemoveBinding(binding);
            }

            return;
        }

        if (binding is null)
        {
            db.AddBinding(new AttachmentBlobBinding { StreamId = streamId, AttachmentId = attachmentId, Sha256 = sha, CustodianAccountId = custodian });
        }
        else
        {
            binding.Sha256 = sha;
            binding.CustodianAccountId = custodian;
        }

        await CopyBlobReferenceAsync(db, custodian, streamId, sha, ct);
    }

    public static async Task CopyBlobReferenceAsync(IAttachmentStore db, Guid sourceStream, Guid targetStream, string sha, CancellationToken ct)
    {
        if (sourceStream == targetStream || await db.FindBlobAsync(targetStream, sha, ct) is not null) return;
        var source = await db.FindBlobAsync(sourceStream, sha, ct);
        if (source is null) return;
        db.AddBlob(new BlobRow
        {
            StreamId = targetStream, AccountId = source.AccountId, ObjectId = source.ObjectId, Sha256 = source.Sha256,
            ByteSize = source.ByteSize, State = source.State, Detail = source.Detail, StorageKey = source.StorageKey,
            WrappedKey = source.WrappedKey, CreatedAt = source.CreatedAt,
        });
    }
}

/// <summary>The hourly counters of an agent (E8), applied to its row.</summary>
internal static class AgentRateLimit
{
    /// <summary>Counts one claim (or one added task) against the agent's hourly limit; false when the limit is reached.</summary>
    public static bool CountUse(AgentRow agent, DateTimeOffset now, bool adds)
    {
        var (counters, allowed, _) = new AgentCounters(agent.RateWindowStart, agent.AddsInWindow, agent.ClaimsInWindow).Use(now, adds);
        if (allowed)
        {
            agent.RateWindowStart = counters.WindowStart;
            agent.AddsInWindow = counters.Adds;
            agent.ClaimsInWindow = counters.Claims;
        }

        return allowed
;
    }
}
