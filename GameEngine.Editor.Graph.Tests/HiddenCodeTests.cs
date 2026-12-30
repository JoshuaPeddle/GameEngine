using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Tests;

// Code runs in many places where no call is written: setters, operators, conversions, disposal,
// delegates. The graph must follow each, or say that it did not.
[Parallelizable(ParallelScope.All)]
public class HiddenCodeTests
{
    private const string Fields = """
        private int score; private int lives; private int wave; private bool dead; private bool paused; private object thing = 1; private Entity? boss;
        private int health; public int Health { get => health; set { health = value; if (health <= 0) { dead = true; score = 0; } } }
        private int coins; public int Coins { get => coins; set => coins = value * 2; }
        public int Plain { get => wave; set => wave = value; }
        private Action? onDone; private Func<int, bool>? test; private event Action? Scored; private Purse purse = new(1); private readonly Shelf shelf = new();
        private void Finish() { score = 100; }
        private bool Big(int x) { lives++; return x > 3; }
        """;

    private const string Types = """
        public static class Tally { public static int Total; }
        public sealed class Guard : IDisposable { public void Dispose() { Tally.Total++; } }
        public sealed class Purse(int amount)
        {
            public int Amount = amount;
            public static Purse operator +(Purse a, int b) { Tally.Total += 3; return new Purse(a.Amount + b); }
            public static Purse operator ++(Purse a) { Tally.Total += 4; return new Purse(a.Amount + 1); }
            public static implicit operator int(Purse p) { Tally.Total += 5; return p.Amount; }
            public static explicit operator Purse(int x) { Tally.Total += 6; return new Purse(x); }
            public override string ToString() { Tally.Total += 7; return "purse"; }
            public void Deconstruct(out int a, out int b) { Tally.Total += 8; a = b = Amount; }
        }
        public sealed class Shelf : IEnumerable<int>
        {
            public int this[int i] { get { Tally.Total += 9; return i; } set { Tally.Total += 10; } }
            public int Size { get { Tally.Total += 11; return 1; } }
            public void Add(int x) { Tally.Total += 12; }
            public IEnumerator<int> GetEnumerator() { Tally.Total += 13; return new List<int> { 1 }.GetEnumerator(); }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }
        public sealed class Counter { private readonly int id = Next(); private static int Next() { Tally.Total += 14; return 1; } }
        public sealed class Till(int coins) { public int Take() => coins--; }
        public static class Setup { public static int Ready; static Setup() { Tally.Total += 16; } }
        public static class Lines { public static int Ready = Next(); private static int Next() { Tally.Total += 17; return 1; } }
        public sealed class Ghost { ~Ghost() { Tally.Total += 18; } }
        public class Base { public Base() { Tally.Total += 15; } }
        public sealed class Child : Base { }
        """;

    private static SceneLogic Read(string body) => Sources.Update(body, Fields, Types);

    private static string Deep(string body) => Outline.Deep(Read(body), "frame");

