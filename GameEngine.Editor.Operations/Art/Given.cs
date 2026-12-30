using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GameEngine.Editor.Operations.Art;

// Small steps for putting what a caller wrote into the words of a record.
internal static class Given
{
    public static double? Number(this JsonObject given, params string[] names)
    {
        foreach (var name in names)
        {
            if (given[name] is not JsonValue value)
                continue;
            var text = value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                return number;
        }

        return null;
    }

    public static string? Word(this JsonObject given, string name) =>
        given[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text.ToLowerInvariant() : null;

    public static void Drop(this JsonObject given, params string[] names)
    {
        foreach (var name in names)
            given.Remove(name);
    }

    public static void Default(this JsonObject given, string name, JsonNode? value)
    {
        if (given[name] == null && value != null)
            given[name] = value;
    }
}
