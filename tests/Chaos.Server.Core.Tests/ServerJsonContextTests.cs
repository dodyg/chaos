using System.Text.Json;
using Chaos.Server.Web;

namespace Chaos.Server.Core.Tests;

public class ServerJsonContextTests
{
    [Test]
    public async Task Every_wire_record_in_Core_has_metadata_in_the_context()
    {
        // Service results that never cross the wire are excluded by name.
        var wire = typeof(WebTask).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsPublic: true } && t.Namespace is "Chaos.Server.Api" or "Chaos.Server.Blobs" or "Chaos.Server.Sync" or "Chaos.Server.Web"
                && t.GetProperty("EqualityContract", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) is not null
                && !t.IsGenericTypeDefinition
                && t.Name is not ("DeviceRegistrationResult" or "ScanResult" or "BlobRange" or "SpaceMembershipVersion" or "IncomingChange" or "PullPage" or "ClaimOperation" or "PresenceKey" or "PurgedUpload" or "WebPadMedia"))
            .ToList();
        var missing = wire.Where(t => ServerJsonContext.Default.GetTypeInfo(t) is null).Select(t => t.Name).Order().ToList();
        await Assert.That(wire.Count).IsGreaterThan(50);
        await Assert.That(missing).IsEmpty();
    }

    [Test]
    public async Task Wire_json_uses_camelCase_and_reads_case_insensitively()
    {
        var json = JsonSerializer.Serialize(new Chaos.Server.Sync.ErrorBody("nope"), ServerJsonContext.Default.ErrorBody);
        await Assert.That(json).IsEqualTo("{\"error\":\"nope\"}");
        var back = JsonSerializer.Deserialize("{\"ERROR\":\"x\"}", ServerJsonContext.Default.ErrorBody);
        await Assert.That(back!.Error).IsEqualTo("x");
    }
}
