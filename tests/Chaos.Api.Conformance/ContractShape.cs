using System.Text.Json;
using System.Text.RegularExpressions;

namespace Chaos.Api.Conformance;

/// <summary>
/// Checks a JSON response against <c>src/Chaos.Web/contract/web-dto.json</c> with the rules of the PWA <c>contractSupport.js</c>:
/// no unknown field, no missing required one, no wrong type. Both backends must pass the same check.
/// </summary>
internal static partial class ContractShape
{
    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Contract = new(() =>
        JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contract", "web-dto.json")))!);

    public static IReadOnlyList<string> Problems(string name, JsonElement value) => ShapeProblems(name, value, name);

    private static List<string> TypeProblems(string type, JsonElement? value, string where)
    {
        var nullable = type.EndsWith('?');
        var baseType = nullable ? type[..^1] : type;
        if (value is null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            return nullable ? [] : [$"{where} is missing but the server never omits it"];
        }

        var v = value.Value;
        switch (baseType)
        {
            case "string": return v.ValueKind == JsonValueKind.String ? [] : [$"{where} is not a string"];
            case "guid": return v.ValueKind == JsonValueKind.String && GuidPattern().IsMatch(v.GetString()!) ? [] : [$"{where} is not a guid"];
            case "date": return v.ValueKind == JsonValueKind.String && DatePattern().IsMatch(v.GetString()!) ? [] : [$"{where} is not a date"];
            case "time": return v.ValueKind == JsonValueKind.String && TimePattern().IsMatch(v.GetString()!) ? [] : [$"{where} is not a time"];
            case "datetime": return v.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), out _) ? [] : [$"{where} is not a datetime"];
            case "boolean": return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? [] : [$"{where} is not a boolean"];
            case "number": return v.ValueKind == JsonValueKind.Number ? [] : [$"{where} is not a number"];
        }

        if (baseType.StartsWith("list<", StringComparison.Ordinal))
        {
            if (v.ValueKind != JsonValueKind.Array)
            {
                return [$"{where} is not a list"];
            }

            var item = baseType[5..^1];
            return [.. v.EnumerateArray().SelectMany((element, index) => TypeProblems(item, element, $"{where}[{index}]"))];
        }

        return Contract.Value.ContainsKey(baseType) ? ShapeProblems(baseType, v, where) : [];
    }

    private static List<string> ShapeProblems(string name, JsonElement value, string where)
    {
        if (!Contract.Value.TryGetValue(name, out var shape))
        {
            return [$"{where}: the contract has no {name}"];
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return [$"{where} is not an object"];
        }

        var found = new List<string>();
        foreach (var property in value.EnumerateObject())
        {
            if (!shape.ContainsKey(property.Name))
            {
                found.Add($"{where}.{property.Name} is not a field of {name}");
            }
        }

        foreach (var (key, type) in shape)
        {
            JsonElement? field = value.TryGetProperty(key, out var element) ? element : null;
            found.AddRange(TypeProblems(type, field, $"{where}.{key}"));
        }

        return found;
    }

    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase)]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DatePattern();

    [GeneratedRegex(@"^\d{2}:\d{2}(:\d{2})?")]
    private static partial Regex TimePattern();
}
