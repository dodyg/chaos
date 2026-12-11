using Chaos.Application.Abstractions;
using Chaos.Infrastructure.Sqlite;

namespace Chaos.Infrastructure.Sync;

/// <summary>
/// Builds the public link of a shared page or note: the service's web app, then the stream the item syncs in (the account for the
/// Personal space, the space itself otherwise), the item and its secret. The same path the service's public route reads.
/// </summary>
public sealed class PublicLinks(SqliteApplicationStore store, IServiceAddressSettings address) : IPublicLinks
{
    public async Task<string?> LinkAsync(string kind, string spaceId, string id, string token, CancellationToken ct)
    {
        if (address.Get().Address is not { Length: > 0 } baseAddress) return null;
        var stream = await store.QueryAsync((session, _) =>
        {
            var connection = session.Connection();
            using var find = connection.CreateCommand();
            find.CommandText = "SELECT StreamId FROM SyncStreams WHERE Kind = 'space' AND SpaceId = $space COLLATE NOCASE LIMIT 1;";
            find.Parameters.AddWithValue("$space", spaceId);
            var space = find.ExecuteScalar() as string;
            return Task.FromResult(space ?? SyncSql.Text(connection, "SELECT AccountId FROM SyncState WHERE Id = 1 AND Enabled = 1;"));
        }, ct);
        return stream is null ? null : $"{baseAddress.TrimEnd('/')}/app/#share/{kind}/{stream.ToLowerInvariant()}/{id.ToLowerInvariant()}/{token}";
    }
}
