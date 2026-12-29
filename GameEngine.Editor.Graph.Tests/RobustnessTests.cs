using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace GameEngine.Editor.Graph.Tests;

[Parallelizable(ParallelScope.All)]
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
