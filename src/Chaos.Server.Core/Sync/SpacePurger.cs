using Chaos.Server.Blobs;
using Chaos.Server.Ports;

namespace Chaos.Server.Sync;

/// <summary>Hard-deletes streams whose 30-day restore window has ended, then their unreferenced blob objects.</summary>
public sealed class SpacePurger(ISpacePurgeStore store, BlobService? blobs = null)
{
    public async Task<int> PurgeDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var due = (await store.DueSpacesAsync(now, ct)).ToArray();
        if (due.Length == 0)
        {
            return 0;
        }

        // Read before the delete: blob references go with their streams, while objects may be shared.
        var objects = await store.ObjectsOfAsync(due, ct);
        var uploads = await store.UploadsOfAsync(due, ct);
        var count = await store.DeleteStreamsAsync(due, ct);
        if (blobs is not null)
        {
            foreach (var upload in uploads)
            {
                await blobs.DeleteUploadPartsAsync(upload.AccountId, upload.StreamId, upload.Sha256, ct);
            }
        }

        if (blobs is not null && objects.Count > 0)
        {
            await blobs.RemoveUnreferencedRowsAsync(objects, ct);
            await blobs.PurgeUnreferencedObjectsAsync(objects, ct);
        }

        return count;
    }
}
