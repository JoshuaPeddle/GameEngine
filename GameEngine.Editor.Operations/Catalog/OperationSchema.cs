using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Operations.Catalog;

// The JSON Schema a client sees, and the check that enforces it. The check is separate from
// deserialization because its messages have to say what was allowed, in the same style as the
// engine's own formats.
internal static class OperationSchema
{
    private static readonly JsonSchemaExporterOptions Exporter = new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = (context, node) =>
        {
            if (node is not JsonObject schema)
                return node;

            // "Optional" is said by leaving a property out of "required"; a null in the type as
            // well would double the length of every schema for nothing.
            if (schema["type"] is JsonArray types)
            {
                var kept = types.Select(type => type!.GetValue<string>()).Where(type => type != "null").ToArray();
                schema["type"] = kept.Length == 1 ? kept[0] : new JsonArray([.. kept.Select(type => JsonValue.Create(type))]);
            }

            if (schema["enum"] is JsonArray values)
            {
                for (var index = values.Count - 1; index >= 0; index--)
                {
                    if (values[index] == null)
                        values.RemoveAt(index);
                }

                schema["type"] = "string";
            }

            if (context.PropertyInfo?.AttributeProvider?.GetCustomAttributes(typeof(DescriptionAttribute), false)
                    .OfType<DescriptionAttribute>().FirstOrDefault() is { } description)
                schema["description"] = description.Description;

            return schema;
        }
    };

    public static JsonObject For(IEnumerable<ParameterInfo> parameters)
    {
        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var parameter in parameters)
        {
            var schema = OperationJson.Options.GetJsonSchemaAsNode(parameter.ParameterType, Exporter);
            if (parameter.GetCustomAttribute<DescriptionAttribute>() is { } description && schema is JsonObject described)
                described["description"] = description.Description;

            properties[parameter.Name!] = schema;
            if (!parameter.HasDefaultValue)
                required.Add(parameter.Name);
        }

        var root = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0)
            root["required"] = required;
        root["additionalProperties"] = false;
        return root;
    }

    /// <summary>Everything that is wrong with the arguments, so that one more call can put all of it right.</summary>
    public static IReadOnlyList<string> Problems(JsonObject schema, JsonElement value, string where)
    {
        var problems = new List<string>();
        CheckObject(schema, schema["properties"]!.AsObject(), value, where, problems);
        return problems;
    }

    private static void Check(JsonNode schema, JsonElement value, string where, List<string> problems)
    {
        if (schema is not JsonObject rules)
            return;

        if (rules["enum"] is JsonArray allowed)
        {
            var names = allowed.Select(name => name!.GetValue<string>()).ToArray();
            if (value.ValueKind != JsonValueKind.String || !names.Contains(value.GetString()))
                problems.Add($"{where} must be one of {string.Join(", ", names)}, but was {Show(value)}.");
            return;
        }

        if (rules["type"] is JsonValue type && KindProblem(type.GetValue<string>(), value, where) is { } wrong)
        {
            problems.Add(wrong);
            return;
        }

        if (value.ValueKind == JsonValueKind.Array && rules["items"] is { } items)
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
                Check(items, item, $"{where}[{index++}]", problems);
        }

        if (value.ValueKind == JsonValueKind.Object && rules["properties"] is JsonObject properties)
            CheckObject(rules, properties, value, where, problems);
        else if (value.ValueKind == JsonValueKind.Object && rules["additionalProperties"] is JsonObject each)
        {
            foreach (var property in value.EnumerateObject())
                Check(each, property.Value, $"{where}.{property.Name}", problems);
        }
    }

    private static void CheckObject(JsonObject rules, JsonObject properties, JsonElement value, string where, List<string> problems)
    {
        var names = properties.Select(property => property.Key).ToArray();
        foreach (var property in value.EnumerateObject())
        {
            if (!properties.TryGetPropertyValue(property.Name, out var rule))
                problems.Add(
                    $"{where} has no '{property.Name}'. Known: {(names.Length == 0 ? "nothing, it takes no arguments" : string.Join(", ", names))}.{Suggest(property.Name, names)}");

            // Leaving an optional argument out and passing null for it mean the same thing.
            else if (property.Value.ValueKind != JsonValueKind.Null)
                Check(rule!, property.Value, where.Contains(' ') ? property.Name : $"{where}.{property.Name}", problems);
        }

        foreach (var name in (rules["required"] as JsonArray ?? []).Select(name => name!.GetValue<string>()))
        {
            if (!value.TryGetProperty(name, out var given) || given.ValueKind == JsonValueKind.Null)
                problems.Add($"{where} needs '{name}'.{Describe(properties[name])}");
        }
    }

    private static string Describe(JsonNode? rule) =>
        rule is JsonObject described && described["description"] is { } text ? " " + text.GetValue<string>() : string.Empty;

    private static string? KindProblem(string type, JsonElement value, string where)
    {
        var (matches, expected) = type switch
        {
            "string" => (value.ValueKind == JsonValueKind.String, "a string"),
            "integer" => (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _), "a whole number"),
            "number" => (value.ValueKind == JsonValueKind.Number, "a number"),
            "boolean" => (value.ValueKind is JsonValueKind.True or JsonValueKind.False, "true or false"),
            "array" => (value.ValueKind == JsonValueKind.Array, "an array"),
            "object" => (value.ValueKind == JsonValueKind.Object, "an object"),
            _ => (true, string.Empty)
        };

        return matches ? null : $"{where} must be {expected}, but was {Show(value)}.";
    }

    private static string Show(JsonElement value)
    {
        return Shortened.To(value.GetRawText(), 60);
    }

    private static string Suggest(string written, string[] names)
    {
        var closest = names
            .Select(name => (Name: name, Distance: Distance(written.ToLowerInvariant(), name.ToLowerInvariant())))
            .OrderBy(candidate => candidate.Distance)
            .FirstOrDefault();

        return closest.Name != null && closest.Distance <= Math.Max(1, written.Length / 3) ? $" Did you mean '{closest.Name}'?" : string.Empty;
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j - 1] + 1, above + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }
}