    // The words a reader must meet somewhere under the line, following every link.
    [TestCase("Health = 0;", "Dead = yes")]
    [TestCase("var all = new List<Action> { Finish }; foreach (var each in all) each();", "Score = 100")]
    [TestCase("var all = new Dictionary<int, Action> { [1] = Finish }; all[1]();", "Score = 100")]
    [TestCase("var all = new Dictionary<int, Action> { [1] = () => score = 100 }; all[1]();", "Score = 100")]
    [TestCase("var all = new[] { () => score = 100 }; all[0]();", "Score = 100")]
    [TestCase("Action go = () => score = 100; System.Threading.Tasks.Task.Run(go);", "Score = 100")]
    [TestCase("thing = (Action)(() => score = 100);", "Score = 100")]
    [TestCase("Coins = 5;", "Coins = the new value × 2")]
    [TestCase("Coins += 5;", "Coins = the new value × 2")]
    [TestCase("Coins++;", "Coins = the new value × 2")]
    [TestCase("(Coins, wave) = (1, 2);", "Coins = the new value × 2")]
    [TestCase("onDone = Finish; onDone();", "Score = 100")]
    [TestCase("onDone = Finish; onDone?.Invoke();", "Score = 100")]
    [TestCase("onDone = () => score = 100; onDone();", "Score = 100")]
    [TestCase("test = Big; if (test(score)) wave++;", "Lives +1")]
    [TestCase("test = Big; score = test!.Invoke(3) ? 1 : 2;", "Lives +1")]
    [TestCase("Scored += Finish; Scored?.Invoke();", "Score = 100")]
    [TestCase("onDone = paused ? Finish : null; onDone?.Invoke();", "Score = 100")]
    [TestCase("using (var g = new Guard()) { score++; }", "Total +1")]
    [TestCase("using var g = new Guard(); score++;", "Total +1")]
    [TestCase("using (IDisposable g = new Guard()) score++;", "Total +1")]
    [TestCase("purse = purse + 2;", "Total +3")]
    [TestCase("purse += 2;", "Total +3")]
    [TestCase("purse++;", "Total +4")]
    [TestCase("score = purse;", "Total +5")]
    [TestCase("if (purse > 3) score++;", "Total +5")]
    [TestCase("purse = (Purse)3;", "Total +6")]
    [TestCase("var text = $\"have {purse}\";", "Total +7")]
    [TestCase("var text = \"have \" + purse;", "Total +7")]
    [TestCase("var (a, b) = purse;", "Total +8")]
    [TestCase("score = shelf[1];", "Total +9")]
    [TestCase("shelf[1] = 3;", "Total +10")]
    [TestCase("if (shelf is { Size: 1 }) score++;", "Total +11")]
    [TestCase("switch (shelf) { case { Size: 1 }: score++; break; }", "Total +11")]
    [TestCase("var more = new Shelf { 1, 2 };", "Total +12")]
    [TestCase("foreach (var x in shelf) score++;", "Total +13")]
    [TestCase("var c = new Counter();", "Total +14")]
    [TestCase("var c = new Child();", "Total +15")]
    [TestCase("var till = new Till(3); score = till.Take();", "Coins -1")]
    [TestCase("score = Setup.Ready;", "Total +16")]
    [TestCase("score = Lines.Ready;", "The first use of lines also runs code that is not shown here")]
    [TestCase("var g = new Ghost();", "Total +18")]
    [TestCase("ref int r = ref score; r++;", "Score +1")]
    [TestCase("Func<Action> maker = () => () => score = 100; maker()();", "Score = 100")]
    public void WhatRunsWithoutBeingWrittenIsShown(string body, string expected) => Assert.That(Deep(body).Split('\n').Select(l => l.Trim()), Has.Some.EqualTo(expected), Deep(body));

    [TestCase("Health = 0;", "Health = 0, through its own code")]
    [TestCase("Plain = 5;", "Plain = 5")]
    [TestCase("using var _ = Engine!.ScriptStats!.Measure(); score++;", "Score +1")]
    [TestCase("int.TryParse(\"5\", out lives);", "Lives is set by int try parse")]
    [TestCase("if (int.TryParse(\"5\", out lives)) score++;", "Lives is set by int try parse\nif try parse (\"5\")\n  Score +1")]
    [TestCase("onDone = Finish; onDone();", "On done = finish\nRun on done")]
    [TestCase("using (var g = new Guard()) { score++; }", "try\n  Score +1\nafterwards, even if it failed or stopped\n  Finish with g")]
    public void TheLineSaysThatMoreHappens(string body, string expected) => Assert.That(Outline.Of(Read(body), "frame"), Is.EqualTo(expected));

    [TestCase("var pair = ((Action)Finish, 1); pair.Item1();")]
    [TestCase("dynamic d = purse; score = d + 1;")]
    public void WhatCannotBeFollowedIsAdmitted(string body) => Assert.That(Deep(body), Does.Contain("not shown"), Deep(body));

    private const string Phases = """
        public enum Phase { Menu, Play, Pause } private Phase phase; private Action? later; private bool go;
        public Phase Stage { get => phase; set { phase = value; Tally.Total++; } }
        private void Take(ref Phase p) { p = Phase.Pause; }
        """;

