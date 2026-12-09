using System.Text.Json;
using System.Text.Json.Serialization;
using Chaos.Domain.Recurrence;
using Chaos.Server.Web;
using Chaos.Sync;

namespace Chaos.Server;

/// <summary>
/// Source-generated metadata for the JSON that is stored in columns (allowed lists, the calendar cache, the move marker), with
/// default options: property names as declared, as before. No reflection, so it runs under netwasm.
/// </summary>
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Guid[]))]
[JsonSerializable(typeof(CalendarCacheSnapshot))]
[JsonSerializable(typeof(Dictionary<string, Guid>))]
internal sealed partial class StoredJson : JsonSerializerContext;

/// <summary>Recurrence snapshots written by clients: camelCase, read only here.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WebRecurrence.Snapshot<RecurrenceRule>))]
[JsonSerializable(typeof(WebRecurrence.Snapshot<WebRecurrence.Template>))]
[JsonSerializable(typeof(Rotation))]
internal sealed partial class RecurrenceJson : JsonSerializerContext;
