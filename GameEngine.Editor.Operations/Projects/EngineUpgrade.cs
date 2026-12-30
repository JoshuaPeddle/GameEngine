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

    /// <summary>The engine a game is built with, or null when it does not say so in the usual place.</summary>
    public static string? VersionOf(OpenProject project)
    {
        var file = Path.Combine(project.Files.Root, VersionsFile);
        return File.Exists(file) && EnginePackage().Match(File.ReadAllText(file)) is { Success: true } match ? match.Groups["version"].Value : null;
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
