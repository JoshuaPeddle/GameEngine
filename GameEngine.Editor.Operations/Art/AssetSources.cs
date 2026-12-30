using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations.Projects;

namespace GameEngine.Editor.Operations.Art;

/// <summary>Where a picture or sound came from.</summary>
public sealed record AssetSource(
    string Origin, string? From = null, string? Credit = null, string? Prompt = null, string? Avoid = null, string? Checkpoint = null, long? Seed = null);

// Kept beside assets.json, in the project, so it goes wherever the game goes. A store, or the
// artist, can ask years later, when nobody remembers.
public static class AssetSources
{
    public const string FileName = "asset-sources.json";
    public const string Imported = "imported";

    private static readonly JsonSerializerOptions Written = new(OperationJson.Options)
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string PathIn(OpenProject project) => project.Game.RelativeFolder + FileName;

    public static JsonObject Read(OpenProject project)
    {
        var full = project.Files.ResolveForReading(PathIn(project));
        if (!File.Exists(full))
            return [];

        try
        {
            return JsonNode.Parse(File.ReadAllText(full)) as JsonObject ?? throw new JsonException("it is not an object");
        }
        catch (JsonException problem)
        {
            throw new OperationException($"{FileName} is not valid JSON: {problem.Message}");
        }
    }

    public static byte[] With(JsonObject sources, string name, AssetSource source)
    {
        sources[name] = JsonSerializer.SerializeToNode(source, OperationJson.Options);
        return JsonSerializer.SerializeToUtf8Bytes(sources, Written);
    }

    /// <summary>Imported files in use that nobody has said the origin and licence of.</summary>
    public static IReadOnlyList<string> WithoutCredit(OpenProject project, IEnumerable<string> names)
    {
        var sources = Read(project);
        return [.. names.Where(name => sources[name] is JsonObject source
            && source["origin"]?.GetValue<string>() == Imported && string.IsNullOrWhiteSpace(source["credit"]?.GetValue<string>()))];
    }
}
