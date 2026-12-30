using System.Text.Json;
using GameEngine.Core;
using GameEngine.Core.Utils;
using GameEngine.Editor.Operations.Workspace;
using SkiaSharp;

namespace GameEngine.Editor.Operations.Projects;

public sealed record ContentProblem(string File, string Message);

// The mistakes a compiler cannot see: levels and manifests the engine would refuse, and names
// that point at nothing. Uses the engine's own parsers, so what passes here loads there.
public static class ContentCheck
{
    public static IReadOnlyList<ContentProblem> Run(OpenProject project)
    {
        var problems = new List<ContentProblem>();
        foreach (var folder in new[] { project.Game.LevelsFolder, project.Game.AssetsFolder })
        {
            problems.AddRange(project.Files.Links(folder).Select(link => new ContentProblem(link.Path, link.LeadsOutside
                ? "This is a link that leads outside the project, so it is not used."
                : "This is a link, which is not followed here. Use the file itself.")));
        }

        var manifest = CheckManifest(project, problems);

        foreach (var level in project.Game.Levels())
        {
            var text = File.ReadAllText(project.Files.ResolveForReading(level));
            if (!IsEngineLevel(text))
                continue;

            try
            {
                var parsed = ParseLevel(text);
                if (manifest != null)
                    problems.AddRange(UnknownAnimations(parsed, manifest).Select(message => new ContentProblem(level, message)));
            }
            catch (OperationException problem)
            {
                problems.Add(new ContentProblem(level, problem.Message));
            }
        }

        return problems;
    }

    /// <summary>Refuses content the engine would not load, before it is written.</summary>
    public static void RequireValid(OpenProject project, string relativePath, string text)
    {
        if (!relativePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return;

        if (Path.GetFileName(relativePath).Equals(AssetManifest.DefaultFileName, StringComparison.OrdinalIgnoreCase))
        {
            ParseManifest(text);
            return;
        }

        var full = project.Files.ResolveForReading(relativePath);
        var isLevel = full.StartsWith(project.Game.LevelsFolder + Path.DirectorySeparatorChar, StringComparison.Ordinal);

        // A game may keep its own JSON among its levels, so only a file that already is
        // something else is let through as something else.
        if (isLevel && (!File.Exists(full) || IsEngineLevel(File.ReadAllText(full)) || IsEngineLevel(text)))
            ParseLevel(text);
        else
            RequireJson(text);
    }

    public static LevelFile ParseLevel(string text)
    {
        try
        {
            var level = LevelFile.LoadFromJson(text);
            level.Validate();
            return level;
        }
        catch (JsonException problem)
        {
            throw new OperationException($"Not valid JSON: {problem.Message}");
        }
        catch (KeyNotFoundException)
        {
            throw new OperationException("Every entity needs a \"tag\" and a \"components\" array.");
        }
        catch (Exception problem) when (problem is InvalidDataException or LevelSchemaException or InvalidOperationException)
        {
            throw new OperationException(problem.Message);
        }
    }

    public static AssetManifest ParseManifest(string text)
    {
        try
        {
            var manifest = AssetManifest.ParseJson(text);
            foreach (var texture in manifest.Textures)
                RequireBelowAssets($"textures.{texture.Name}", texture.Path);
            foreach (var sound in manifest.Sounds)
                RequireBelowAssets($"sounds.{sound.Name}", sound.Path);
            return manifest;
        }
        catch (Exception problem) when (problem is InvalidDataException or JsonException or InvalidOperationException)
        {
            throw new OperationException($"{AssetManifest.DefaultFileName}: {problem.Message}");
        }
    }

    private static void RequireBelowAssets(string entry, string path)
    {
        if (path.Trim().Length == 0 || Path.IsPathRooted(path) || path.StartsWith('/') || path.Contains(':')
            || path.Split('/', '\\').Contains(".."))
            throw new InvalidDataException($"{entry} is '{path}'. A path is below the assets folder, like 'images/player.png'.");
    }

    public static AssetManifest? ReadManifest(OpenProject project) => File.Exists(project.Game.Manifest)
        ? ParseManifest(File.ReadAllText(project.Files.ResolveForReading(project.Files.Relative(project.Game.Manifest))))
        : null;

    public static IEnumerable<string> UnknownAnimations(LevelFile level, AssetManifest manifest)
    {
        var known = manifest.Animations.Select(animation => animation.Name).ToHashSet();
        var listed = known.Count == 0 ? "none" : string.Join(", ", known.Order(StringComparer.Ordinal).Take(30));

        return level.Entities
            .SelectMany(entity => entity.Components)
            .Where(component => component.Type == "CAnimation")
            .Select(component => component.Data.EnumerateObject()
                .FirstOrDefault(property => property.Name.Equals("animationName", StringComparison.OrdinalIgnoreCase)).Value.GetString()!)
            .Distinct()
            .Where(name => !known.Contains(name))
            .Select(name => $"Animation '{name}' is not in {AssetManifest.DefaultFileName}, so the level will not load. Animations there: {listed}.");
    }

    public static bool IsEngineLevel(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Array
                || (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("entities", out _));
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static void RequireJson(string text)
    {
        try
        {
            JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            }).Dispose();
        }
        catch (JsonException problem)
        {
            throw new OperationException($"Not valid JSON: {problem.Message}");
        }
    }

