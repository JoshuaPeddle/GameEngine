using System.Reflection;
using System.Text.Json.Nodes;
using GameEngine.Editor.Graph.Extraction;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GameEngine.Editor.Graph.Runtime;

public sealed class TraceException(string message) : Exception(message);

// A game compiled from a copy of its code that counts every step the graph shows. Nothing on
// disk changes and the engine needs no hook.
public sealed class TracedScene
{
    private readonly Compilation compilation;
    private readonly IReadOnlyList<(string Name, byte[] Image)> projects;

    private TracedScene(Compilation compilation, byte[] image, IReadOnlyList<(string, byte[])> projects, ExtractedScene scene, string contentFolder, IReadOnlySet<int> unmeasured)
    {
        this.compilation = compilation;
        Image = image;
        this.projects = projects;
        Scene = scene;
        ContentFolder = contentFolder;
        Unmeasured = unmeasured;
    }

    internal byte[] Image { get; }

    // How many counters the build carries.
    public int Counters { get; private init; }

    public ExtractedScene Scene { get; }
    public string ContentFolder { get; }

    // Steps whose runs cannot be counted, so the graph can say so instead of showing zero.
    public IReadOnlySet<int> Unmeasured { get; }

    // Starts the game in a process of its own.
    public Task<PlayedScene> StartAsync(int width, int height, CancellationToken cancel = default, bool allowRealSaves = false) => PlayedScene.StartAsync(this, width, height, allowRealSaves, cancel);

    public static TracedScene Compile(Compilation compilation, ExtractedScene scene, string contentFolder, CancellationToken cancel = default)
    {
        var (counted, unmeasured) = Rewrite(compilation, scene, cancel);
        return Build(compilation, counted, scene, contentFolder, unmeasured, Math.Max(1, scene.Sites.Count), cancel);
    }

    internal static (Compilation Compilation, IReadOnlySet<int> Unmeasured) Rewrite(Compilation compilation, ExtractedScene scene, CancellationToken cancel = default)
    {
        var options = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        var traced = compilation;
        var unmeasured = new HashSet<int>(scene.Logic.SharedSites);
        var sites = scene.Sites.ToLookup(s => s.Key.Node.SyntaxTree);
        foreach (var tree in compilation.SyntaxTrees.Where(sites.Contains))
        {
            cancel.ThrowIfCancellationRequested();
            var writer = new Instrumenter(sites[tree].ToDictionary(p => p.Key, p => p.Value), compilation.GetSemanticModel(tree));
            var before = tree.GetRoot(cancel);
            var root = writer.Visit(before)!;
            unmeasured.UnionWith(writer.Unmeasured);
            if (root == before) continue;
            // The rule that keeps tracing honest: counters go in, and nothing of the game changes.
            if (Instrumenter.Difference(before, root) is { } changed) throw new TraceException($"The counters would have changed the game near \"{changed}\" in {Path.GetFileName(tree.FilePath)}, so it was not played.");
            traced = traced.ReplaceSyntaxTree(tree, CSharpSyntaxTree.Create((CSharpSyntaxNode)root, options, tree.FilePath, System.Text.Encoding.UTF8));
        }
        return (traced.AddSyntaxTrees(CSharpSyntaxTree.ParseText(Instrumenter.Source(Math.Max(1, scene.Sites.Count)), options, cancellationToken: cancel)), unmeasured);
    }

    // The game exactly as written, to compare a traced run with.
    internal static TracedScene Untraced(Compilation compilation, ExtractedScene scene, string contentFolder, int counters = 0) => Build(compilation, compilation, scene, contentFolder, new HashSet<int>(), counters, default);

    private static TracedScene Build(Compilation original, Compilation built, ExtractedScene scene, string contentFolder, IReadOnlySet<int> unmeasured, int counters, CancellationToken cancel)
    {
        var projects = original.References.OfType<CompilationReference>().Select(r => (r.Compilation.AssemblyName ?? "project", Emit(r.Compilation, cancel))).ToList();
        return new TracedScene(original, Emit(built, cancel), projects, scene, contentFolder, unmeasured) { Counters = counters };
    }

