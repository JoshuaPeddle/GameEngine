using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Tests;

// Calling a method that uses `yield` runs none of it. It runs a piece each time something asks
// for the next value, and stops for good when nobody asks any more.
[Parallelizable(ParallelScope.All)]
public class PiecewiseTests
{
    private const string Fields = """
        private int score, lives, wave; private bool go; private IEnumerator<int>? run; private IEnumerator<int>? idle; private readonly List<IEnumerator<int>> all = [];
        private IEnumerator<int> Wave() { score++; yield return 1; lives++; yield return 2; wave++; }
        private IEnumerable<int> Drops() { score = 100; yield return 1; lives = 50; yield return 2; }
        private IEnumerable<int> Few() => Drops().Take(1);
        private static int Total(IEnumerable<int> of) { int sum = 0; foreach (var x in of) sum += x; return sum; }
        private async System.Threading.Tasks.Task Later() { score++; await System.Threading.Tasks.Task.Yield(); lives++; }
        """;

    private static SceneLogic Read(string body, string more = "") => Sources.Update(body, Fields + more);

    private static string Shown(string body) => Outline.Of(Read(body), "frame");

    [Test]
    public void StartingRunsNothingAndEachAskRunsOnePiece()
    {
        var logic = Read("run ??= Wave(); run.MoveNext();");

        Assert.That(Outline.Of(logic, "frame"), Is.EqualTo("""
            if no run
              Start wave; it runs a piece each time it is asked
              Run = wave
            Run the next piece of wave
            """.ReplaceLineEndings("\n")));
        var wave = logic.Methods.Values.Single(m => m.Title.StartsWith("Wave", StringComparison.Ordinal));
        Assert.That(wave.Title, Is.EqualTo("Wave, a piece at a time"));
        Assert.That(Outline.Of(wave.Body), Is.EqualTo("Score +1\nWait here, giving 1, until asked again\nLives +1\nWait here, giving 2, until asked again\nWave +1"));
    }

    [TestCase("Drops();", "Start drops; nothing ever asks it, so none of it runs")]
    [TestCase("var d = Drops();", "Start drops; nothing ever asks it, so none of it runs")]
    [TestCase("idle = Wave();", "Start wave; nothing ever asks it, so none of it runs\nIdle = wave")]
    [TestCase("var one = Drops().First(); wave = one;", "Start drops; it runs a piece each time it is asked\nRun drops a piece at a time, only until first has its answer\nWave = one")]
    [TestCase("wave = Drops().Count();", "Start drops; it runs a piece each time it is asked\nRun every piece of drops\nWave = number of drops")]
    [TestCase("var list = Drops().ToList(); wave = list.Count;", "Start drops; it runs a piece each time it is asked\nRun every piece of drops\nWave = number of list")]
    [TestCase("var list = new List<int>(Drops()); wave = list.Count;", "Start drops; it runs a piece each time it is asked\nRun every piece of drops\nWave = number of list")]
    [TestCase("wave = Few().Sum();", "Run pieces of drops, as many as take lets through\nWave = few sum")]
    [TestCase("foreach (var x in Drops()) wave += x;", "Start drops; it runs a piece each time it is asked\nFor each x in drops\n  Run the next piece of drops (before every round, and once more to find the end)\n  Add x to wave")]
    public void EachWayOfAskingIsToldApart(string body, string expected) => Assert.That(Shown(body), Is.EqualTo(expected));

    [TestCase("all.Select(a => score++);", "; nothing ever asks, so none of it runs")]
    [TestCase("var later = all.Where(a => score++ > 1).Select(a => 1);", "; nothing ever asks, so none of it runs")]
    [TestCase("wave = all.Select(a => score++).Count();", "only for values that are asked for\n")]
    public void CodeInAQueryRunsOnlyWhenTheQueryIsRead(string body, string expected) => Assert.That(Shown(body), Does.Contain(expected).And.Contain("Score +1"));

    [Test]
    public void AskingInsideAHelperIsSeenThere() => Assert.That(Outline.Deep(Read("wave = Total(Drops());"), "frame"), Does.Contain("Run the next piece of drops").And.Contain("Score = 100"));

    [TestCase("all.Add(Wave()); foreach (var one in all) one.MoveNext();")]
    [TestCase("all.Add(Wave()); if (!all[0].MoveNext()) all.RemoveAt(0);")]
    [TestCase("var line = new Queue<IEnumerator<int>>(); line.Enqueue(Wave()); if (!line.Peek().MoveNext()) line.Dequeue();")]
    [TestCase("var one = new Dictionary<int, IEnumerator<int>> { [1] = Wave() }; one[1].MoveNext();")]
    public void PiecesOutOfACollectionAreFollowed(string body) => Assert.That(Outline.Deep(Read(body), "frame"), Does.Contain("Run the next piece of wave").And.Contain("Lives +1"));

