using Microsoft.CodeAnalysis;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

// What the project's own data files declare: asset manifests and levels passed to the compiler
// as additional files.
internal sealed class DeclaredNames
{
    private static readonly string[] ManifestSections = ["textures", "animations", "sounds"];

    private readonly List<(string Path, Dictionary<string, object?> Root)> manifests = [];
    private readonly List<string> levels = [];

    public HashSet<string> LevelTags { get; } = new(StringComparer.Ordinal);

    /// <summary>A data file could not be read, so nothing can be said about names missing from it.</summary>
    public bool IsIncomplete { get; private set; }

    public bool Covers(string manifest) => manifests.Exists(shown => IsAt(shown.Path, manifest));

    public bool CoversLevel(string level) => levels.Exists(shown => IsAt(shown, level));

    /// <summary>Every name a section holds in any file these paths could mean.</summary>
    public HashSet<string> Assets(string section, IEnumerable<string> paths) => new(
        manifests.Where(shown => paths.Any(path => IsAt(shown.Path, path)))
            .SelectMany(shown => shown.Root.TryGetValue(section, out var value) && value is Dictionary<string, object?> entries
                ? entries.Keys.AsEnumerable() : []),
        StringComparer.Ordinal);

    private static bool IsAt(string shown, string wanted)
    {
        wanted = wanted.Replace('\\', '/');
        return shown == wanted || shown.EndsWith("/" + wanted, StringComparison.OrdinalIgnoreCase);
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

            if (root.TryGetValue("entities", out var entities) && entities is List<object?> list) names.AddLevel(path, list);
            else if (ManifestSections.Any(section => root.TryGetValue(section, out var value) && value is Dictionary<string, object?>))
                names.manifests.Add((path, root));
        }

        return names;
    }

    private void AddLevel(string path, List<object?> entities)
    {
        levels.Add(path);
        foreach (var entity in entities.OfType<Dictionary<string, object?>>())
            if (entity.TryGetValue("tag", out var tag) && tag is string value) LevelTags.Add(value);
    }
}
