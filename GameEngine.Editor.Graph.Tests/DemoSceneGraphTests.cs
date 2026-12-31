using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Rendering;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Tests;

[Parallelizable(ParallelScope.All)]
public class DemoSceneGraphTests
{
    private static readonly ViewOptions Open = new() { ExpandDepth = 6 };

    private static IEnumerable<string> Scenes => Sources.DemoScenes;

    // The promise the tool rests on: whatever the code changes, some step owns up to it. The
    // changes are found here by plain syntax, not by asking the reader what it thinks matters.
    [TestCaseSource(nameof(Scenes))]
    public void EveryChangeInReachableCodeHasAStep(string name)
    {
        var scene = Sources.Demo.Extract(name);
        var steps = scene.Logic.Bodies.SelectMany(b => b.Descendants()).Where(s => s is ActionStep or DecisionStep { Branches: [{ IsSafety: true }] } or DecisionStep).ToLookup(s => s.Source.FilePath);
        var bodies = scene.Logic.Methods.Values.Select(m => m.Source).Concat(scene.Logic.Events.Where(e => e.Kind is TriggerKind.Start or TriggerKind.Frame).Select(e => e.Source))
            .Select(s => (s.FilePath, s.StartLine, s.EndLine)).ToHashSet();
        var missing = new List<string>();
        foreach (var tree in Sources.Demo.Compilation.SyntaxTrees)
        {
            var model = Sources.Demo.Compilation.GetSemanticModel(tree);
            foreach (var method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => bodies.Contains(Place(m))))
                foreach (var node in method.DescendantNodes().Where(n => Changes(n, model)))
                {
                    var statement = node.FirstAncestorOrSelf<StatementSyntax>()!;
                    // Inside a helper read at its callers, the callers' own steps stand for it.
                    if (steps[tree.FilePath].Any(s => s.Source.Start <= node.SpanStart && s.Source.Start + s.Source.Code.Length >= node.Span.End
                        && (s is ActionStep || s.Source.Start >= statement.SpanStart))) continue;
                    missing.Add($"{Path.GetFileName(tree.FilePath)}:{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {node.ToString().Split('\n')[0]}");
                }
        }
        Assert.That(missing, Is.Empty);

        static bool Changes(SyntaxNode node, SemanticModel model) => node switch
        {
            AssignmentExpressionSyntax a => model.GetSymbolInfo(a.Left).Symbol is IFieldSymbol or IPropertySymbol && a.Parent is not InitializerExpressionSyntax,
            PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p => model.GetSymbolInfo(p.Operand).Symbol is IFieldSymbol or IPropertySymbol,
            PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p => model.GetSymbolInfo(p.Operand).Symbol is IFieldSymbol or IPropertySymbol,
            InvocationExpressionSyntax i => model.GetSymbolInfo(i).Symbol is IMethodSymbol { ReturnsVoid: true },
            _ => false
        };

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

    private static void NothingRunsOverTheEdge(GraphNode node)
    {
        float room = node.Bounds.Width - GraphMetrics.Padding * 2;
        foreach (var line in node.TitleLines) Assert.That(GraphMetrics.TitleFont.MeasureText(line), Is.LessThanOrEqualTo(room), line);
        foreach (var row in node.Rows)
        {
            var font = row.Kind is RowKind.Code or RowKind.Detail ? GraphMetrics.CodeFont : GraphMetrics.TextFont;
            foreach (var line in row.Lines) Assert.That(GraphMetrics.ChipWidth + row.Indent + font.MeasureText(line), Is.LessThanOrEqualTo(room + 1), line);
        }
    }

    // As in the template's first scene, where the call ran out of its card.
    [Test]
    public void ACallThatIsWiderThanItsCardIsBrokenAtItsDots()
    {
        const string call = "LevelManager.LoadLevelIntoScene(\"levels/level1.json\", entityManager, assets)";
        var lines = GraphMetrics.Wrap(call, GraphMetrics.CodeFont, 200);

        Assert.That(string.Concat(lines).Replace(" ", ""), Is.EqualTo(call.Replace(" ", "")), "nothing of it is lost");
        Assert.That(lines[0], Does.EndWith("."));
        Assert.That(lines.Select(l => GraphMetrics.CodeFont.MeasureText(l)), Is.All.LessThanOrEqualTo(200));
        Assert.That(GraphMetrics.Wrap(new string('W', 90), GraphMetrics.TextFont, 100, 2).Select(l => GraphMetrics.TextFont.MeasureText(l)), Is.All.LessThanOrEqualTo(100).And.Exactly(2).Items);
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
            foreach (var node in view.Nodes) NothingRunsOverTheEdge(node);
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

        Assert.That(view.Nodes.Count, Is.LessThan(48));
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

    [Test]
    public void AnOverviewAlwaysSaysWhoTouchedWhom()
    {
        var card = OverviewBuilder.Build(Sources.Demo.Extract("SceneVoidSalvage").Logic, new ViewOptions()).Nodes.Single(n => n.Title == "When things touch");
        var leads = card.Rows.Select(r => r.Lead).OfType<string>().ToList();

        Assert.That(leads, Is.Not.Empty);
        Assert.That(leads, Has.All.StartsWith("if player hits raider, with neither gone yet"));
        Assert.That(leads[^1], Does.Contain("yet, … then if").And.EndWith("then if hull ≤ 0"));
    }
}