    private static AssetManifest? CheckManifest(OpenProject project, List<ContentProblem> problems)
    {
        var file = project.Files.Relative(project.Game.Manifest);
        AssetManifest? manifest;
        try
        {
            manifest = ReadManifest(project);
        }
        catch (OperationException problem)
        {
            problems.Add(new ContentProblem(file, problem.Message));
            return null;
        }

        if (manifest == null)
            return null;

        var widths = new Dictionary<string, int>();
        foreach (var texture in manifest.Textures)
        {
            if (CheckFile(project, file, $"Texture '{texture.Name}'", texture.Path, problems) is not { } full)
                continue;

            using var codec = SKCodec.Create(full);
            if (codec == null)
                problems.Add(new ContentProblem(file, $"Texture '{texture.Name}': {texture.Path} is not an image the engine can read."));
            else
                widths[texture.Name] = codec.Info.Width;
        }

        foreach (var animation in manifest.Animations)
        {
            if (manifest.Textures.All(texture => texture.Name != animation.Texture))
                problems.Add(new ContentProblem(file, $"Animation '{animation.Name}' uses texture '{animation.Texture}', which is not declared."));
            else if (widths.TryGetValue(animation.Texture, out var width) && width % animation.Frames != 0)
                problems.Add(new ContentProblem(file,
                    $"Animation '{animation.Name}' cuts texture '{animation.Texture}' into {animation.Frames} frames, but its width of {width} pixels does not divide evenly."));
        }

        foreach (var sound in manifest.Sounds)
            CheckFile(project, file, $"Sound '{sound.Name}'", sound.Path, problems);

        return manifest;
    }

    private static string? CheckFile(OpenProject project, string manifest, string what, string path, List<ContentProblem> problems)
    {
        string full;
        try
        {
            full = project.Files.ResolveForReading($"{project.Game.RelativeFolder}assets/{path}");
        }
        catch (OperationException problem)
        {
            problems.Add(new ContentProblem(manifest, $"{what}: {problem.Message}"));
            return null;
        }

        if (!File.Exists(full))
        {
            problems.Add(new ContentProblem(manifest, $"{what}: assets/{path} does not exist."));
            return null;
        }

        // macOS and Windows find it anyway; Android, Linux and a web server do not.
        if (ActualCase(project.Game.AssetsFolder, path) is { } actual && actual != path)
            problems.Add(new ContentProblem(manifest, $"{what}: the file is called assets/{actual}, not assets/{path}. The difference in case breaks on Android, Linux and the web."));

        return full;
    }

    private static string? ActualCase(string folder, string path)
    {
        var actual = new List<string>();
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Directory.EnumerateFileSystemEntries(folder)
                .Select(Path.GetFileName)
                .Where(name => string.Equals(name, segment, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(name => name == segment)
                .FirstOrDefault();
            if (match == null)
                return null;

            actual.Add(match);
            folder = Path.Combine(folder, match);
        }

        return string.Join('/', actual);
    }
}
