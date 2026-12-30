using GameEngine.Editor.Graph.Extraction;
using Microsoft.Build.Locator;
using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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

    public ExtractedScene Extract(string sceneName, CancellationToken cancel = default)
    {
        var scene = Scenes.FirstOrDefault(s => s.Name == sceneName || s.ToDisplayString() == sceneName)
            ?? throw new ArgumentException($"No scene called '{sceneName}'. Scenes: {string.Join(", ", Scenes.Select(s => s.Name))}.", nameof(sceneName));
        return SceneLogicExtractor.Extract(Compilation, scene, cancel);
    }

    // The same game with some files as they are now. A file without text has been deleted; one the
    // game did not have is new. Null when none of it is news.
    public LogicProject? With(IReadOnlyDictionary<string, string?> files, CancellationToken cancel = default)
    {
        var compilation = Compilation;
        var options = compilation.SyntaxTrees.FirstOrDefault()?.Options as CSharpParseOptions;
        var trees = compilation.SyntaxTrees.Where(t => files.ContainsKey(t.FilePath)).ToDictionary(t => t.FilePath);
        foreach (var (path, text) in files)
        {
            cancel.ThrowIfCancellationRequested();
            if (!trees.TryGetValue(path, out var tree))
            {
                if (text != null) compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(text, options, path, System.Text.Encoding.UTF8, cancel));
            }
            else if (text == null) compilation = compilation.RemoveSyntaxTrees(tree);
            else if (tree.GetText(cancel) is var known && !(known.Length == text.Length && known.ToString() == text))
                compilation = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(text, (CSharpParseOptions)tree.Options, path, System.Text.Encoding.UTF8, cancel));
        }
        return ReferenceEquals(compilation, Compilation) ? null : From(ProjectPath, compilation, cancel);
    }

    // The scene to look at while someone works on a file: the one written in it, else the one on
    // screen when it uses the file, else the nearest scene that uses what is written there.
    public string? SceneFor(string filePath, SceneLogic? onScreen = null, CancellationToken cancel = default)
    {
        var written = Scenes.Where(s => s.DeclaringSyntaxReferences.Any(r => r.SyntaxTree.FilePath == filePath)).Select(s => s.Name).ToList();
        if (written.Count > 0) return onScreen != null && written.Contains(onScreen.Name) ? onScreen.Name : written[0];
        if (onScreen != null && onScreen.Bodies.SelectMany(b => b.Descendants()).Any(s => s.Source.FilePath == filePath)) return onScreen.Name;

        var names = new Dictionary<SyntaxTree, HashSet<string>>();
        var types = Compilation.SyntaxTrees.ToDictionary(t => t, t => t.GetRoot(cancel).DescendantNodes(n => n is not MemberDeclarationSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax).OfType<BaseTypeDeclarationSyntax>().Select(d => d.Identifier.Text).ToHashSet());
        var start = types.Keys.FirstOrDefault(t => t.FilePath == filePath);
        if (start == null) return null;
        var seen = new HashSet<SyntaxTree> { start };
        var ring = new List<SyntaxTree> { start };
        while (ring.Count > 0)
        {
            var wanted = ring.SelectMany(t => types[t]).ToHashSet();
            var next = types.Keys.Where(t => !seen.Contains(t) && Names(t).Overlaps(wanted)).ToList();
            if (Scenes.FirstOrDefault(s => s.DeclaringSyntaxReferences.Any(r => next.Contains(r.SyntaxTree))) is { } user) return user.Name;
            seen.UnionWith(next);
            ring = next;
        }
        return null;

        HashSet<string> Names(SyntaxTree tree)
        {
            cancel.ThrowIfCancellationRequested();
            return names.TryGetValue(tree, out var known) ? known : names[tree] = tree.GetRoot(cancel).DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.Text).ToHashSet();
        }
    }

    // For a host that already compiles the game as it is edited.
    public static LogicProject From(string projectPath, Compilation compilation, CancellationToken cancel = default) =>
        new() { ProjectPath = Path.GetFullPath(projectPath), Compilation = compilation, Scenes = SceneLogicExtractor.FindScenes(compilation, cancel) };

    public static async Task<LogicProject> OpenAsync(string projectPath, CancellationToken cancel = default)
    {
        projectPath = Path.GetFullPath(projectPath);
        if (!File.Exists(projectPath)) throw new FileNotFoundException("There is no project file at this path.", projectPath);
        Prepare();
        return await LoadAsync(projectPath, cancel);
    }

    // Finds the SDK, once per process. A host that also opens projects some other way calls this
    // on the thread it does that on, so that the two never register at the same moment.
    public static void Prepare()
    {
        if (!MSBuildLocator.IsRegistered) MSBuildLocator.RegisterDefaults();
    }

    // Separate so that no MSBuild type is loaded before the locator has registered one.
    private static async Task<LogicProject> LoadAsync(string projectPath, CancellationToken cancel)
    {
        using var workspace = MSBuildWorkspace.Create();
        var project = await workspace.OpenProjectAsync(projectPath, cancellationToken: cancel);
        var compilation = await project.GetCompilationAsync(cancel) ?? throw new InvalidOperationException("The project could not be compiled.");
        return From(projectPath, compilation, cancel);
    }
}
