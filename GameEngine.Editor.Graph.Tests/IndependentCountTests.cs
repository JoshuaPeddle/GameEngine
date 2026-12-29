using System.Text;
using GameEngine.Core;
using GameEngine.Core.Systems;
using GameEngine.Editor.Graph.Controls;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Tests;

// Counts the same run a second way: from what each step says it is and where, by editing the
// source as text. It shares no code with the tracer, so a step counted in the wrong place shows.
public class IndependentCountTests
{
    private static IEnumerable<string> Scenes => Sources.DemoScenes;

    private sealed record Expected(int Id, LogicStep Step, string Says, int Site);

    [TestCaseSource(nameof(Scenes))]
    public void EveryStepRanAsOftenAsItsCodeDid(string name)
    {
        var project = Repeatable();
        var scene = project.Extract(name);
        var expected = new List<Expected>();
        var edits = new Dictionary<SyntaxTree, List<Edit>>();
        foreach (var step in scene.Logic.Bodies.SelectMany(b => b.Descendants())) Mark(step);

        var counted = project.Compilation;
        foreach (var (tree, list) in edits)
            counted = counted.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(Apply(tree.ToString(), list), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8));
        counted = counted.AddSyntaxTrees(CSharpSyntaxTree.ParseText($$"""
            public static class SecondOpinion
            {
                public static readonly int[] Seen = new int[{{expected.Count + 1}}];
                public static void N(int id) => Seen[id]++;
                public static T V<T>(int id, T value) { Seen[id]++; return value; }
            }
            """, (CSharpParseOptions)counted.SyntaxTrees.First().Options));

        using var trace = TracedScene.Compile(project.Compilation, scene, project.Folder).Start();
        Play(trace);
        // The second build still needs its files kept apart, but none of the tracer's counters.
        using var other = TracedScene.Compile(counted, new ExtractedScene(scene.Logic, new Dictionary<SiteKey, int>()), project.Folder).Start();
        var second = Play(other);
        var seen = (int[])second.GetType().Assembly.GetType("SecondOpinion")!.GetField("Seen")!.GetValue(null)!;

        var wrong = expected.Where(e => !trace.Unmeasured.Contains(e.Site) || scene.Logic.SharedSites.Contains(e.Site)).Where(e => trace.Counts[e.Site] != seen[e.Id])
            .Select(e => $"{e.Step.Source} \"{e.Says}\": the graph says {trace.Counts[e.Site]}, the code ran {seen[e.Id]}").ToList();
        Assert.That(wrong, Is.Empty);
        int ran = expected.Count(e => seen[e.Id] > 0);
        TestContext.Out.WriteLine($"{expected.Count} steps compared, {ran} of them ran, {scene.Logic.Bodies.SelectMany(b => b.Descendants()).Count(s => s.Site < 0 || trace.Unmeasured.Contains(s.Site))} cannot be counted");

        void Mark(LogicStep step)
        {
            switch (step)
            {
                case ActionStep or StopStep: Before(step, step.Source, step.Site, step is ActionStep a ? a.Text : ((StopStep)step).Text); break;
                case GuardStep guard: After(step, step.Source, step.Site, guard.Condition); break;
                case LoopStep loop when Find(step.Source) is StatementSyntax statement: Inside(step, Body(statement), step.Site, loop.Text); break;
                case DecisionStep decision:
                    foreach (var branch in decision.Branches.Where(b => b.Site >= 0))
                        Inside(step, Find(branch.Source) is { } node ? node is IfStatementSyntax test && !branch.IsOtherwise ? test.Statement : node : null, branch.Site, branch.Condition);
                    break;
                case TryStep attempt:
                    foreach (var handler in attempt.Handlers) Inside(step, (Find(handler.Source) as CatchClauseSyntax)?.Block, handler.Site, handler.Condition);
                    break;
            }
        }

        static StatementSyntax? Body(StatementSyntax loop) => loop switch
        {
            CommonForEachStatementSyntax f => f.Statement, ForStatementSyntax f => f.Statement, WhileStatementSyntax w => w.Statement, DoStatementSyntax d => d.Statement, _ => null
        };

        SyntaxNode? Find(SourceSpan span)
        {
            var tree = project.Compilation.SyntaxTrees.First(t => t.FilePath == span.FilePath);
            var wanted = new Microsoft.CodeAnalysis.Text.TextSpan(span.Start, span.Code.Length);
            return tree.GetRoot().DescendantNodes(wanted).FirstOrDefault(n => n.Span == wanted && n is not GlobalStatementSyntax);
        }

        int Expect(LogicStep step, string says, int site)
        {
            expected.Add(new Expected(expected.Count, step, says, site));
            return expected.Count - 1;
        }

        List<Edit> Edits(SyntaxNode node) => edits.TryGetValue(node.SyntaxTree, out var list) ? list : edits[node.SyntaxTree] = [];