    [Test]
    public void PiecesThatCannotBeFollowedAreAdmitted() => Assert.That(Shown("var pair = (Drops(), 1); foreach (var x in pair.Item1) wave++;"), Does.Contain("Run the next piece of pair item 1 (before every round, and once more to find the end), code that is not shown here"));

    [TestCase("foreach (var x in Drops()) wave++;")]
    [TestCase("IEnumerable<int> own = new Belt(); foreach (var x in own) wave++;")]
    public void OnlyWhatIsReallyGoneThroughIsNamed(string body)
    {
        string said = Outline.Deep(Sources.Update(body, Fields, "public static class Tally { public static int Total; } public sealed class Belt : IEnumerable<int> { public IEnumerator<int> GetEnumerator() { Tally.Total++; yield return 1; } System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator(); }"), "frame");

        Assert.That(said.Contains("of belt", StringComparison.Ordinal), Is.EqualTo(body.Contains("Belt", StringComparison.Ordinal)));
        Assert.That(said.Contains("of drops", StringComparison.Ordinal), Is.EqualTo(body.Contains("Drops", StringComparison.Ordinal)));
    }

    [TestCase("using var it = Tidy(); it.MoveNext();")]
    [TestCase("run = Tidy(); run.MoveNext(); run.Dispose();")]
    [TestCase("foreach (var x in Tidied()) if (x == 1) break;")]
    public void EndingPartwayRunsWhatComesAfterwards(string body) => Assert.That(Outline.Deep(Read(body, """
        private IEnumerator<int> Tidy() { try { yield return 1; } finally { wave = 7; } } private IEnumerable<int> Tidied() { try { yield return 1; } finally { wave = 7; } }
        """), "frame"), Does.Contain("if it was partway, what it does afterwards runs now").And.Contain("Wave = 7"));

    [Test]
    public void AMethodHandedOverByNameIsOnlyStarted() => Assert.That(Shown("Func<IEnumerable<int>> make = Drops; foreach (var x in make()) wave++;"), Does.StartWith("Start drops; it runs a piece").And.Contain("Run the next piece of drops"));

    [Test]
    public void AStageMovedByAPieceIsOnTheMapWhereItIsAsked()
    {
        var map = Sources.Update("run ??= Wave(); if (phase == Phase.Play && go) run.MoveNext();",
            "public enum Phase { Menu, Play, Pause } private Phase phase = Phase.Play; private bool go; private IEnumerator<int>? run; private IEnumerator<int> Wave() { yield return 1; phase = Phase.Pause; }").Machines.Single();

        Assert.That(map.Transitions.Select(t => (t.From, t.To)), Is.EqualTo(new[] { ((string?)"Play", "Pause") }));
    }

    [TestCase("Later();", "Start later; the rest of it runs after its first wait")]
    [TestCase("_ = Later();", "Start later; the rest of it runs after its first wait")]
    public void AnAsyncCallThatIsNotAwaitedGoesOnWithoutTheCaller(string body, string expected) => Assert.That(Shown(body).Split('\n')[0], Is.EqualTo(expected));

    [TestCase("static Probe() { total = 100; } private static int total; public int Now => total;")]
    [TestCase("private static int total; private static readonly int first = Begin(); private static int Begin() { total = 100; return 1; } public int Now => total + first;")]
    public void WhatTheSceneDoesTheFirstTimeItIsUsedIsATrigger(string members)
    {
        var logic = Sources.Scene(Sources.EmptyInitialize + members).Scene.Logic;

        Assert.That(logic.Events[0].Title, Is.EqualTo("First time this scene is used"));
        Assert.That(Outline.Deep(logic, logic.Events[0].Id), Does.Contain("Total = 100"));
    }

    [Test]
    public void AStaticConstructorThatOnlySetsItsOwnTypeIsStillShown() =>
        Assert.That(Outline.Deep(Sources.Update("score = Setup.Ready;", "private int score;", "public static class Setup { public static int Ready; static Setup() { Ready = 5; } }"), "frame"), Does.Contain("Ready = 5"));

    [TestCase("this[2] = 9;", "private int score; public int this[int i] { set => score = value; }")]
    [TestCase("this[2] = 9;", "private int score; private int[] kept = new int[3]; public int this[int i] { get => kept[i]; set { kept[i] = value; score = value; } }")]
    [TestCase("Points = 9;", "private int score; public int Points { set => score = value; }")]
    [TestCase("Points = 9;", "private int score, other; public int Points { get => other; set => score = value; }")]
    public void ASetterThatKeepsTheValueSomewhereElseIsShown(string body, string members) => Assert.That(Outline.Deep(Sources.Update(body, members), "frame"), Does.Contain("Score = the new value"));

    [TestCase("Points = 9;", "private int score; public int Points { get => score; set => score = value; }", "Points = 9")]
    public void ASetterThatIsJustAnotherNameIsLeftAlone(string body, string members, string expected) => Assert.That(Outline.Of(Sources.Update(body, members), "frame"), Is.EqualTo(expected));
}
