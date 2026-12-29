using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using GameEngine.Core;
using GameEngine.Core.Systems;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.Graph.Worker;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Tests;

// Watching a game must not change it. Each construct runs twice, with counters and without, and
// everything in memory is compared after every frame.
[Parallelizable(ParallelScope.All)]
public class SameGameTests
{
    private const string Fields = """
        private int score, lives, wave; private bool armed; private Vec2 place; private double speed; private string said = ""; private object? thing;
        private Action? Tick; private event Action<int>? Hit; private Func<int, int>? test; private readonly List<int> queue = []; private readonly List<Action> later = []; private readonly Random dice = new(3);
        private int health; public int Health { get => health; set { health = Math.Max(0, value); wave++; } }
        private void A() { score++; } private void B() => lives++; private void Heard(int by) { score += by; } private int Twice(int x) => x * 2;
        private static int Pick(byte x) => 1; private static int Pick(int x) => 2; private static int Pick(long x) => 3; private static int Pick(object x) => 4;
        private ref int Slot() => ref wave;
        private int Run(Action a) { a(); return 1; } private int Run(Func<int> f) { f(); return 2; }
        private IEnumerable<int> Some() { score++; yield return 1; lives++; yield return 2; }
        private static T Same<T>(T x) => x; private string Kind<T>(T x) => typeof(T).Name;
        """;

    private const string Types = """
        public struct Pot { public int Coins; public int Add() { Coins++; return Coins; } }
        public sealed class Bag { public Pot Pot; public Pot[] Pots = new Pot[2]; public Pot Copy => Pot; }
        public sealed class Money(int n) { public int N = n; public static Money operator +(Money a, int b) => new(a.N + b); public static implicit operator int(Money m) => m.N; public static implicit operator Money(int n) => new(n); }
        """;

    private static readonly string[] Bodies =
    [
        // The review's case: taking a handler off again must still find it.
        "Tick -= A; Tick += A; Tick?.Invoke();",
        "Hit -= Heard; Hit += Heard; Hit?.Invoke(2);",
        "Tick = A; armed = Tick == A; if (armed) wave++;",
        "Action one = A, two = A; armed = one == two; Tick += one; Tick -= two; Tick?.Invoke();",
        "later.Remove(A); later.Add(A); foreach (var x in later) x();",
        "test = Twice; score = test(score + 1); said = test.Method.Name; said += later.Count;",
        "score = Pick(5) + Pick(score) + Pick((long)score) + Pick((byte)5);",
        "score += Run(() => lives++); score += Run(() => { lives++; });",
        "said = Kind(score) + Kind(5) + Kind(Same(score++)) + Kind(armed ? 1 : 2.0);",
        "Slot() = 5; Slot()++; ref int r = ref Slot(); r += 2;",
        "var bag = new Bag(); bag.Pot.Add(); bag.Pot.Add(); score = bag.Pot.Coins; bag.Copy.Add(); lives = bag.Pot.Coins; bag.Pots[0].Add(); wave = bag.Pots[0].Coins;",
        "Pot? maybe = new Pot(); maybe?.Add(); score = maybe?.Coins ?? -1;",
        "score = armed && queue.Count > 3 ? Twice(1) : Twice(2); armed = !armed;",
        "Money m = 5; m += 2; m = m + 1; score = m; int n = m + 3; lives = n;",
        "Health -= 3; Health++; score = Health = 9;",
        "foreach (var x in Some()) { if (x == 2) break; wave++; }",
        "queue.Add(dice.Next(5)); queue.RemoveAll(q => q == 2 && lives++ >= 0); score = queue.Where(q => q > 1).Sum(q => q);",
        "place += new Vec2(1, 2); place = place with { }; speed = place.X * 0.1 + Math.Sqrt(place.Y);",
        "try { if (score++ % 3 == 0) throw new InvalidOperationException(\"x\"); lives++; } catch (Exception e) when (e.Message == \"x\") { wave++; } finally { said = said.Length > 20 ? \"\" : said + \"f\"; }",
        "again: score++; if (score % 5 != 0) goto again; lives += score;",
        "label: var here = score + 1; score = here; if (here % 4 != 0) goto label;",
        "switch (score++ % 4) { case 0: lives++; goto case 1; case 1: wave++; break; case var x when x > 2: said += x; break; default: break; }",
        "(score, lives) = (lives + 1, score); (int a, var b) = (score, lives); wave = a - b;",
        "thing = score; if (thing is int and > 3 or < -1) lives++; score += thing switch { 0 => 1, int i when i > 10 => -10, _ => 2 };",
        "int Local(int x) => x <= 0 ? 0 : 1 + Local(x - 1); score = Local(4); static int Pure(int x) { return x + 1; } lives = Pure(lives);",
        "Span<int> few = stackalloc int[3]; few[0] = score++; few[1] = few[0] + 1; lives = few[1]; score = few.Length + few.IndexOf(1);",
        "said = $\"{score++}:{lives,3}\"; FormattableString shape = $\"a{score}\"; wave = shape.ArgumentCount; if (said.Length > 9) said = \"\";",
        "dynamic d = score; score = d + 1; lives = d.CompareTo(3);",
        "System.Linq.Expressions.Expression<Func<int, int>> tree = x => x + 1; said = tree.ToString(); score = tree.Compile()(score);",
        "unchecked { score = score * 31 + 7; } checked { lives = Math.Min(lives + 1, 99); }",
        "var made = new { score, Next = Twice(score) }; wave = made.Next; var many = new[] { score++, score++ }; lives = many[1];",
        "using (new System.IO.StringReader(\"x\")) score++; lock (queue) { lives++; }",
        "thing = armed ? A : B; if (thing is Action go) go(); armed = !armed;",
        "test = armed ? Twice : x => x - 1; score = test(score); armed = !armed; score = Math.Clamp(score, -9, 99);"
    ];

