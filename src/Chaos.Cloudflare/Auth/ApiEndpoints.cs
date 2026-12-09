using System.Text.Json;
using Chaos.Cloudflare.Data;
using Chaos.Server;
using Chaos.Server.Api;
using Chaos.Server.Auth;
using Chaos.Server.Data;
using Chaos.Server.Sync;
using SharpFlare;
using SharpFlare.Bindings;

namespace Chaos.Cloudflare.Auth;

/// <summary>
/// The <c>/v1</c> route group: bearer authentication, then <c>ActiveDeviceFilter</c> (a deleted account or revoked device is a 401
/// problem that says why, and the device's last use is noted), then the handler.
/// </summary>
internal static class ApiEndpoints
{
    public sealed record Caller(Guid AccountId, Guid DeviceId, DateTimeOffset? SignedAt = null);

    private static readonly TimeProvider Clock = TimeProvider.System;

    public static CfRouter Map(CfRouter router) => router
        .Post("/v1/devices", ctx => Guard(ctx, RegisterDevice))
        .Delete("/v1/devices/:id", ctx => Guard(ctx, RevokeDevice))
        .Get("/v1/account", ctx => Guard(ctx, GetAccount))
        .Delete("/v1/account", ctx => Guard(ctx, DeleteAccount))
        .Post("/v1/account/bind", ctx => Guard(ctx, BindAccount));

    /// <summary>The group filters, in the order of <c>MapServiceEndpoints</c>.</summary>
    public static async Task<CfResponse> Guard(CfRouteContext ctx, Func<CfRouteContext, Caller, CfD1Database, Task<CfResponse>> handler)
    {
        var (caller, refusal) = await AuthorizeAsync(ctx.Request, ctx.Env);
        return caller is null ? refusal! : await handler(ctx, caller, ctx.Env.GetD1("DB"));
    }

    /// <summary>Bearer authentication, then <c>ActiveDeviceFilter</c> (a deleted account or revoked device is a 401 problem that says why, and the device's last use is noted).</summary>
    public static async Task<(Caller? Caller, CfResponse? Refusal)> AuthorizeAsync(CfRequest request, CfEnv env)
    {
        var (principal, refusal) = await Bearer.RequireAsync(request, env);
        if (principal is null)
        {
            return (null, refusal);
        }

        if (principal.DeviceId is not { } deviceId)
        {
            return (null, CfResponse.Text("", 401));
        }

        var db = env.GetD1("DB");
        var accountId = principal.AccountId;
        if (await new D1AccountStore(db).FindLiveAsync(accountId, default) is null)
        {
            return (null, ProblemResults.Problem(401, "This account was deleted.", ConnectEndpoints.AccountDeletedCode));
        }

        if (await ConnectEndpoints.DeviceRefusedAsync(db, accountId, deviceId))
        {
            return (null, ProblemResults.Problem(401, "This device was removed from the account.", ConnectEndpoints.DeviceRevokedCode));
        }

        var now = Clock.GetUtcNow();
        await D1Queries.TouchDeviceStatement(db, D1Convert.Ms(now), deviceId, D1Convert.Ms(now)).RunAsync();
        return (new Caller(accountId, deviceId, principal.SignedAt), null);
    }