        void Before(LogicStep step, SourceSpan source, int site, string says)
        {
            if (site < 0 || Find(source) is not { } node) return;
            if (node is StatementSyntax statement) { Around(statement, $"SecondOpinion.N({Expect(step, says, site)});", ""); return; }
            if (node is not ExpressionSyntax expression) return;
            // An arrow or lambda body can return nothing, and text cannot tell; leave those to the truth tests.
            if (expression.Parent is ArrowExpressionClauseSyntax or AnonymousFunctionExpressionSyntax) return;
            if (expression.Ancestors().OfType<ConditionalAccessExpressionSyntax>().Any(c => c.WhenNotNull.Span.Contains(expression.Span))) return;
            var model = project.Compilation.GetSemanticModel(node.SyntaxTree);
            if (model.GetTypeInfo(expression).Type is null or { SpecialType: SpecialType.System_Void }) return;
            Edits(node).Add(new Edit(expression.Span, $"SecondOpinion.V({Expect(step, says, site)}, ", ")"));
        }

        void After(LogicStep step, SourceSpan source, int site, string says)
        {
            if (site >= 0 && Find(source) is StatementSyntax statement) Around(statement, "", $"SecondOpinion.N({Expect(step, says, site)});");
        }

        void Inside(LogicStep step, SyntaxNode? body, int site, string says)
        {
            if (site < 0 || body == null) return;
            string mark = $"SecondOpinion.N({Expect(step, says, site)});";
            if (body is BlockSyntax block) Edits(block).Add(new Edit(new(block.OpenBraceToken.Span.End, 0), mark, ""));
            else if (body is SwitchSectionSyntax section) Edits(section).Add(new Edit(new(section.Labels[^1].Span.End, 0), " " + mark, ""));
            else Around((StatementSyntax)body, mark, "");
        }

        void Around(StatementSyntax statement, string before, string after)
        {
            bool listed = statement.Parent is BlockSyntax or SwitchSectionSyntax;
            Edits(statement).Add(new Edit(statement.Span, listed ? before : "{" + before, listed ? after : after + "}"));
        }
    }

    private sealed record Edit(Microsoft.CodeAnalysis.Text.TextSpan Span, string Open, string Close);

    private static string Apply(string source, List<Edit> edits)
    {
        var points = new SortedDictionary<int, (List<Edit> Opens, List<Edit> Closes)>();
        (List<Edit> Opens, List<Edit> Closes) At(int offset) => points.TryGetValue(offset, out var p) ? p : points[offset] = ([], []);
        foreach (var edit in edits) { At(edit.Span.Start).Opens.Add(edit); At(edit.Span.End).Closes.Add(edit); }
        var text = new StringBuilder();
        int last = 0;
        foreach (var (offset, (opens, closes)) in points)
        {
            text.Append(source, last, offset - last);
            foreach (var close in closes.Where(e => e.Span.Length > 0).Select((e, i) => (e, i)).OrderBy(e => e.e.Span.Length).ThenByDescending(e => e.i)) text.Append(close.e.Close);
            foreach (var open in opens.Select((e, i) => (e, i)).OrderByDescending(e => e.e.Span.Length).ThenBy(e => e.i)) text.Append(open.e.Open);
            last = offset;
        }
        return text.Append(source, last, source.Length - last).ToString();
    }

    // The same presses and clicks for both runs, chosen so that most scenes get past their title.
    private static Scene Play(LogicTrace trace)
    {
        using var engine = new Engine(audioEnabled: false, assetSource: GamePreview.Content(Sources.Demo.Folder));
        engine.SizeChanged(1280, 800);
        engine.ChangeScene(trace.CreateScene());
        engine.Tick(1 / 60.0);
        engine.NotifyFirstPresent();
        var input = engine.Systems.Get<InputSystem>();
        var random = new Random(5);
        GeKeys[] keys = [GeKeys.Space, GeKeys.D, GeKeys.W, GeKeys.A, GeKeys.S, GeKeys.E, GeKeys.F, GeKeys.G, GeKeys.H, GeKeys.M, GeKeys.X, GeKeys.L, GeKeys.R];
        var held = new List<GeKeys>();
        for (int frame = 0; frame < 1500 && trace.IsOnTracedScene; frame++)
        {
            if (frame % 12 == 0)
            {
                foreach (var key in held) input.KeyUp(key);
                held = [keys[random.Next(random.Next(4) == 0 ? keys.Length : 6)], keys[random.Next(5)]];
                foreach (var key in held) input.KeyDown(key);
                var at = new Vec2(random.Next(1280), random.Next(800));
                input.PointerPressed(new Pointer.PointerEvent(at));
                input.PointerMoved(new Pointer.PointerEvent(at + new Vec2(40, -30)));
                input.PointerReleased(new Pointer.PointerEvent(at + new Vec2(40, -30)));
            }
            engine.Tick(1 / 60.0);
            Assert.That(engine.Fault, Is.Null);
        }
        return trace.CreateScene();
    }

    // The demo with its dice loaded, so two runs are the same run.
    private static LogicProject Repeatable()
    {
        var compilation = Sources.Demo.Compilation;
        foreach (var tree in compilation.SyntaxTrees.ToList())
        {
            string text = tree.ToString(), loaded = text.Replace("new Random()", "new Random(1)").Replace("Environment.TickCount", "7");
            if (loaded != text) compilation = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(loaded, (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8));
        }
        return LogicProject.From(Sources.Demo.ProjectPath, compilation);
    }
}