    private static byte[] Emit(Compilation compilation, CancellationToken cancel)
    {
        using var image = new MemoryStream();
        var quiet = compilation.WithOptions(((CSharpCompilationOptions)compilation.Options).WithGeneralDiagnosticOption(ReportDiagnostic.Default).WithSpecificDiagnosticOptions([]).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
        var emitted = quiet.Emit(image, cancellationToken: cancel);
        if (emitted.Success) return image.ToArray();
        var problem = emitted.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        var place = problem.Location.GetLineSpan();
        throw new TraceException($"The game cannot be played until its code compiles. First problem: {problem.GetMessage()} ({Path.GetFileName(place.Path)}:{place.StartLinePosition.Line + 1})");
    }

    // Lays the game out the way a build does: its assembly, the projects it uses, a copy of its
    // content, and a list of the packages it was compiled with. Returns the assembly's path.
    internal string WriteTo(string folder, CancellationToken cancel)
    {
        CopyContent(ContentFolder, folder, cancel);
        string assembly = Path.Combine(folder, (compilation.AssemblyName ?? "game") + ".dll");
        File.WriteAllBytes(assembly, Image);
        foreach (var (name, project) in projects) File.WriteAllBytes(Path.Combine(folder, name + ".dll"), project);
        File.WriteAllText(Path.ChangeExtension(assembly, ".deps.json"), Dependencies().ToJsonString());
        return assembly;
    }

    private static readonly HashSet<string> NotContent = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", ".idea", ".vscode", "node_modules" };

    // The game gets its own copy, so that writing next to its content cannot touch the project.
    private static void CopyContent(string from, string to, CancellationToken cancel)
    {
        Directory.CreateDirectory(to);
        if (!Directory.Exists(from)) return;
        foreach (var file in new DirectoryInfo(from).EnumerateFiles())
        {
            cancel.ThrowIfCancellationRequested();
            if (file.LinkTarget == null && file.Extension is not (".cs" or ".csproj" or ".sln" or ".slnx" or ".user" or ".dll")) file.CopyTo(Path.Combine(to, file.Name), overwrite: true);
        }
        foreach (var inner in new DirectoryInfo(from).EnumerateDirectories())
            if (inner.LinkTarget == null && !NotContent.Contains(inner.Name)) CopyContent(inner.FullName, Path.Combine(to, inner.Name), cancel);
    }

    // The same shape as a build's deps.json, with full paths, for the worker's load context.
    private JsonObject Dependencies()
    {
        var managed = new JsonObject();
        var native = new JsonObject();
        string framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        foreach (var path in compilation.References.OfType<PortableExecutableReference>().Concat(compilation.References.OfType<CompilationReference>().SelectMany(r => r.Compilation.References.OfType<PortableExecutableReference>())).Select(r => r.FilePath).OfType<string>().Distinct())
            if (!path.StartsWith(framework, StringComparison.Ordinal) && !path.Contains("Microsoft.NETCore.App.Ref", StringComparison.Ordinal) && Runnable(path) is { } real) managed[real] = new JsonObject();

        string restored = Path.Combine(ContentFolder, "obj", "project.assets.json");
        if (File.Exists(restored) && JsonNode.Parse(File.ReadAllText(restored)) is JsonObject assets)
        {
            var folders = (assets["packageFolders"] as JsonObject)?.Select(p => p.Key).ToList() ?? [];
            foreach (var library in (assets["targets"] as JsonObject)?.SelectMany(t => (t.Value as JsonObject)?.ToList() ?? []) ?? [])
                foreach (var asset in (library.Value?["runtimeTargets"] as JsonObject)?.ToList() ?? [])
                    if ((string?)asset.Value?["assetType"] == "native" && folders.Select(f => Path.GetFullPath(Path.Combine(f, library.Key.ToLowerInvariant(), asset.Key))).FirstOrDefault(File.Exists) is { } file)
                        native[file] = new JsonObject { ["assetType"] = "native", ["rid"] = (string?)asset.Value["rid"] };
        }
        // What this program itself draws with, for a game whose packages do not say.
        foreach (var file in ((AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string) ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(d => Directory.Exists(d) && !d.StartsWith(framework, StringComparison.Ordinal)).SelectMany(d => Directory.EnumerateFiles(d, "*Sharp*")).Where(f => Path.GetExtension(f) is ".dylib" or ".so" || Path.GetFileName(f).StartsWith("lib", StringComparison.Ordinal)))
            native.TryAdd(file, new JsonObject { ["assetType"] = "native", ["rid"] = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux" });
        return new JsonObject { ["targets"] = new JsonObject { ["game"] = new JsonObject { ["files"] = new JsonObject { ["runtime"] = managed, ["runtimeTargets"] = native } } } };
    }

    // A compiler is often given a reference assembly, which has no code in it to run.
    private static string? Runnable(string path)
    {
        string mark = $"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}";
        int at = path.LastIndexOf(mark, StringComparison.Ordinal);
        if (at < 0) return File.Exists(path) ? path : null;
        string rest = path[(at + mark.Length)..];
        return new[] { Path.Combine(path[..at], rest), Path.Combine(path[..at], "lib", rest) }.FirstOrDefault(File.Exists);
    }
}
