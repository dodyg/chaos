using System.Text;
using Chaos.Cloudflare.Data;
using Chaos.Server.Ports;
using Chaos.Server.Sync;
using SharpFlare;

namespace Chaos.Cloudflare.Realtime;

/// <summary>
/// The one place who-has-what-open lives (PLAN3 9.9): Core's <c>PresenceService</c> in this object's memory, never stored. A report lasts 45 seconds and
/// the object sweeps every 5 seconds while any room exists. The calls are <c>/report/{account}/{space}/{kind}/{state}/{entity}</c> and
/// <c>/leave/{account}/{space}/{kind}/{entity}</c>, with the entity ID in base64url because it is free text.
/// </summary>
[DurableObject("PresenceDO")]
public sealed class PresenceDurableObject : DurableObjectBase
{
    private static readonly TimeSpan SweepEvery = TimeSpan.FromSeconds(5);

    private readonly Publisher _publisher = new();
    private PresenceService? _presence;

    private PresenceService Presence => _presence ??= new PresenceService(TimeProvider.System, _publisher);

    public override async Task<CfResponse> FetchAsync(CfRequest request)
    {
        var parts = request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        _publisher.Env = Env;
        switch (parts)
        {
            case ["report", var account, var space, var kind, var state, var entity]:
            {
                var spaceId = Guid.Parse(space);
                Presence.Report(new PresenceKey(spaceId, kind, AccountHub.DecodePayload(entity)), Guid.Parse(account), state, await Audience(spaceId));
                break;
            }
            case ["leave", var account, var space, var kind, var entity]:
            {
                var spaceId = Guid.Parse(space);
                Presence.Leave(new PresenceKey(spaceId, kind, AccountHub.DecodePayload(entity)), Guid.Parse(account), await Audience(spaceId));
                break;
            }
            default:
                return CfResponse.Text("", 404);
        }

        await _publisher.FlushAsync();
        if (Presence.HasRooms)
        {
            await State.Storage.SetAlarmAfterAsync(SweepEvery);
        }

        return CfResponse.Text("", 204);
    }

    public override async Task AlarmAsync()
    {
        _publisher.Env = Env;
        Presence.Sweep();
        await _publisher.FlushAsync();
        if (Presence.HasRooms)
        {
            await State.Storage.SetAlarmAfterAsync(SweepEvery);
        }
    }

    private async Task<IReadOnlyList<Guid>> Audience(Guid space)
    {
        var rows = (await D1Queries.PersonAccountsOfSpaceStatement(Env.GetD1("DB"), space).AllAsync()).DeserializeResults(D1JsonContext.Default.IdRow);
        return [.. rows.Select(row => Guid.Parse(row.Id))];
    }

    public static Task Report(CfEnv env, Guid account, Guid space, string kind, string state, string entity) =>
        Call(env, $"/report/{account:D}/{space:D}/{kind}/{state}/{Encode(entity)}");

    public static Task Leave(CfEnv env, Guid account, Guid space, string kind, string entity) =>
        Call(env, $"/leave/{account:D}/{space:D}/{kind}/{Encode(entity)}");

    private static Task Call(CfEnv env, string path) => env.GetDurableObject("PRESENCE").GetByName("all").FetchAsync("https://presence" + path);

    private static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The service publishes synchronously; the lines are sent to the hubs once the call is done.</summary>
    private sealed class Publisher : IPresencePublisher
    {
        private readonly List<(Guid Account, string Payload)> _pending = [];

        public CfEnv? Env { get; set; }

        public void PublishPresence(Guid accountId, string payload) => _pending.Add((accountId, payload));

        public async Task FlushAsync()
        {
            var batch = _pending.ToArray();
            _pending.Clear();
            foreach (var (account, payload) in batch)
            {
                try
                {
                    await AccountHub.PublishPresence(Env!, account, payload);
                }
                catch (Exception error)
                {
                    Console.WriteLine("presence: publish failed: " + error.GetType().Name);
                }
            }
        }
    }
}
