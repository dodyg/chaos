using Chaos.Server.Data;
using Chaos.Server.Ports;

namespace Chaos.Server.Api;

public enum DeviceRegistrationOutcome { Registered, Updated, WrongDevice, Invalid, OtherAccount, Removed, Busy }

public sealed record DeviceRegistrationResult(DeviceRegistrationOutcome Outcome, DeviceDto? Device);

/// <summary>Registers a device on the account, or refreshes what the account knows about it.</summary>
public sealed class DeviceRegistration(IDeviceStore store, TimeProvider clock)
{
    private const int MaxNameLength = 100;
    private const int MaxShortLength = 40;

    public async Task<DeviceRegistrationResult> RegisterAsync(Guid accountId, Guid tokenDeviceId, RegisterDeviceRequest request, CancellationToken ct)
    {
        // A token is for one device; it cannot register another.
        if (request.DeviceId != tokenDeviceId)
        {
            return new(DeviceRegistrationOutcome.WrongDevice, null);
        }

        var name = request.Name?.Trim() ?? string.Empty;
        var platform = request.Platform?.Trim() ?? string.Empty;
        var version = request.ClientVersion?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaxNameLength || platform.Length is 0 or > MaxShortLength || version.Length is 0 or > MaxShortLength || request.ClientSchema < 0)
        {
            return new(DeviceRegistrationOutcome.Invalid, null);
        }

        var now = clock.GetUtcNow();
        var device = await store.FindAsync(request.DeviceId, ct);
        if (device is null)
        {
            device = new Device { Id = request.DeviceId, AccountId = accountId, Name = name, Platform = platform, ClientVersion = version, ClientSchema = request.ClientSchema, CreatedAt = now, LastSeenAt = now };
            var audit = new AuditEvent { AccountId = accountId, Kind = AuditKinds.DeviceAdded, At = now, DeviceId = device.Id };
            // Two first calls from one device may race; the other one registered it.
            return await store.AddAsync(device, audit, ct)
                ? new(DeviceRegistrationOutcome.Registered, ToDto(device))
                : new(DeviceRegistrationOutcome.Busy, null);
        }

        if (device.AccountId != accountId)
        {
            return new(DeviceRegistrationOutcome.OtherAccount, null);
        }

        if (device.RevokedAt is not null)
        {
            return new(DeviceRegistrationOutcome.Removed, null);
        }

        await store.UpdateAsync(device.Id, name, platform, version, request.ClientSchema, now, ct);
        device.Name = name;
        device.Platform = platform;
        device.ClientVersion = version;
        device.ClientSchema = request.ClientSchema;
        device.LastSeenAt = now;
        return new(DeviceRegistrationOutcome.Updated, ToDto(device));
    }

    private static DeviceDto ToDto(Device device) =>
        new(device.Id, device.Name, device.Platform, device.ClientVersion, device.CreatedAt, device.LastSeenAt, true);
}
