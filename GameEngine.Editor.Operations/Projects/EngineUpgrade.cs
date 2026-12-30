using System.Text;
using System.Text.RegularExpressions;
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
        return File.Exists(file) && EnginePackage().Match(File.ReadAllText(file)) is { Success: true } match ? match.Groups["version"].Value : null;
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

    public static IReadOnlyList<FileChange> Change(OpenProject project, EnginePackages packages)
    {
        var folder = Path.Combine(project.Files.Root, EnginePackages.FolderName);
        if (VersionOf(project) is not { } current || !Directory.Exists(folder))
            throw new OperationException(
                $"This project does not keep the engine the way projects made here do, with versions in {VersionsFile} and packages in {EnginePackages.FolderName}. Change its package versions by hand.");
        if (current == packages.Version)
            return [];

        var versions = Path.Combine(project.Files.Root, VersionsFile);
        var changed = EnginePackage().Replace(File.ReadAllText(versions), match => match.Value.Replace(match.Groups["version"].Value, packages.Version));

        // A package that the game's own list lacks cannot be restored, and newer engines have more.
        foreach (var name in packages.ForProjects.Select(file => Path.GetFileName(file)[..^($".{packages.Version}.nupkg".Length)]))
        {
            if (!changed.Contains($"Include=\"{name}\"", StringComparison.Ordinal))
                changed = LastEnginePackage().Replace(changed, match => $"{match.Value}\n    <PackageVersion Include=\"{name}\" Version=\"{packages.Version}\" />", 1);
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

    [GeneratedRegex("""<PackageVersion\s+Include="GameEngine\.[^"]*"\s+Version="(?<version>[^"]+)"\s*/>""")]
    private static partial Regex EnginePackage();

    [GeneratedRegex("""<PackageVersion\s+Include="GameEngine\.[^"]*"\s+Version="[^"]+"\s*/>(?![\s\S]*Include="GameEngine\.)""")]
    private static partial Regex LastEnginePackage();
}