    private static IEnumerable<TestCaseData> Constructs => Bodies.Select((b, i) => new TestCaseData(b).SetArgDisplayNames($"{i:00} {(b.Length > 60 ? b[..60] : b)}"));

    [TestCaseSource(nameof(Constructs))]
    public void CountingAConstructDoesNotChangeIt(string body)
    {
        var (compilation, scene) = Sources.Scene($$"""
            {{Sources.EmptyInitialize}}
            {{Fields}}
            public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { {{body}} }
            """, Types);
        var counted = TracedScene.Compile(compilation, scene, "");
        var plain = Frames(TracedScene.Untraced(compilation, scene, ""), 40);
        var watched = Frames(counted, 40);

        for (int i = 0; i < plain.Count; i++) Assert.That(watched[i], Is.EqualTo(plain[i]), $"frame {i}");
    }

    // The first version put a new lambda where a handler's name was, so `-=` took nothing off.
    [Test]
    public void TheComparisonNoticesAHandlerThatIsNoLongerTheSameOne()
    {
        TracedScene Built(string body)
        {
            var (compilation, scene) = Sources.Scene(Sources.EmptyInitialize + Fields + " public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { " + body + " }", Types);
            return TracedScene.Untraced(compilation, scene, "");
        }

        Assert.That(Frames(Built("Tick -= () => A(); Tick += () => A(); Tick?.Invoke();"), 5), Is.Not.EqualTo(Frames(Built("Tick -= A; Tick += A; Tick?.Invoke();"), 5)));
    }

    [TestCase("score++; lives++;", "lives++; score++;")]
    [TestCase("Tick -= A;", "Tick -= () => A();")]
    [TestCase("score++;", "")]
    [TestCase("score = 1;", "score = 2;")]
    public void AnEditThatIsNotACounterIsRefused(string before, string after) =>
        Assert.That(Instrumenter.Difference(CSharpSyntaxTree.ParseText("class X { void M() { " + before + " } }").GetRoot(), CSharpSyntaxTree.ParseText("class X { void M() { " + after + " } }").GetRoot()), Is.Not.Null);

    [TestCaseSource(nameof(Constructs))]
    public void CountingAConstructLeavesEveryNameMeaningTheSame(string body)
    {
        var (compilation, scene) = Sources.Scene(Sources.EmptyInitialize + Fields + " public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { " + body + " }", Types);
        Assert.That(Meanings(TracedScene.Rewrite(compilation, scene).Compilation), Is.EqualTo(Meanings(compilation)));
    }

    [TestCaseSource(typeof(Sources), nameof(Sources.DemoScenes)), Category("Thorough")]
    public void CountingADemoSceneLeavesEveryNameMeaningTheSame(string name) =>
        Assert.That(Meanings(TracedScene.Rewrite(Sources.Demo.Compilation, Sources.Demo.Extract(name)).Compilation), Is.EqualTo(Meanings(Sources.Demo.Compilation)));

    // What every call, operator, conversion and value in the code is bound to, in order.
    private static List<string> Meanings(Compilation compilation)
    {
        var said = new List<string>();
        foreach (var tree in compilation.SyntaxTrees.Where(t => !t.ToString().Contains("class " + SharedLayout.Probe, StringComparison.Ordinal)))
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
            {
                if (node.AncestorsAndSelf().Any(IsCounter) && Counted(node) is var inside && !inside) continue;
                if (node is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or BinaryExpressionSyntax or AssignmentExpressionSyntax or CastExpressionSyntax or ConditionalExpressionSyntax or LambdaExpressionSyntax or ElementAccessExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax)) continue;
                said.Add($"{node.Kind()} {model.GetSymbolInfo(node).Symbol?.ToDisplayString()} : {model.GetTypeInfo(node).Type?.ToDisplayString()}");
            }
        }
        return said;

        static bool IsCounter(SyntaxNode node) => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: SharedLayout.Probe } } };
        // The game's own part of a counting call is its second argument; the call itself is not the game's.
        static bool Counted(SyntaxNode node)
        {
            if (IsCounter(node)) return false;
            var call = node.Ancestors().First(IsCounter);
            return ((InvocationExpressionSyntax)call).ArgumentList.Arguments is [_, var value] && value.Span.Contains(node.Span);
        }
    }

    private static List<string> Frames(TracedScene built, int frames)
    {
        var context = new AssemblyLoadContext("probe", isCollectible: true);
        try
        {
            var game = context.LoadFromStream(new MemoryStream(built.Image));
            using var engine = new Engine(audioEnabled: false);
            var scene = (Scene)Activator.CreateInstance(game.GetType(built.Scene.Logic.FullName)!)!;
            engine.ChangeScene(scene);
            engine.Tick(0);
            engine.NotifyFirstPresent();
            var digest = new StateDigest(game);
            var said = new List<string>();
            for (int i = 0; i < frames; i++) { engine.Tick(1 / 60.0); Assert.That(engine.Fault, Is.Null); said.Add(digest.Describe(engine, scene)); }
            return said;
        }
        finally { context.Unload(); }
    }
}
