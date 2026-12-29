using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Rendering;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Tests;

public class DemoSceneGraphTests
{
    private static readonly ViewOptions Open = new() { ExpandDepth = 6 };

    private static IEnumerable<string> Scenes => Sources.DemoScenes;

    // The promise the tool rests on: what it leaves out of the picture it still knows about.
    [TestCaseSource(nameof(Scenes))]
    public void EveryStatementIsAccountedFor(string name)
    {
        var scene = Sources.Demo.Extract(name);
        var bodies = scene.Logic.Methods.Values.Select(m => m.Source).Concat(scene.Logic.Events.Where(e => e.Kind is TriggerKind.Start or TriggerKind.Frame).Select(e => e.Source))
            .Select(s => (s.FilePath, s.StartLine, s.EndLine)).ToHashSet();
        var missing = new List<string>();
        foreach (var tree in Sources.Demo.Compilation.SyntaxTrees)
            foreach (var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => bodies.Contains(Place(m))))
                foreach (var statement in method.DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax).OfType<StatementSyntax>())
                {
                    if (statement is BlockSyntax or EmptyStatementSyntax or LocalFunctionStatementSyntax or TryStatementSyntax or UsingStatementSyntax) continue;
                    if (statement is BreakStatementSyntax && statement.Parent is SwitchSectionSyntax) continue;
                    bool known = scene.Sites.ContainsKey(statement) || statement.DescendantNodes().Any(scene.Sites.ContainsKey)
                        || statement.Ancestors().OfType<IfStatementSyntax>().FirstOrDefault() is { } guard && scene.Sites.ContainsKey(guard) && statement is ReturnStatementSyntax or ContinueStatementSyntax or BreakStatementSyntax;
                    if (!known) missing.Add($"{Path.GetFileName(tree.FilePath)}:{statement.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {statement.ToString().Split('\n')[0]}");
                }
        Assert.That(missing, Is.Empty);

        static (string, int, int) Place(SyntaxNode node)
        {
            var span = node.GetLocation().GetLineSpan();
            return (node.SyntaxTree.FilePath, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1);
        }
    }

    [TestCaseSource(nameof(Scenes))]
    public void EveryStepPointsAtItsOwnCode(string name)
    {
        var logic = Sources.Demo.Extract(name).Logic;
        foreach (var step in logic.Bodies.SelectMany(b => b.Descendants()))
        {
            var lines = Sources.Demo.Compilation.SyntaxTrees.Single(t => t.FilePath == step.Source.FilePath).ToString().Split('\n');
            Assert.That(lines[step.Source.StartLine - 1], Does.Contain(step.Source.Code.Split('\n')[0].TrimEnd('\r')));
        }
    }

    [TestCaseSource(nameof(Scenes))]
    public void NothingOverlapsInAnyView(string name)
    {
        var logic = Sources.Demo.Extract(name).Logic;
        var views = new List<GraphView> { OverviewBuilder.Build(logic, new ViewOptions()), FlowBuilder.Everything(logic, new ViewOptions()) };
        if (logic.StepCount < 300) views.Add(FlowBuilder.Everything(logic, Open with { ShowCode = true, ShowLooks = true }));
        views.AddRange(OverviewBuilder.Areas(logic).Select(a => OverviewBuilder.Area(logic, a, new ViewOptions())));
        foreach (var view in views)
        {
            Assert.That(view.Nodes.Select(n => n.Id), Is.Unique);
            for (int i = 0; i < view.Nodes.Count; i++)
                for (int j = i + 1; j < view.Nodes.Count; j++)
                    Assert.That(view.Nodes[i].Bounds.IntersectsWith(view.Nodes[j].Bounds), Is.False, $"{view.Nodes[i].Id} over {view.Nodes[j].Id}");
        }
    }

    [TestCaseSource(nameof(Scenes))]
    public void NoKeyIsNamedForMoreThanTheTwoThatCanShareIt(string name)
    {
        var titles = Sources.Demo.Extract(name).Logic.Events.Where(e => e.Kind == TriggerKind.Key).Select(e => e.Title).ToList();

        Assert.That(titles.Where(t => t.Split(" / ").Length > 2 || t.StartsWith('"')), Is.Empty);
    }

    [Test]
    public void VoidSiegePhasesMatchTheGameAsWritten()
    {
        var machine = Sources.Demo.Extract("SceneVoidSiege").Logic.Machines.Single();

        Assert.That(machine.Initial, Is.EqualTo("Ready"));
        Assert.That(machine.Transitions.Select(t => (t.From, t.To)).Distinct(), Is.EquivalentTo(new[]
        {
            ("Ready", "Combat"), ("Combat", "Upgrade"), ("Combat", "Victory"), ("Combat", "Defeat"), ("Upgrade", "Combat")
        }));
    }

    [Test]
    public void OnlyAcceptingAQuestMovesTheFirstQuestForward()
    {
        var quest = Sources.Demo.Extract("SceneEmberbrook").Logic.Machines.Single(m => m.Name == "Quest stage");

        Assert.That(quest.Transitions.Where(t => t.From != null).Select(t => (t.From, t.To, t.Trigger)).Distinct(),
            Is.EquivalentTo(new[] { ("Stage 0", "Stage 1", "Accept / turn in quest"), ("Stage 1", "Stage 2", "Accept / turn in quest") }));
    }

    [Test]
    public void ALargeSceneIsSummarisedByAreaInsteadOfOneCardPerBehaviour()
    {
        var logic = Sources.Demo.Extract("SceneEmberbrook").Logic;
        var view = OverviewBuilder.Build(logic, new ViewOptions());

        Assert.That(view.Nodes.Count, Is.LessThan(40));
        Assert.That(view.Nodes.SelectMany(n => n.Rows).Select(r => r.Target).OfType<string>(), Is.SupersetOf(logic.Methods.Values.Where(m => !m.IsCosmetic).Select(m => m.Id)));
    }

    [Test]
    public void AddingAStepLeavesEverythingBeforeItInPlace()
    {
        const string members = "private int score; private int lives;";
        var before = Flow("score++; if (score > 3) lives--;");
        var after = Flow("score++; if (score > 3) lives--; if (lives == 0) score = 0;");

        foreach (var node in before.Nodes.Where(n => n.Style != NodeStyle.Event))
            Assert.That(after.Nodes.Single(n => n.Id == node.Id).Bounds, Is.EqualTo(node.Bounds));

        GraphView Flow(string body)
        {
            var logic = Sources.Update(body, members);
            return FlowBuilder.Event(logic, logic.Events.Single(e => e.Id == "frame"), new ViewOptions());
        }
    }

    [Test]
    public void AGraphCanBePaintedWithoutADisplay()
    {
        var logic = Sources.Demo.Extract("ScenePong").Logic;
        using var bitmap = GraphPainter.ToBitmap(OverviewBuilder.Build(logic, new ViewOptions()), 0.5f);

        Assert.That(bitmap.Pixels.Distinct().Count(), Is.GreaterThan(20));
    }
}
