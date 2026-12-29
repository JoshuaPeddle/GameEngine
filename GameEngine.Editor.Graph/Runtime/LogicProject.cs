using GameEngine.Editor.Graph.Extraction;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace GameEngine.Editor.Graph.Runtime;

// A game project opened for reading. The editor already holds a live compilation, so it can
// skip this and hand its own to SceneLogicExtractor.
public sealed class LogicProject
{
    public required string ProjectPath { get; init; }
    public required Compilation Compilation { get; init; }
    public required IReadOnlyList<INamedTypeSymbol> Scenes { get; init; }

    public string Folder => Path.GetDirectoryName(ProjectPath)!;

    public ExtractedScene Extract(string sceneName)
    {
        var scene = Scenes.FirstOrDefault(s => s.Name == sceneName || s.ToDisplayString() == sceneName)
            ?? throw new ArgumentException($"No scene called '{sceneName}'. Scenes: {string.Join(", ", Scenes.Select(s => s.Name))}.", nameof(sceneName));
        return SceneLogicExtractor.Extract(Compilation, scene);
    }

    public static async Task<LogicProject> OpenAsync(string projectPath, CancellationToken cancel = default)
    {
        projectPath = Path.GetFullPath(projectPath);
        if (!File.Exists(projectPath)) throw new FileNotFoundException("There is no project file at this path.", projectPath);
        if (!MSBuildLocator.IsRegistered) MSBuildLocator.RegisterDefaults();
        return await LoadAsync(projectPath, cancel);
    }

    // Separate so that no MSBuild type is loaded before the locator has registered one.
    private static async Task<LogicProject> LoadAsync(string projectPath, CancellationToken cancel)
    {
        using var workspace = MSBuildWorkspace.Create();
        var project = await workspace.OpenProjectAsync(projectPath, cancellationToken: cancel);
        var compilation = await project.GetCompilationAsync(cancel) ?? throw new InvalidOperationException("The project could not be compiled.");
        return new LogicProject { ProjectPath = projectPath, Compilation = compilation, Scenes = SceneLogicExtractor.FindScenes(compilation) };
    }
}
