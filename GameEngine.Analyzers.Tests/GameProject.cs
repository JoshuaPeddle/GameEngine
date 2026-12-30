using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace GameEngine.Analyzers.Tests;

/// <summary>A game of one source file, compiled in memory against the real engine and analyzed.</summary>
internal sealed class GameProject
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Linq;
        using GameEngine.Core;
        using GameEngine.Core.Components;
        using GameEngine.Core.Systems;
        using GameEngine.Core.Utils;
        using SkiaSharp;

        """;

    private static readonly ImmutableArray<DiagnosticAnalyzer> Analyzers =
        [new NameAnalyzer(), new InputAnalyzer(), new EntityLifetimeAnalyzer(), new FrameCostAnalyzer()];

    private static readonly MetadataReference[] References =
        [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => path.EndsWith(".dll", StringComparison.Ordinal))
            .Select(path => MetadataReference.CreateFromFile(path))];

    private readonly Dictionary<string, string> files = [];
    private readonly List<string> otherSources = [];
    private readonly List<MetadataReference> otherProjects = [];
    private readonly string source;

    private GameProject(string source) => this.source = Usings + source;

    public static GameProject Of(string source) => new(source);

    /// <summary>A scene with these members, and an Initialize if they include none.</summary>
    public static GameProject Scene(string members) => new($$"""
        public class CEnemy : Component { public int Health; }

        public class TestScene : Scene
        {
            private EntityManager entities = null!;
            private Entity player = null!;
            private double seconds;

            public override void Initialize(EntityManager entityManager, InputManager input, AudioSystem? audio, Action<Scene?> reset)
            {
                entities = entityManager;
                player = entities.CreateEntity("player").With<CInput>();
                Bind(input);
            }

            partial void Bind(InputManager input);
            {{members}}
        }
        """.Replace("public class TestScene", "public partial class TestScene", StringComparison.Ordinal));

    public GameProject WithFile(string path, string content)
    {
        files[path] = content;
        return this;
    }

    public GameProject WithSource(string other)
    {
        otherSources.Add(Usings + other);
        return this;
    }

    /// <summary>References another project that uses the engine.</summary>
    public GameProject WithProject(string other)
    {
        var built = CSharpCompilation.Create("Shared", [CSharpSyntaxTree.ParseText(Usings + other)], References, Options);
        using var image = new MemoryStream();
        var emitted = built.Emit(image);
        Assert.That(emitted.Success, Is.True, string.Join(Environment.NewLine, emitted.Diagnostics));
        otherProjects.Add(MetadataReference.CreateFromImage(image.ToArray()));
        return this;
    }

    public string[] Diagnose() => [.. Analyze(source).Select(diagnostic =>
        $"{diagnostic.Id}: {diagnostic.GetMessage()}")];

    public string TextUnder(string id) => Analyze(source).Single(diagnostic => diagnostic.Id == id) is { } found
        ? found.Location.SourceTree!.GetText().ToString(found.Location.SourceSpan) : string.Empty;

    /// <summary>The source after the only fix offered for the only warning, compiled again to be sure it still builds.</summary>
    public string Fix(CodeFixProvider provider)
    {
        var diagnostic = Analyze(source).Single();
        using var workspace = new AdhocWorkspace();
        var document = workspace.AddProject("Game", LanguageNames.CSharp)
            .WithMetadataReferences(References).WithCompilationOptions(Options)
            .AddDocument("Game.cs", SourceText.From(source));
        var actions = new List<CodeAction>();
        provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic.Location.SourceSpan, [diagnostic],
            (action, _) => actions.Add(action), default)).Wait();
        if (actions.Count == 0) return "no fix";

        var changed = actions.Single().GetOperationsAsync(default).Result.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        string text = changed.GetDocument(document.Id)!.GetTextAsync().Result.ToString();
        Assert.That(Analyze(text), Is.Empty, text);
        return text;
    }

    private static CSharpCompilationOptions Options =>
        new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);

    private ImmutableArray<Diagnostic> Analyze(string text)
    {
        var compilation = CSharpCompilation.Create("Game",
            [CSharpSyntaxTree.ParseText(text, path: "Game.cs"),
                .. otherSources.Select((other, index) => CSharpSyntaxTree.ParseText(other, path: $"Other{index}.cs"))],
            [.. References, .. otherProjects], Options);
        Assert.That(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, text);

        ImmutableArray<AdditionalText> additional = [.. files.Select(file => new InMemoryFile(file.Key, file.Value))];
        var found = compilation.WithAnalyzers(Analyzers, new AnalyzerOptions(additional)).GetAnalyzerDiagnosticsAsync().Result;
        return [.. found.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start)];
    }

    private sealed class InMemoryFile(string path, string content) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }
}
