using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GameEngine.Editor.Graph.Tests;

public class RobustnessTests
{
    // Code being typed is cut off somewhere. Every cut must give a graph, never an exception.
    [TestCase("SceneSnake")]
    [TestCase("SceneVoidSiege")]
    [TestCase("SceneAstralRelay")]
    public void HalfTypedCodeAlwaysGivesAGraph(string name)
    {
        var original = Sources.Demo.Scenes.Single(s => s.Name == name).DeclaringSyntaxReferences[0].SyntaxTree;
        string text = original.ToString();
        int from = text.IndexOf("Initialize(", StringComparison.Ordinal);
        for (int i = 0; i < 40; i++)
        {
            int cut = from + (text.Length - from) * i / 40;
            var edited = Sources.Demo.Compilation.ReplaceSyntaxTree(original, CSharpSyntaxTree.ParseText(text[..cut], (CSharpParseOptions)original.Options, original.FilePath));
            foreach (var scene in SceneLogicExtractor.FindScenes(edited).Where(s => s.Name == name))
            {
                var logic = SceneLogicExtractor.Extract(edited, scene).Logic;
                Assert.That(logic.ErrorCount, Is.GreaterThan(0));
                OverviewBuilder.Build(logic, new ViewOptions());
                FlowBuilder.Everything(logic, new ViewOptions { ShowCode = true, ExpandDepth = 3 });
            }
        }
    }

    [TestCase("entities.CreateEntity(); score++;")]
    [TestCase("audio.Play( ; score++;")]
    [TestCase("if ( ) score++;")]
    [TestCase("score = ; score++;")]
    [TestCase("switch (score) { case : score++; break; }")]
    [TestCase("Missing(score); score++;")]
    [TestCase("foreach (var x in ) score++;")]
    public void BrokenStatementsDoNotHideTheOnesAfterThem(string body)
    {
        var tree = CSharpSyntaxTree.ParseText($$"""
            using System; using GameEngine.Core; using GameEngine.Core.Systems;
            public class Probe : Scene
            {
                private int score;
                {{Sources.EmptyInitialize}}
                public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { {{body}} }
            }
            """, path: "Probe.cs");
        var compilation = CSharpCompilation.Create("Probe", [tree], Sources.References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var logic = SceneLogicExtractor.Extract(compilation, SceneLogicExtractor.FindScenes(compilation).Single()).Logic;

        Assert.That(logic.Frame().Texts(), Does.Contain("Score +1"));
        Assert.That(logic.ErrorCount, Is.GreaterThan(0));
    }

    [Test]
    public void ReadingCanBeCancelled()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.That(() => Sources.Demo.Extract("SceneEmberbrook", cancel.Token), Throws.InstanceOf<OperationCanceledException>());
    }

    [Test]
    public async Task TheSameCodeIsReadOnce()
    {
        var workspace = new LogicWorkspace();
        var first = await workspace.ReadAsync(Sources.Demo, "ScenePong");
        var second = await workspace.ReadAsync(Sources.Demo, "ScenePong");

        Assert.That(second.Value, Is.SameAs(first.Value));
    }

    [Test]
    public async Task ACancelledReadDoesNotSpoilTheNextOne()
    {
        var workspace = new LogicWorkspace();
        using var cancel = new CancellationTokenSource();
        var abandoned = workspace.ReadAsync(Sources.Demo, "SceneEmberbrook", cancel.Token);
        await cancel.CancelAsync();
        Assert.That(async () => await abandoned, Throws.InstanceOf<OperationCanceledException>());

        Assert.That((await workspace.ReadAsync(Sources.Demo, "SceneEmberbrook")).Value, Is.Not.Null);
    }
}

public class SandboxTests
{
    private const string Saver = """
        public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset) { }
        public string Folder = "";
        public string? Read;
        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
        {
            string path = System.IO.Path.Combine(Folder, "save.txt");
            Read = System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null;
            System.IO.File.WriteAllText(path, "played");
        }
        """;

    [Test]
    public void PlayingNeverReadsOrWritesTheRealSave()
    {
        string real = Directory.CreateTempSubdirectory("real-save-").FullName;
        File.WriteAllText(Path.Combine(real, "save.txt"), "mine");
        try
        {
            var (compilation, extracted) = Sources.Scene(Saver);
            using var trace = TracedScene.Compile(compilation, extracted, Path.GetTempPath() + "no-content").Start();
            var scene = trace.CreateScene();
            scene.GetType().GetField("Folder")!.SetValue(scene, real);
            scene.Update(null!, null!, 0);
            Assert.That(scene.GetType().GetField("Read")!.GetValue(scene), Is.Null);
            scene.Update(null!, null!, 0);
            Assert.That(scene.GetType().GetField("Read")!.GetValue(scene), Is.EqualTo("played"));
            Assert.That(File.ReadAllText(Path.Combine(real, "save.txt")), Is.EqualTo("mine"));
            string store = trace.Store;
            trace.Dispose();
            Assert.That(Directory.Exists(store), Is.False);
        }
        finally { Directory.Delete(real, recursive: true); }
    }

    [TestCase("System.Diagnostics.Process.Start(\"open\");", "Process")]
    [TestCase("new System.Net.Http.HttpClient();", "HttpClient")]
    [TestCase("Func<string, string> read = System.IO.File.ReadAllText; read(\"x\");", "File.ReadAllText")]
    public void AGameThatReachesOutsideIsNotPlayed(string code, string named)
    {
        var (compilation, extracted) = Sources.Scene(Sources.EmptyInitialize + " public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { " + code + " }");

        Assert.That(() => TracedScene.Compile(compilation, extracted, Path.GetTempPath()), Throws.InstanceOf<TraceException>().With.Message.Contains(named));
    }

    [Test]
    public void EmberbrookSavesIntoTheTemporaryStore()
    {
        var extracted = Sources.Demo.Extract("SceneEmberbrook");
        using var trace = TracedScene.Compile(Sources.Demo.Compilation, extracted, Sources.Demo.Folder).Start();
        var type = trace.CreateScene().GetType().Assembly.GetType("GameEngine.Demo.Emberbrook.EmberbrookFileSaveStore")!;
        var store = type.GetMethod("Default")!.Invoke(null, null)!;
        var world = Activator.CreateInstance(type.Assembly.GetType("GameEngine.Demo.Emberbrook.EmberbrookWorld")!)!;
        string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameEngine", "Emberbrook", "save.json");
        var before = File.Exists(real) ? File.GetLastWriteTimeUtc(real) : (DateTime?)null;

        type.GetMethod("Write")!.Invoke(store, [world.GetType().GetMethod("Capture")!.Invoke(world, null)]);

        Assert.That(Directory.EnumerateFiles(trace.Store, "save.json", SearchOption.AllDirectories).Count(), Is.EqualTo(1));
        Assert.That(File.Exists(real) ? File.GetLastWriteTimeUtc(real) : (DateTime?)null, Is.EqualTo(before));
    }
}
