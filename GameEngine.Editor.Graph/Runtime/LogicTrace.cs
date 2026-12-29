using System.Reflection;
using System.Runtime.Loader;
using GameEngine.Core;
using GameEngine.Editor.Graph.Extraction;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Runtime;

// A scene compiled from a copy of its code that counts every step the graph shows. The counters
// go into the compilation only: nothing on disk changes and the engine needs no hook.
public sealed class TracedScene
{
    private readonly byte[] image;
    private readonly Compilation compilation;
    private readonly string sceneName;

    private TracedScene(byte[] image, Compilation compilation, string sceneName, IReadOnlySet<int> unmeasured)
    {
        this.image = image;
        this.compilation = compilation;
        this.sceneName = sceneName;
        Unmeasured = unmeasured;
    }

    // Steps whose runs cannot be counted, so the graph can say so instead of showing zero.
    public IReadOnlySet<int> Unmeasured { get; }

    public LogicTrace Start()
    {
        var context = new GameLoadContext(compilation);
        try
        {
            using var stream = new MemoryStream(image);
            var assembly = context.LoadFromStream(stream);
            var probe = assembly.GetType(Instrumenter.Probe)!;
            string store = Directory.CreateTempSubdirectory("scene-logic-").FullName;
            probe.GetField("Store")!.SetValue(null, store);
            var counts = (int[])probe.GetField("Counts")!.GetValue(null)!;
            return new LogicTrace(context, probe, counts, assembly.GetType(sceneName) ?? throw new TraceException($"{sceneName} is missing from the traced build."), store, Unmeasured);
        }
        catch
        {
            context.Unload();
            throw;
        }
    }

    public static TracedScene Compile(Compilation compilation, ExtractedScene scene, string contentFolder, CancellationToken cancel = default)
    {
        var options = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        if (Sandbox.Escapes(compilation, cancel) is { Count: > 0 } escapes)
            throw new TraceException("Play is off for this game because it uses " + string.Join(", ", escapes) + ", which cannot be kept away from real data.");
        var traced = Quiet(compilation);
        var unmeasured = new HashSet<int>(scene.Logic.SharedSites);
        var sites = scene.Sites.ToLookup(s => s.Key.Node.SyntaxTree);
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancel.ThrowIfCancellationRequested();
            var writer = new Instrumenter(sites[tree].ToDictionary(p => p.Key, p => p.Value), compilation.GetSemanticModel(tree));
            var root = writer.Visit(tree.GetRoot(cancel))!;
            unmeasured.UnionWith(writer.Unmeasured);
            if (root != tree.GetRoot(cancel)) traced = traced.ReplaceSyntaxTree(tree, CSharpSyntaxTree.Create((CSharpSyntaxNode)root, options, tree.FilePath, System.Text.Encoding.UTF8));
        }
        traced = traced.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Instrumenter.Source(Math.Max(1, scene.Sites.Count), contentFolder), options, cancellationToken: cancel));
        using var image = new MemoryStream();
        var emitted = traced.Emit(image, cancellationToken: cancel);
        if (!emitted.Success)
        {
            var problem = emitted.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
            var place = problem.Location.GetLineSpan();
            throw new TraceException($"The game cannot be played until its code compiles. First problem: {problem.GetMessage()} ({Path.GetFileName(place.Path)}:{place.StartLinePosition.Line + 1})");
        }
        return new TracedScene(image.ToArray(), compilation, scene.Logic.FullName, unmeasured);
    }

    private static Compilation Quiet(Compilation compilation) => compilation.WithOptions(((CSharpCompilationOptions)compilation.Options)
        .WithGeneralDiagnosticOption(ReportDiagnostic.Default).WithSpecificDiagnosticOptions([]).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

    // The game shares this process's engine and UI assemblies; anything else it needs is loaded
    // from where the compilation found it.
    private sealed class GameLoadContext(Compilation compilation) : AssemblyLoadContext("logic trace", isCollectible: true)
    {
        private readonly Dictionary<string, string> paths = compilation.References.OfType<PortableExecutableReference>()
            .Where(r => r.FilePath != null).GroupBy(r => Path.GetFileNameWithoutExtension(r.FilePath!)).ToDictionary(g => g.Key, g => g.First().FilePath!, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Compilation> projects = compilation.References.OfType<CompilationReference>()
            .GroupBy(r => r.Compilation.AssemblyName ?? "").ToDictionary(g => g.Key, g => g.First().Compilation, StringComparer.OrdinalIgnoreCase);

        protected override Assembly? Load(AssemblyName name)
        {
            try { return Default.LoadFromAssemblyName(name); }
            catch (Exception missing) when (missing is FileNotFoundException or FileLoadException) { }
            if (name.Name == null) return null;
            if (projects.TryGetValue(name.Name, out var project))
            {
                using var image = new MemoryStream();
                if (Quiet(project).Emit(image).Success) { image.Position = 0; return LoadFromStream(image); }
            }
            return paths.TryGetValue(name.Name, out var path) && !path.Contains($"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? LoadFromAssemblyPath(path) : null;
        }
    }
}

public sealed class TraceException(string message) : Exception(message);

public sealed class LogicTrace : IDisposable
{
    private readonly AssemblyLoadContext context;
    private readonly FieldInfo current;
    private readonly int[] counts;
    private readonly Type sceneType;
    private bool disposed;

    internal LogicTrace(AssemblyLoadContext context, Type probe, int[] counts, Type sceneType, string store, IReadOnlySet<int> unmeasured)
    {
        this.context = context;
        current = probe.GetField("Current")!;
        this.counts = counts;
        this.sceneType = sceneType;
        Store = store;
        Unmeasured = unmeasured;
    }

    // Written by the engine thread and read by the view. A stale read only delays a highlight.
    public ReadOnlySpan<int> Counts => counts;
    public IReadOnlySet<int> Unmeasured { get; }

    // The scene playing now: a game can restart itself or move on to another scene.
    public Scene? Current => current.GetValue(null) as Scene;
    public bool IsOnTracedScene => Current?.GetType() == sceneType;

    // Where the game's own files go while it is traced. Deleted with the trace.
    public string Store { get; }

    public Scene CreateScene() => (Scene)Activator.CreateInstance(sceneType)!;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        context.Unload();
        try { Directory.Delete(Store, recursive: true); }
        catch (Exception left) when (left is IOException or UnauthorizedAccessException) { }
    }
}
