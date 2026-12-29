using System.Text.RegularExpressions;
using System.Xml.Linq;
using GameEngine.Core;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Projects;

public enum GamePlatform
{
    Desktop,
    Browser,
    Android,
    Ios
}

// What a folder on disk amounts to as a game: the library with the scenes in it, the heads
// that ship it and the projects that test it. Found by reading the project files, so a game
// laid out differently from the template works too.
public sealed partial class GameProject
{
    private GameProject(ConfinedFolder files, string game, Dictionary<GamePlatform, string> heads, List<string> tests)
    {
        Files = files;
        ProjectFile = game;
        Heads = heads;
        TestProjects = tests;
    }

    private ConfinedFolder Files { get; }

    public string Name => Path.GetFileNameWithoutExtension(ProjectFile);

    public string ProjectFile { get; }

    public string Folder => Path.GetDirectoryName(ProjectFile)!;

    public IReadOnlyDictionary<GamePlatform, string> Heads { get; }

    public IReadOnlyList<string> TestProjects { get; }

    public string AssemblyName => ReadProperty(ProjectFile, "AssemblyName") ?? Name;

    public string LevelsFolder => Path.Combine(Folder, "levels");

    public string AssetsFolder => Path.Combine(Folder, "assets");

    public string Manifest => Path.Combine(Folder, AssetManifest.DefaultFileName);

    public string RelativeFolder => Files.Relative(Folder) is "." ? string.Empty : Files.Relative(Folder) + "/";

    public IReadOnlyList<string> Levels() =>
        Directory.Exists(LevelsFolder)
            ? [.. Directory.EnumerateFiles(LevelsFolder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(Files.Relative)]
            : [];

    // Read from source, not from a build, so it also works while the game does not compile.
    public IReadOnlyList<SceneSource> Scenes() =>
        [.. Files.Files(Folder)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal))
            .SelectMany(file => SceneClass().Matches(File.ReadAllText(file))
                .Select(match => new SceneSource(match.Groups["name"].Value, Files.Relative(file))))
            .OrderBy(scene => scene.Name, StringComparer.Ordinal)];

    public string? StartScene()
    {
        foreach (var head in Heads.OrderBy(head => head.Key).Select(head => Path.GetDirectoryName(head.Value)!))
        {
            foreach (var file in Files.Files(head).Where(file => file.EndsWith(".cs", StringComparison.Ordinal)))
            {
                if (StartupScene().Match(File.ReadAllText(file)) is { Success: true } match)
                    return match.Groups["name"].Value;
            }
        }

        return null;
    }

    /// <summary>The virtual size the start scene declares, which is what its levels are laid out for.</summary>
    public (int Width, int Height)? DesignSize()
    {
        var start = StartScene();
        if (Scenes().FirstOrDefault(scene => scene.Name == start) is not { } scene)
            return null;

        var source = File.ReadAllText(Path.Combine(Files.Root, scene.File));
        return VirtualSize("Width", source) is { } width && VirtualSize("Height", source) is { } height ? (width, height) : null;
    }

    private static int? VirtualSize(string side, string source) =>
        Regex.Match(source, $@"\bVirtual{side}\s*=>\s*(\d{{2,5}})\s*;") is { Success: true } match ? int.Parse(match.Groups[1].Value) : null;

    /// <summary>The folder of the whole game, given the project file of one part of it.</summary>
    public static string RootOf(string projectFile)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        for (var candidate = folder; candidate != null; candidate = Path.GetDirectoryName(candidate))
        {
            if (Directory.Exists(candidate) && Directory.EnumerateFiles(candidate, "*.sln*").Any())
                return candidate;
        }

        return folder;
    }

    public static GameProject Find(ConfinedFolder files)
    {
        var heads = new Dictionary<GamePlatform, string>();
        var tests = new List<string>();
        var games = new List<(string File, int Score)>();

        foreach (var file in files.Files().Where(file => file.EndsWith(".csproj", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            var folder = Path.GetDirectoryName(file)!;

            if (text.Contains("Microsoft.NET.Test.Sdk") || text.Contains("<IsTestProject>true"))
                tests.Add(file);
            else if (Regex.IsMatch(text, "<TargetFrameworks?>[^<]*-android"))
                heads.TryAdd(GamePlatform.Android, file);
            else if (Regex.IsMatch(text, "<TargetFrameworks?>[^<]*-ios"))
                heads.TryAdd(GamePlatform.Ios, file);
            else if (text.Contains("-browser") || text.Contains("Sdk.WebAssembly"))
                heads.TryAdd(GamePlatform.Browser, file);
            else if (Regex.IsMatch(text, "<OutputType>(Win)?Exe"))
                heads.TryAdd(GamePlatform.Desktop, file);
            else
                games.Add((file, Score(folder, text)));
        }

        var game = games.Where(candidate => candidate.Score > 0).OrderByDescending(candidate => candidate.Score).FirstOrDefault().File
            ?? throw new OperationException(
                $"'{Path.GetFileName(files.Root)}' is not a GameEngine game: no library project in it references GameEngine.Core or has an "
                + $"{AssetManifest.DefaultFileName}. New games are made with project_create.");

        return new GameProject(files, game, heads, tests);
    }

    private static int Score(string folder, string text) =>
        (File.Exists(Path.Combine(folder, AssetManifest.DefaultFileName)) ? 4 : 0)
        + (File.Exists(Path.Combine(folder, AssetManifest.LegacyFileName)) ? 2 : 0)
        + (text.Contains("GameEngine.Core") ? 1 : 0);

    // Only folders that look like games: a projects folder also collects archives and notes.
    public static IReadOnlyList<string> List(ConfinedFolder projects)
    {
        if (Directory.EnumerateFiles(projects.Root, "*.sln*").Any())
            return ["."];

        return [.. Directory.EnumerateDirectories(projects.Root)
            .Where(folder => new DirectoryInfo(folder).LinkTarget == null && !Path.GetFileName(folder).StartsWith('.'))
            .Where(folder => Directory.EnumerateFiles(folder, "*.sln*").Any() || Directory.EnumerateFiles(folder, "*.csproj").Any())
            .Select(folder => Path.GetFileName(folder)!)
            .Order(StringComparer.OrdinalIgnoreCase)];
    }

    public static string ListNames(ConfinedFolder projects)
    {
        var names = List(projects);
        return names.Count == 0 ? "none yet" : string.Join(", ", names);
    }

    private static string? ReadProperty(string projectFile, string name)
    {
        try
        {
            return XDocument.Load(projectFile).Descendants(name).FirstOrDefault()?.Value is { Length: > 0 } value && !value.Contains('$')
                ? value
                : null;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\bclass\s+(?<name>\w+)\s*(\([^)]*\))?\s*:\s*(\w+\.)*\w*Scene\b")]
    private static partial Regex SceneClass();

    [GeneratedRegex(@"StartupScene\s*=\s*\(\)\s*=>\s*new\s+(\w+\.)*(?<name>\w+)\s*\(")]
    private static partial Regex StartupScene();
}

public sealed record SceneSource(string Name, string File);
