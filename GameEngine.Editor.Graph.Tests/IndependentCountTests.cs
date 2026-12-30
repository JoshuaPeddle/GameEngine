using System.Text;
using GameEngine.Core;
using GameEngine.Editor.Graph.Worker;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Tests;

// Counts the same run a second way: from what each step says it is and where, by editing the
// source as text. It shares no code with the tracer, so a step counted in the wrong place shows.
// The same run also goes without any counters, and the whole game is compared after every frame.
[Parallelizable(ParallelScope.All)]
public class IndependentCountTests
{
    private static IEnumerable<string> Scenes => Sources.DemoScenes;

    private sealed record Expected(int Id, LogicStep Step, string Says, int Site);

    [TestCase("ScenePong"), TestCase("SceneSnake")]
    public Task AShortRunIsCountedRightAndIsTheSameGame(string name) => Compare(name, 240);

    [TestCaseSource(nameof(Scenes)), Category("Thorough")]
    public Task EveryStepRanAsOftenAsItsCodeDidInTheSameGame(string name) => Compare(name, 1500);

    private static async Task Compare(string name, int frames)
    {
        var project = Repeatable();
        var scene = project.Extract(name);
        var expected = new List<Expected>();
        var edits = new Dictionary<SyntaxTree, List<Edit>>();
        foreach (var step in scene.Logic.Bodies.SelectMany(b => b.Descendants())) Mark(step);

        // Every body in the game that changes something, whether or not the graph knows of it.
        var bodies = new List<(int Id, SyntaxNode Body)>();
        int next = expected.Count;
        foreach (var tree in project.Compilation.SyntaxTrees.Where(t => !t.FilePath.EndsWith(".g.cs", StringComparison.Ordinal)))
        {
            var model = project.Compilation.GetSemanticModel(tree);
            foreach (var body in tree.GetRoot().DescendantNodes().Where(n => n is BlockSyntax { Parent: BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax }
                || n is ExpressionSyntax { Parent: ArrowExpressionClauseSyntax or LambdaExpressionSyntax } e && e.Parent is not LambdaExpressionSyntax { Body: BlockSyntax } && model.GetTypeInfo(e).Type is { SpecialType: not SpecialType.System_Void }))
            {
                if (!ChangesSomething(body, model)) continue;
                bodies.Add((next, body));
                if (body is BlockSyntax block) Edits(block).Add(new Edit(new(block.OpenBraceToken.Span.End, 0), $"GameEngineLogicProbe.N({next});", ""));
                else Edits(body).Add(new Edit(body.Span, $"GameEngineLogicProbe.V({next}, ", ")"));
                next++;
            }
        }

        var counted = project.Compilation;
        foreach (var (tree, list) in edits)
            counted = counted.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(Apply(tree.ToString(), list), (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8));
        counted = counted.AddSyntaxTrees(CSharpSyntaxTree.ParseText($$"""
            public static class {{SharedLayout.Probe}}
            {
                public static readonly int[] Counts = new int[{{next + 1}}];
                public static void N(int id) => Counts[id]++;
                public static T V<T>(int id, T value) { Counts[id]++; return value; }
            }
            """, (CSharpParseOptions)counted.SyntaxTrees.First().Options));

        using var trace = await TracedScene.Compile(project.Compilation, scene, project.Folder).StartAsync(1280, 800);
        using var plain = await TracedScene.Untraced(project.Compilation, scene, project.Folder).StartAsync(1280, 800);
        using var second = await TracedScene.Untraced(counted, scene, project.Folder, next + 1).StartAsync(1280, 800);
        await Play([trace, plain, second], frames);
        var seen = second.Counts.ToArray();
        var traced = trace.Counts.ToArray();

        var wrong = expected.Where(e => !trace.Unmeasured.Contains(e.Site) || scene.Logic.SharedSites.Contains(e.Site)).Where(e => traced[e.Site] != seen[e.Id])
            .Select(e => $"{e.Step.Source} \"{e.Says}\": the graph says {traced[e.Site]}, the code ran {seen[e.Id]}").ToList();
        Assert.That(wrong, Is.Empty);
        var shown = scene.Logic.Bodies.SelectMany(b => b.Descendants()).Select(s => s.Source).ToLookup(s => s.FilePath);
        // Once a menu has handed over, another scene is running and this graph is not about it.
        var silent = !trace.IsOnTracedScene ? [] : bodies.Where(b => seen[b.Id] > 0 && !shown[b.Body.SyntaxTree.FilePath].Any(s => s.Start >= b.Body.SpanStart && s.Start < b.Body.Span.End))
            .Select(b => $"{Path.GetFileName(b.Body.SyntaxTree.FilePath)}:{b.Body.GetLocation().GetLineSpan().StartLinePosition.Line + 1} ran {seen[b.Id]} times: {b.Body.ToString().ReplaceLineEndings(" ")}").ToList();
        Assert.That(silent, Is.Empty, "code ran and changed something, and the graph does not mention it");
        int ran = expected.Count(e => seen[e.Id] > 0);
        TestContext.Out.WriteLine($"{expected.Count} steps compared, {ran} of them ran, {scene.Logic.Bodies.SelectMany(b => b.Descendants()).Count(s => s.Site < 0 || trace.Unmeasured.Contains(s.Site))} cannot be counted");

        // A constructor filling in its own new object is not a change to the game.
        static bool ChangesSomething(SyntaxNode body, SemanticModel model)
        {
            return body.DescendantNodesAndSelf(n => n == body || n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).Any(n => n switch
            {
                AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } => false,
                AssignmentExpressionSyntax a => Kept(a.Left) && (n.FirstAncestorOrSelf<ConstructorDeclarationSyntax>() is not { } made || !Fills(made, n)),
                PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p => Kept(p.Operand),
                PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p => Kept(p.Operand),
                _ => false
            });

            bool Kept(ExpressionSyntax target) => model.GetSymbolInfo(target).Symbol is IFieldSymbol or IPropertySymbol
                && !IsNew(target);

            // Something this very method has just made is not part of the game yet.
            bool IsNew(ExpressionSyntax target)
            {
                while (target is MemberAccessExpressionSyntax or ElementAccessExpressionSyntax) target = target is MemberAccessExpressionSyntax m ? m.Expression : ((ElementAccessExpressionSyntax)target).Expression;
                return model.GetSymbolInfo(target).Symbol is ILocalSymbol local && (local.Type.IsValueType
                    || local.DeclaringSyntaxReferences[0].GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: BaseObjectCreationExpressionSyntax or CollectionExpressionSyntax or ArrayCreationExpressionSyntax });
            }
        }

        static bool Fills(ConstructorDeclarationSyntax made, SyntaxNode change) => change is AssignmentExpressionSyntax { Left: IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } };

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
            if (node is StatementSyntax statement) { Around(statement, $"GameEngineLogicProbe.N({Expect(step, says, site)});", ""); return; }
            if (node is not ExpressionSyntax expression) return;
            // An arrow or lambda body can return nothing, and text cannot tell; leave those to the truth tests.
            if (expression.Parent is ArrowExpressionClauseSyntax or AnonymousFunctionExpressionSyntax) return;
            if (expression is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } || expression.Parent is AssignmentExpressionSyntax set && set.Left == expression) return;
            if (expression.Ancestors().OfType<ConditionalAccessExpressionSyntax>().Any(c => c.WhenNotNull.Span.Contains(expression.Span))) return;
            var model = project.Compilation.GetSemanticModel(node.SyntaxTree);
            if (model.GetTypeInfo(expression).Type is null or { SpecialType: SpecialType.System_Void }) return;
            Edits(node).Add(new Edit(expression.Span, $"GameEngineLogicProbe.V({Expect(step, says, site)}, ", ")"));
        }

        void After(LogicStep step, SourceSpan source, int site, string says)
        {
            if (site >= 0 && Find(source) is StatementSyntax statement) Around(statement, "", $"GameEngineLogicProbe.N({Expect(step, says, site)});");
        }

        void Inside(LogicStep step, SyntaxNode? body, int site, string says)
        {
            if (site < 0 || body == null) return;
            string mark = $"GameEngineLogicProbe.N({Expect(step, says, site)});";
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

    // The same presses and clicks for every run, chosen so that most scenes get past their title.
    private static async Task Play(PlayedScene[] runs, int frames)
    {
        var random = new Random(5);
        string[] keys = ["Space", "D", "W", "A", "S", "E", "F", "G", "H", "M", "X", "L", "R"];
        string[] held = [];
        for (int frame = 0; frame < frames && runs[0].IsOnTracedScene; frame += 12)
        {
            string[] next = [keys[random.Next(random.Next(4) == 0 ? keys.Length : 6)], keys[random.Next(5)]];
            int x = random.Next(1280), y = random.Next(800);
            var request = new PlayRequest
            {
                Id = 0, Operation = PlayRequest.Advance, KeysUp = held, KeysDown = next, Ticks = Enumerable.Repeat(1 / 60.0, 12).ToArray(), Digest = true,
                Pointer = [new("press", x, y), new("move", x + 40, y - 30), new("release", x + 40, y - 30)]
            };
            held = next;
            var limit = TimeSpan.FromSeconds(60);
            var answers = await Task.WhenAll(runs.Select(r => r.AskAsync(request, limit)));
            foreach (var run in runs) Assert.That(run.Problem, Is.Null);
            for (int i = 0; i < 12; i++)
                if (answers[1]!.Digests[i] != answers[0]!.Digests[i])
                {
                    var told = await Task.WhenAll(runs.Take(2).Select(r => r.AskAsync(new PlayRequest { Id = 0, Operation = PlayRequest.Describe }, limit)));
                    var lines = told[1]!.Description!.Split('\n').Zip(told[0]!.Description!.Split('\n')).FirstOrDefault(l => l.First != l.Second);
                    Assert.Fail($"Counting changed the game by frame {frame + i}: \"{lines.First?.Trim()}\" became \"{lines.Second?.Trim()}\".");
                }
        }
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
