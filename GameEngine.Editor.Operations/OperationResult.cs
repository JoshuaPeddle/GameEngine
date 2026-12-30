using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace GameEngine.Editor.Operations;

public sealed record OperationImage(string Caption, byte[] Bytes, string MediaType);

public sealed class OperationResult
{
    private OperationResult(string summary, JsonObject data, IReadOnlyList<OperationImage> images)
    {
        Summary = summary;
        Data = data;
        Images = images;
    }

    /// <summary>One plain sentence saying what happened, also written to the activity log.</summary>
    public string Summary { get; }

    public JsonObject Data { get; }

    public IReadOnlyList<OperationImage> Images { get; }

    public static OperationResult Of(string summary, object? data = null, IReadOnlyList<OperationImage>? images = null)
    {
        var json = new JsonObject { ["summary"] = summary };
        if (data != null)
        {
            var fields = data as JsonObject ?? JsonSerializer.SerializeToNode(data, OperationJson.Options)!.AsObject();
            foreach (var (name, value) in fields.ToArray())
            {
                fields.Remove(name);
                json[name] = value;
            }
        }

        return new OperationResult(summary, json, images ?? []);
    }

    /// <summary>It ran, and what it was asked for did not work out: a build with errors, a failing test, a game that crashed, a release with something in its way.</summary>
    public bool Failed => IsFalse("succeeded") || IsFalse("ready") || Data["fault"] != null || Data["problem"] != null;

    private bool IsFalse(string name) => Data[name] is JsonValue value && !value.GetValue<bool>();

    public string ToJson() => Data.ToJsonString(OperationJson.Options);
}

public static class OperationJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };
}
