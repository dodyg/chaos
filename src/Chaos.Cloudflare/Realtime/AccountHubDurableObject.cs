using System.Globalization;
using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Cloudflare.Sync;
using Chaos.Cloudflare.Web;
using Chaos.Server.Sync;
using SharpFlare;

namespace Chaos.Cloudflare.Realtime;

/// <summary>
/// One instance per account, named by the account ID: it holds the account's open event streams (<c>/v1/sync/events</c>, <c>/v2/sync/events</c>,
/// <c>/v1/web/events</c>) and writes to them when a stream's head moves, the membership changes or presence changes. The lines are the ones
/// <c>SyncEvents</c> and <c>WebEvents</c> in Chaos.Server write. Only the Worker reaches it, after it has authenticated the caller.
/// </summary>
[DurableObject("AccountHubDO")]
public sealed class AccountHubDurableObject : DurableObjectBase
{
    private enum Mode { V1, V2, Web }

    private sealed class Connection(int id, Mode mode, Guid account, Guid device)
    {
        public Guid Account { get; } = account;

        public int Id { get; } = id;

        public Mode Mode { get; } = mode;

        public Guid Device { get; } = device;

        /// <summary>The highest account sequence v1 has sent, and the web tick.</summary>
        public long Sent { get; set; } = -1;
    }

    private readonly List<Connection> _connections = [];

    public override async Task<CfResponse> FetchAsync(CfRequest request)
    {
        var parts = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        try
        {
            return parts switch
            {
                ["events", var mode, var account, var device] => await OpenAsync(mode, Guid.Parse(account), Guid.Parse(device)),
                ["publish", "stream", var stream, var seq] => Publish(Guid.Parse(stream), long.Parse(seq, CultureInfo.InvariantCulture)),
                ["publish", "membership", var version] => PublishMembership(long.Parse(version, CultureInfo.InvariantCulture)),
                ["publish", "presence", var payload] => PublishPresence(AccountHub.DecodePayload(payload)),
                _ => CfResponse.Text("", 404),
            };
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        {
            return CfResponse.Text("", 400);
        }
    }

    private async Task<CfResponse> OpenAsync(string modeText, Guid account, Guid device)
    {
        var mode = modeText switch { "v1" => Mode.V1, "v2" => Mode.V2, _ => Mode.Web };
        var response = StreamJs.StartEvents(out var id);
        var connection = new Connection(id, mode, account, device);
        // Registered before the heads are read, so a change between the read and the first write is not lost.
        _connections.Add(connection);
        var db = Env.GetD1("DB");
        switch (mode)
        {
            case Mode.V1:
                connection.Sent = await new D1SyncReadStore(db).NextSeqAsync(account, default) - 1;
                StreamJs.Write(id, $"data: {{\"seq\":{Number(connection.Sent)}}}\n\n");
                break;
            case Mode.V2:
                var membership = await WebReadEndpoints.Memberships.GetAsync(new D1WebReadStore(db), account, default);
                var ids = membership.Roles.Keys.Append(account).Distinct().Select(i => i.ToString("D")).ToArray();
                var rows = (await D1Queries.StreamsInStatement(db, JsonSerializer.Serialize(ids, WorkerJsonContext.Default.StringArray)).AllAsync())
                    .DeserializeResults(D1JsonContext.Default.SyncStreamD1);
                foreach (var row in rows)
                {
                    StreamJs.Write(id, $"data: {{\"stream\":\"{Guid.Parse(row.Id):D}\",\"seq\":{Number(row.NextSeq - 1)}}}\n\n");
                }

                StreamJs.Write(id, $"data: {{\"membership\":{Number(membership.Version)}}}\n\n");
                break;
            default:
                connection.Sent = 0;
                StreamJs.Write(id, "data: 0\n\n");
                break;
        }

        await State.Storage.SetAlarmAfterAsync(SyncPushEndpoints.EventKeepAlive);
        return response;
    }

    private CfResponse Publish(Guid stream, long seq)
    {
        Each(connection =>
        {
            switch (connection.Mode)
            {
                case Mode.V1 when stream == connection.Account:
                    // v1 follows the account's own stream and never goes back.
                    if (seq > connection.Sent)
                    {
                        connection.Sent = seq;
                        return $"data: {{\"seq\":{Number(seq)}}}\n\n";
                    }

                    return null;
                case Mode.V2:
                    return $"data: {{\"stream\":\"{stream:D}\",\"seq\":{Number(seq)}}}\n\n";
                case Mode.Web:
                    return Tick(connection);
                default:
                    return null;
            }
        });
        return CfResponse.Text("", 204);
    }

    private CfResponse PublishMembership(long version)
    {
        Each(connection => connection.Mode switch
        {
            Mode.V2 => $"data: {{\"membership\":{Number(version)}}}\n\n",
            Mode.Web => Tick(connection),
            _ => null,
        });
        return CfResponse.Text("", 204);
    }

    private CfResponse PublishPresence(string payload)
    {
        Each(connection => connection.Mode == Mode.V2 ? $"data: {payload}\n\n" : null);
        return CfResponse.Text("", 204);
    }

    public override async Task AlarmAsync()
    {
        var db = Env.GetD1("DB");
        foreach (var connection in _connections.ToArray())
        {
            if (connection.Mode == Mode.Web)
            {
                // The PWA's stream ends when its session is revoked or the account is deleted, so it is rechecked on every beat.
                var active = (await D1Queries.WebDeviceActiveStatement(db, connection.Device, connection.Account, Chaos.Server.Web.WebClient.Platform).AllAsync())
                    .DeserializeResults(D1JsonContext.Default.FlagRow) is [{ Value: not 0 }];
                if (!active)
                {
                    StreamJs.Close(connection.Id);
                    _connections.Remove(connection);
                    continue;
                }

                if (!StreamJs.Write(connection.Id, "event: heartbeat\ndata: \n\n"))
                {
                    _connections.Remove(connection);
                }
            }
            else if (!StreamJs.Write(connection.Id, ": keep-alive\n\n"))
            {
                _connections.Remove(connection);
            }
        }

        if (_connections.Count > 0)
        {
            await State.Storage.SetAlarmAfterAsync(SyncPushEndpoints.EventKeepAlive);
        }
    }

    private void Each(Func<Connection, string?> line)
    {
        for (var i = _connections.Count - 1; i >= 0; i--)
        {
            var connection = _connections[i];
            if (line(connection) is { } text && !StreamJs.Write(connection.Id, text))
            {
                _connections.RemoveAt(i);
            }
        }
    }

    private static string Tick(Connection connection) => $"data: {Number(++connection.Sent)}\n\n";

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
}
