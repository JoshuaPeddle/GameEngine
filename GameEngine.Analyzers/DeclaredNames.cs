using Microsoft.CodeAnalysis;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

// What the project's own data files declare: asset manifests and levels passed to the compiler
// as additional files.
internal sealed class DeclaredNames
{
    private static readonly string[] ManifestSections = ["textures", "animations", "sounds"];

    private readonly List<string> manifestPaths = [];
    private readonly Dictionary<string, HashSet<string>> assets =
        ManifestSections.ToDictionary(section => section, _ => new HashSet<string>(StringComparer.Ordinal));

    public HashSet<string> LevelTags { get; } = new(StringComparer.Ordinal);
    public bool HasLevels { get; private set; }

    /// <summary>A data file could not be read, so nothing can be said about names missing from it.</summary>
    public bool IsIncomplete { get; private set; }

    public bool HasManifest => manifestPaths.Count > 0;
    public string ManifestNames => string.Join(", ", manifestPaths.Select(Path.GetFileName).Distinct());
    public HashSet<string> Assets(string section) => assets[section];

    public bool Covers(string manifestPath)
    {
        string wanted = manifestPath.Replace('\\', '/');
        return manifestPaths.Exists(path => path == wanted || path.EndsWith("/" + wanted, StringComparison.OrdinalIgnoreCase));
    }

    public static DeclaredNames Read(ImmutableArray<AdditionalText> files, CancellationToken cancellation)
    {
        var names = new DeclaredNames();
        foreach (var file in files)
        {
            if (!file.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            string path = file.Path.Replace('\\', '/');
            string content = file.GetText(cancellation)?.ToString() ?? string.Empty;
            if (JsonNames.ReadObject(content) is not { } root)
            {
                names.IsIncomplete = true;
                continue;
            }

            if (root.TryGetValue("entities", out var entities) && entities is List<object?> list) names.AddLevel(list);
            else if (ManifestSections.Any(section => root.TryGetValue(section, out var value) && value is Dictionary<string, object?>))
                names.AddManifest(path, root);
        }

        return names;
    }

    private void AddLevel(List<object?> entities)
    {
        HasLevels = true;
        foreach (var entity in entities.OfType<Dictionary<string, object?>>())
            if (entity.TryGetValue("tag", out var tag) && tag is string value) LevelTags.Add(value);
    }

    private void AddManifest(string path, Dictionary<string, object?> root)
    {
        manifestPaths.Add(path);
        foreach (string section in ManifestSections)
            if (root.TryGetValue(section, out var value) && value is Dictionary<string, object?> entries)
                assets[section].UnionWith(entries.Keys);
    }
}