    private static async Task<T?> Body<T>(CfRouteContext ctx, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(await ctx.Request.TextAsync(), type);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<CfResponse> RegisterDevice(CfRouteContext ctx, Caller caller, CfD1Database db)
    {
        if (await Body(ctx, ServerJsonContext.Default.RegisterDeviceRequest) is not { } request)
        {
            return ProblemResults.Problem(400, "The request body is not valid.");
        }

        var result = await new DeviceRegistration(new D1DeviceStore(db), Clock).RegisterAsync(caller.AccountId, caller.DeviceId, request, default);
        return result.Outcome switch
        {
            DeviceRegistrationOutcome.Registered => CfResponse.Json(result.Device!, ServerJsonContext.Default.DeviceDto, 201).WithHeader("location", $"/v1/devices/{result.Device!.Id}"),
            DeviceRegistrationOutcome.Updated => CfResponse.Json(result.Device!, ServerJsonContext.Default.DeviceDto),
            DeviceRegistrationOutcome.WrongDevice => ProblemResults.Problem(403, "The device ID does not match the one this sign-in was made for.", "device-mismatch"),
            DeviceRegistrationOutcome.Invalid => ProblemResults.Problem(400, "The device name, platform and version are required and must be short.", "invalid-device"),
            DeviceRegistrationOutcome.OtherAccount => ProblemResults.Problem(409, "This device is registered to another account.", "device-registered-elsewhere"),
            DeviceRegistrationOutcome.Removed => ProblemResults.Problem(403, "This device was removed from the account.", "device-removed"),
            _ => ProblemResults.Problem(409, "The device is already being registered. Try again.", "device-busy"),
        };
    }

    private static async Task<CfResponse> RevokeDevice(CfRouteContext ctx, Caller caller, CfD1Database db)
    {
        if (!Guid.TryParse(ctx.GetRequiredParam("id"), out var id))
        {
            return CfResponse.Text("", 404);
        }

        var now = Clock.GetUtcNow();
        if ((await D1Queries.RevokeDeviceStatement(db, D1Convert.Ms(now), id, caller.AccountId).RunAsync()).Meta.Changes > 0)
        {
            await D1Queries.InsertAuditEventStatement(db, new AuditEvent { AccountId = caller.AccountId, Kind = AuditKinds.DeviceRevoked, At = now, DeviceId = id }).RunAsync();
            return CfResponse.Text("", 204);
        }

        // Another account's device looks the same as one that never existed.
        return await new D1DeviceStore(db).FindAsync(id, default) is { } device && device.AccountId == caller.AccountId ? CfResponse.Text("", 204) : CfResponse.Text("", 404);
    }

    private static readonly TimeSpan FreshSignInWindow = TimeSpan.FromMinutes(10);

    /// <summary>Deletes the account and what the service holds for it (PLAN2 8.6): a sign-in of the last ten minutes and the typed phrase.</summary>
    private static async Task<CfResponse> DeleteAccount(CfRouteContext ctx, Caller caller, CfD1Database db)
    {
        var now = Clock.GetUtcNow();
        if (caller.SignedAt is not { } signedAt || now - signedAt > FreshSignInWindow)
        {
            return ProblemResults.Problem(403, "Sign in again to confirm deleting your account.", "fresh-sign-in-required");
        }

        string? confirmation = null;
        try
        {
            using var document = JsonDocument.Parse(await ctx.Request.TextAsync());
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("confirmation", out var value) && value.ValueKind == JsonValueKind.String)
            {
                confirmation = value.GetString();
            }
        }
        catch (JsonException)
        {
        }

        if (!string.Equals(confirmation?.Trim(), "DELETE", StringComparison.Ordinal))
        {
            return ProblemResults.Problem(400, "Type DELETE to confirm.", "confirmation-required");
        }

        var unit = new D1SpaceUnit(db);
        var notifier = new Realtime.HubNotifier(ctx.Env, db);
        var changes = new ServerChangeWriter(unit, Clock, Sync.SyncPushEndpoints.Kinds);
        var deletion = new AccountDeletion(new D1AccountDeletionStore(db, unit), Blobs.BlobEndpoints.Service(ctx.Env, db), Clock, changes, new HubPublisher(ctx.Env),
            Sync.AgentEndpoints.Service(ctx.Env, db, unit, changes, notifier));
        var result = await deletion.DeleteAsync(caller.AccountId, caller.DeviceId, default);
        if (!result.Deleted && result.TransferFirst.Count > 0)
        {
            return ProblemResults.Problem(409, "Transfer ownership of these spaces first: " + string.Join(", ", result.TransferFirst), "transfer-ownership-first");
        }

        return result.Deleted ? CfResponse.Text("", 204) : CfResponse.Text("", 401);
    }

    private static async Task<CfResponse> GetAccount(CfRouteContext ctx, Caller caller, CfD1Database db)
    {
        if (await new D1AccountStore(db).FindLiveAsync(caller.AccountId, default) is not { } account)
        {
            return CfResponse.Text("", 401);
        }

        var devices = (await D1Queries.ActiveDevicesOfAccountStatement(db, caller.AccountId).AllAsync()).DeserializeResults(D1JsonContext.Default.DeviceD1)
            .Select(row => D1DeviceStore.ToDevice(row))
            .Select(d => new DeviceDto(d.Id, d.Name, d.Platform, d.ClientVersion, d.CreatedAt, d.LastSeenAt, d.Id == caller.DeviceId)).ToList();
        var canonical = account is { ProfileId: { } p, PersonalSpaceId: { } sp, InboxId: { } ib } ? new CanonicalIds(p, sp, ib) : null;
        var rows = (await D1Queries.CountLiveEntitiesByKindStatement(db, caller.AccountId).AllAsync()).DeserializeResults(D1JsonContext.Default.KindCountRow);
        long Of(string kind) => rows.FirstOrDefault(r => r.Kind == kind)?.Count ?? 0;
        var dto = new AccountDto(account.Id, account.PrimaryEmail, account.DisplayName, account.StorageBytes, new LimitsOptions().AccountQuotaBytes, devices, canonical,
            new AccountCounts(Of("task"), Of("container"), Of("tag"), Of("page")));
        return CfResponse.Json(dto, ServerJsonContext.Default.AccountDto);
    }

    private static async Task<CfResponse> BindAccount(CfRouteContext ctx, Caller caller, CfD1Database db)
    {
        if (await Body(ctx, ServerJsonContext.Default.BindAccountRequest) is not { } request)
        {
            return ProblemResults.Problem(400, "The request body is not valid.");
        }

        if (request.ProfileId == Guid.Empty || request.PersonalSpaceId == Guid.Empty || request.InboxId == Guid.Empty
            || new[] { request.ProfileId, request.PersonalSpaceId, request.InboxId }.Distinct().Count() != 3)
        {
            return ProblemResults.Problem(400, "The profile, Personal space and Inbox IDs are required and must differ.", "invalid-ids");
        }

        // One conditional UPDATE decides who binds, so two devices racing cannot both win.
        var bound = false;
        try
        {
            bound = (await D1Queries.BindAccountIdsStatement(db, request.ProfileId, request.PersonalSpaceId, request.InboxId, caller.AccountId).RunAsync()).Meta.Changes == 1;
        }
        catch (Exception)
        {
            return ProblemResults.Problem(409, "Those account IDs are already bound to another account.", "profile-in-use");
        }

        var account = await new D1AccountStore(db).FindLiveAsync(caller.AccountId, default);
        if (account is not { ProfileId: { } profile, PersonalSpaceId: { } space, InboxId: { } inbox })
        {
            return ProblemResults.Problem(409, "Those account IDs are already bound to another account.", "profile-in-use");
        }

        return CfResponse.Json(new BindAccountResponse(bound, new CanonicalIds(profile, space, inbox)), ServerJsonContext.Default.BindAccountResponse);
    }
}