    private static StateMachine Map(string body) => Sources.Update("if (phase == Phase.Menu && go) phase = Phase.Play;\n" + body, Phases, Types).Machines.Single();

    [TestCase("if (phase == Phase.Play) Stage = Phase.Menu;", "Play", "Menu")]
    [TestCase("if (phase == Phase.Play) { var all = new List<Action> { () => phase = Phase.Pause }; all[0](); }", "Play", "Pause")]
    [TestCase("if (phase == Phase.Pause) { later = () => phase = Phase.Play; later?.Invoke(); }", "Pause", "Play")]
    [TestCase("if (phase == Phase.Play && go) phase = phase == Phase.Play ? Phase.Pause : Phase.Play;", "Play", "Pause")]
    [TestCase("phase = phase == Phase.Play ? Phase.Pause : Phase.Play;", "Play", "Pause")]
    [TestCase("phase = phase switch { Phase.Play => Phase.Pause, Phase.Pause => Phase.Menu, _ => Phase.Play };", "Pause", "Menu")]
    public void AStageMovedBehindTheScenesIsOnTheMap(string body, string from, string to)
    {
        var map = Map(body);
        Assert.That(map.Transitions.Select(t => (t.From, t.To)), Has.Member(((string?)from, to)));
        Assert.That(map.Transitions.Where(t => t.From == null), Is.Empty);
        Assert.That(map.NotFollowed, Is.Empty);
    }

    [TestCase("Take(ref phase);")]
    [TestCase("ref var p = ref phase; p = Phase.Pause;")]
    [TestCase("var pair = ((Action)(() => phase = Phase.Pause), 1); pair.Item1();")]
    [TestCase("later = () => phase = Phase.Pause;")]
    [TestCase("System.Enum.TryParse(\"Play\", out phase);")]
    [TestCase("(phase, go) = Both(); (Phase, bool) Both() => (Phase.Play, true);")]
    [TestCase("phase = (Phase)System.Environment.TickCount;")]
    public void AStageMovedOutOfSightPutsAWarningOnTheMap(string body) => Assert.That(Map(body).NotFollowed, Is.Not.Empty);

    // A warning that is there on every map says nothing on any of them.
    [TestCase("if (go) reset(new Probe());")]
    [TestCase("var trial = new Rules { Step = Turn.Second }; go = trial.Fits();")]
    [TestCase("go = new Rules().Fits();")]
    public void ARestartOrATrialObjectIsNotAMissingMove(string body) => Assert.That(Turns(body).NotFollowed, Is.Empty);

    [Test]
    public void ANewKeeperOfTheStageIsAdmitted() => Assert.That(Turns("if (go) rules = new Rules();").NotFollowed, Is.Not.Empty);

    private static StateMachine Turns(string body) => Sources.Update("if (rules.Step == Turn.First && go) rules.Step = Turn.Second;\n" + body, "private Rules rules = new(); private bool go; private readonly Action<Scene?> reset = _ => { };",
        "public enum Turn { First, Second, Third } public sealed class Rules { public Turn Step { get; set; } public bool Fits() => Step == Turn.First; }").Machines.Single();

    [TestCase("switch (thing) { case { } at when wave == 2: score++; break; }", "if thing is something when wave is 2\n  Score +1")]
    [TestCase("if (thing is int and (< 0 or > 100)) score++;", "if thing is an int and (< 0 or > 100)\n  Score +1")]
    [TestCase("if (thing is not (int and > 5)) score++;", "if thing is not (an int and > 5)\n  Score +1")]
    [TestCase("if (test!(score)) wave++;", "if test (score)\n  Wave +1")]
    [TestCase("var all = new List<Action>(); all.Add(() => score++); Keep(all); void Keep(List<Action> x) => wave = x.Count;", "Add code to all\ncode put in all, to run when that is called\n  Score +1\nKeep (all)")]
    public void TheWordingHoldsTogether(string body, string expected) => Assert.That(Outline.Of(Read(body), "frame"), Is.EqualTo(expected));
}
