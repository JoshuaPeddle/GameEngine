using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Projects;

// A game keeps the engine it was made with, in a folder of its own, until someone decides
// otherwise. This is that decision: the packages and the version that names them change together,
// in one step that undo takes back.
public static partial class EngineUpgrade
{
    private const string VersionsFile = "Directory.Packages.props";

    /// <summary>
    /// The oldest engine whose games can be played. Raise it when playing comes to need something that
    /// engines did not have before; CI plays a game with exactly this one.
    /// </summary>
    public const string OldestPlayable = "0.1.0-local.20261229234225";

    /// <summary>Refuses to play what cannot be played, before anything is built for it.</summary>
    public static void RequirePlayable(OpenProject project, EnginePackages? ours)
    {
        if (VersionOf(project) is not { } version || version == ours?.Version || !IsOlder(version, OldestPlayable))
            return;

        throw new OperationException($"{project.Game.Name} has engine {version}, and playing needs {OldestPlayable} or newer: "
            + (ours == null ? "change its package versions, because this server has no engine to move it to."
                : $"call project_configure with {{\"updateEngine\":true}} to move it to {ours.Version}, which undo takes back."));
    }

    /// <summary>The engine a game is built with, or null when it does not say so in the usual place.</summary>
    public static string? VersionOf(OpenProject project)
    {
        var file = Path.Combine(project.Files.Root, VersionsFile);
        return File.Exists(file) ? Listed(File.ReadAllText(file)).FirstOrDefault(package => IsEngine(package) && package.IsPlain)?.Version : null;
    }

    /// <summary>Whether a version comes before another, by the rules of semantic versioning.</summary>
    public static bool IsOlder(string version, string than)
    {
        var (left, right) = (Parts(version), Parts(than));
        for (var index = 0; index < 3; index++)
        {
            if (left.Numbers[index] != right.Numbers[index])
                return left.Numbers[index] < right.Numbers[index];
        }

        // A preview comes before what it is a preview of.
        if (left.Preview.Length == 0 || right.Preview.Length == 0)
            return left.Preview.Length > right.Preview.Length;

        foreach (var (one, other) in left.Preview.Zip(right.Preview))
        {
            var (isNumber, otherIsNumber) = (long.TryParse(one, out var number), long.TryParse(other, out var otherNumber));
            var order = isNumber && otherIsNumber ? number.CompareTo(otherNumber)
                : isNumber != otherIsNumber ? (isNumber ? -1 : 1)
                : string.CompareOrdinal(one, other);
            if (order != 0)
                return order < 0;
        }

        return left.Preview.Length < right.Preview.Length;
    }

    private static (long[] Numbers, string[] Preview) Parts(string version)
    {
        var halves = version.Split('+')[0].Split('-', 2);
        var numbers = halves[0].Split('.').Select(part => long.TryParse(part, out var number) ? number : 0).Concat([0L, 0L, 0L]).Take(3).ToArray();
        return (numbers, halves.Length > 1 ? halves[1].Split('.') : []);
    }

    /// <param name="raised">Takes what else had to move with the engine, in words.</param>
    public static IReadOnlyList<FileChange> Change(OpenProject project, EnginePackages packages, List<string> raised)
    {
        var folder = Path.Combine(project.Files.Root, EnginePackages.FolderName);
        if (VersionOf(project) is not { } current || !Directory.Exists(folder))
            throw new OperationException(
                $"This project does not keep the engine the way projects made here do, with versions in {VersionsFile} and packages in {EnginePackages.FolderName}. Change its package versions by hand.");
        if (current == packages.Version)
            return [];

        var versions = Path.Combine(project.Files.Root, VersionsFile);
        var changed = File.ReadAllText(versions);

        // The engine draws with SkiaSharp and Avalonia, and so does the game, which names their versions
        // itself. They have to be at least those of the engine, or the game no longer compiles.
        var platform = PlatformOf(packages).ToDictionary(package => package.Name, package => package.Version);
        foreach (var package in Listed(changed).Reverse())
        {
            var version = IsEngine(package) ? packages.Version : platform.GetValueOrDefault(package.Name);
            if (version == null || (package.IsPlain && !IsEngine(package) && !IsOlder(package.Version, version)))
                continue;

            // A property or a range is somebody's decision, and what it comes to is not in this file.
            if (!package.IsPlain)
            {
                raised.Insert(0, $"{package.Name} stays at {package.Version}, and has to come to {version} or newer");
                continue;
            }

            if (!IsEngine(package))
                raised.Insert(0, $"{package.Name} went from {package.Version} to {version}");
            changed = changed[..package.At] + version + changed[(package.At + package.Version.Length)..];
        }

        return
        [
            new FileChange(VersionsFile, Encoding.UTF8.GetBytes(changed)),
            .. packages.ForProjects.Select(file => new FileChange($"{EnginePackages.FolderName}/{Path.GetFileName(file)}", File.ReadAllBytes(file))),
            .. Directory.EnumerateFiles(folder, "GameEngine.*.nupkg")
                .Where(file => !file.EndsWith($".{packages.Version}.nupkg", StringComparison.Ordinal))
                .Select(file => new FileChange(project.Files.Relative(file), null))
        ];
    }

    // As new games get them.
    private static IEnumerable<(string Name, string Version)> PlatformOf(EnginePackages packages)
    {
        using var template = ZipFile.OpenRead(packages.Template);
        if (template.Entries.FirstOrDefault(entry => entry.Name == VersionsFile) is not { } list)
            return [];

        using var content = list.Open();
        return [.. XDocument.Load(content).Descendants("ItemGroup").Where(group => (string?)group.Attribute("Label") == "Platform").Elements("PackageVersion")
            .Select(package => ((string)package.Attribute("Include")!, (string)package.Attribute("Version")!))];
    }

    private sealed record Package(string Name, string Version, int At)
    {
        public bool IsPlain => PlainVersion().IsMatch(Version);
    }

    private static bool IsEngine(Package package) => package.Name.StartsWith("GameEngine.", StringComparison.Ordinal);

    // Read as text, because the file is its owner's and everything else in it stays as it is. What is
    // commented out is not there.
    private static IEnumerable<Package> Listed(string text)
    {
        foreach (Match line in LineOrRemark().Matches(text))
        {
            var (name, version) = (line.Groups["name"], line.Groups["version"]);
            if (name.Success && version.Success)
                yield return new Package(name.Value, version.Value, version.Index);
        }
    }

    [GeneratedRegex("""<!--[\s\S]*?-->|<PackageVersion\b(?=[^>]*?\sInclude\s*=\s*"(?<name>[^"]+)")(?=[^>]*?\sVersion\s*=\s*"(?<version>[^"]+)")[^>]*>""")]
    private static partial Regex LineOrRemark();

    [GeneratedRegex("""^\d+(\.\d+){0,3}(-[0-9A-Za-z.-]+)?$""")]
    private static partial Regex PlainVersion();
}
