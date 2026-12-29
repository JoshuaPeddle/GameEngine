using System.Runtime.CompilerServices;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GameEngine.Editor.Graph.Tests;

internal static class Sources
{
    private static readonly Lazy<LogicProject> LazyDemo = new(OpenDemo);

    public static LogicProject Demo => LazyDemo.Value;

    public static IEnumerable<string> DemoScenes => Demo.Scenes.Select(s => s.Name);

    private static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    // Opened through MSBuild, as the tool does it, because the demo relies on a source generator.
    private static LogicProject OpenDemo() =>
        Task.Run(() => LogicProject.OpenAsync(Path.Combine(Root(), "GameEngine.Demo", "GameEngine.Demo.csproj"))).GetAwaiter().GetResult();

    public static IReadOnlyList<MetadataReference> References { get; } = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
        .Where(p => Path.GetFileNameWithoutExtension(p) != "GameEngine.Demo").Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();

    private static CSharpCompilation Compile(IEnumerable<SyntaxTree> trees, string name)
    {
        var compilation = CSharpCompilation.Create(name, trees, References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.That(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error), Is.Empty);
        return compilation;
    }

    public static (Compilation Compilation, ExtractedScene Scene) Scene(string members, string outside = "", string from = "Scene")
    {
        var compilation = Compile([CSharpSyntaxTree.ParseText($$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using GameEngine.Core;
            using GameEngine.Core.Components;
            using GameEngine.Core.Systems;
            {{outside}}
            public class Probe : {{from}}
            {
            {{members}}
            }
            """, path: "Probe.cs")], "Probe");
        return (compilation, SceneLogicExtractor.Extract(compilation, SceneLogicExtractor.FindScenes(compilation).Single(s => s.Name == "Probe")));
    }

    public const string EmptyInitialize = "public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset) { }";

    public static SceneLogic Update(string body, string members = "", string outside = "") => Scene($$"""
        {{EmptyInitialize}}
        {{members}}
        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
        {{body}}
        }
        """, outside).Scene.Logic;

    public static IEnumerable<LogicStep> Frame(this SceneLogic scene) => scene.Events.Single(e => e.Id == "frame").Body.Descendants();

    public static IEnumerable<string> Texts(this IEnumerable<LogicStep> steps) => steps.OfType<ActionStep>().Where(s => s.Kind != StepKind.Detail).Select(s => s.Text);
}
