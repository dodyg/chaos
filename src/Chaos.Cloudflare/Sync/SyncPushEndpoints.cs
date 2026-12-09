using System.Text;
using System.Text.Json;
using Chaos.Cloudflare.Auth;
using Chaos.Cloudflare.Data;
using Chaos.Cloudflare.Web;
using Chaos.Server;
using Chaos.Server.Sync;
using Chaos.Sync;
using SharpFlare;

namespace Chaos.Cloudflare.Sync;

/// <summary><c>POST /v1/sync/push</c> and <c>POST /v2/sync/push</c>, over Core's <c>SyncPushEngine</c> and the D1 push store.</summary>
internal static class SyncPushEndpoints
{
    internal static readonly SyncKindCatalog Kinds = new();
    internal static readonly SyncOptions Options = new();

    /// <summary>How often an open event stream gets a keep-alive line (<c>Sync:EventKeepAlive</c>).</summary>
    internal static TimeSpan EventKeepAlive => Options.EventKeepAlive;

    public static CfRouter Map(CfRouter router) => router
        .Post("/v1/sync/push", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => SyncReadEndpoints.Identified(c, caller, SyncProtocol.Version1, who => Push(c, who, SyncProtocol.Version1))))
        .Post("/v2/sync/push", ctx => ApiEndpoints.Guard(ctx, (c, caller, db) => SyncReadEndpoints.Identified(c, caller, SyncProtocol.Version2, who => Push(c, who, SyncProtocol.Version2))));

    public static IReadOnlyList<IncomingChange> ParsePush(string body)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("changes", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("The push has no list of changes.");
        }

        var changes = new List<IncomingChange>();
        foreach (var element in array.EnumerateArray())
        {
            var id = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("changeId", out var idElement) && idElement.ValueKind == JsonValueKind.String
                ? idElement.GetString() ?? string.Empty : string.Empty;
            try
            {
                changes.Add(new IncomingChange(id, SyncJson.ParseChange(element), null));
            }
            catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException)
            {
                changes.Add(new IncomingChange(id, null, SyncRejection.Invalid));
            }
        }

        return changes;
    }

    /// <summary>
    /// Hands the push to the account stream's Durable Object, which runs one push at a time. D1 has no row locks (CLOUDFLARE.md 3.4),
    /// so without that order the pushes of one stream would keep colliding on the seq guard. The Durable Object takes the original
    /// request (the stub cannot carry anything else), so it authenticates it again.
    /// </summary>
    private static async Task<CfResponse> Push(CfRouteContext ctx, SyncReadEndpoints.SyncCaller who, int protocolVersion)
    {
        // The stub's response has immutable headers, and the Worker adds its own on the way out, so the answer is copied.
        var inner = await ctx.Env.GetDurableObject("PUSH").GetByName(who.AccountId.ToString("D")).FetchAsync(ctx.Request);
        var copy = CfResponse.Text(await inner.TextAsync(), inner.Status);
        return inner.Headers["content-type"] is { } type ? copy.WithHeader("content-type", type) : copy;
    }

    /// <summary>Inside the Durable Object: authenticate, then run the push.</summary>
    public static async Task<CfResponse> RunInDurableObjectAsync(CfRequest request, CfEnv env)
    {
        var protocolVersion = request.Path.StartsWith("/v2/", StringComparison.Ordinal) ? SyncProtocol.Version2 : SyncProtocol.Version1;
        var (caller, refusal) = await ApiEndpoints.AuthorizeAsync(request, env);
        if (caller is null)
        {
            return refusal!;
        }

        if (SyncReadEndpoints.Identify(request, caller, protocolVersion, out var who) is { } identify)
        {
            return identify;
        }

        var body = await request.TextAsync();
        return Encoding.UTF8.GetByteCount(body) > SyncProtocol.MaxPushBytes
            ? ProblemResults.Problem(413, "A push may be at most 4 MiB.", "too-large")
            : await Execute(env, who, protocolVersion, body);
    }

    /// <summary>The push itself: parse, merge through the engine, answer. Runs inside the Durable Object.</summary>
    public static async Task<CfResponse> Execute(CfEnv env, SyncReadEndpoints.SyncCaller who, int protocolVersion, string body)
    {
        var db = env.GetD1("DB");
        IReadOnlyList<IncomingChange> changes;
        try
        {
            changes = ParsePush(body);
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            return ProblemResults.Problem(400, "The push is not a list of changes.", "invalid");
        }

        if (changes.Count > SyncProtocol.MaxPushChanges)
        {
            return ProblemResults.Problem(413, $"A push may carry at most {SyncProtocol.MaxPushChanges} changes.", "too-many");
        }

        var engine = new SyncPushEngine(new D1SyncPushStore(db), new Realtime.HubNotifier(env, db), TimeProvider.System, Options, Kinds, WebReadEndpoints.Memberships);
        (PushOutcome? Outcome, string? Refusal) result;
        try
        {
            result = await engine.PushCoreAsync(who.AccountId, who.DeviceId, who.Schema, protocolVersion, null, (_, _) => Task.FromResult(new PreparedPush(changes)), default);
        }
        catch (PushBusyException)
        {
            return ProblemResults.Problem(503, "The stream is busy. Try again.", "busy");
        }

        if (result.Outcome is not { } outcome)
        {
            return ProblemResults.Problem(401, "This account was deleted.", ConnectEndpoints.AccountDeletedCode);
        }

        return protocolVersion == SyncProtocol.Version1
            ? CfResponse.Json(new PushResponseV1(outcome.Accepted, outcome.Rejected, outcome.ServerHlc), ServerJsonContext.Default.PushResponseV1)
            : CfResponse.Json(new PushResponseV2([.. outcome.Accepted.Select(id => new PushAcceptedV2(id, outcome.Streams!.GetValueOrDefault(id)))], outcome.Rejected, outcome.ServerHlc),
                ServerJsonContext.Default.PushResponseV2);
    }
}
