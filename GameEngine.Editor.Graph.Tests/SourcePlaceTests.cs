using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;

namespace GameEngine.Editor.Graph.Tests;

// Going from a step to its line while the code has moved on since the graph was read.
[Parallelizable(ParallelScope.All)]
public class SourcePlaceTests
{
    private const string Before = """
        class Scene
        {
            int score;
            void Win()
            {
                score = 100;
            }
            void Lose()
            {
                score = 100;
                score = 0;
            }
            void Lose(int by) { score = 100; }
        }
        """;

    // The `score = 100;` that is the nth in the file, as a step of the graph has it.
    private static SourceSpan Step(string code, int nth, string before = Before)
    {
        int at = -1;
        for (int i = 0; i < nth; i++) at = before.IndexOf(code, at + 1, StringComparison.Ordinal);
        int line = before[..at].Count(c => c == '\n') + 1;
        return new SourceSpan("Scene.cs", line, line, code, at);
    }

    private static (string? In, string? Problem) Go(SourceSpan step, string now)
    {
        var (line, problem) = SourcePlace.Find(step, Before, now);
        if (line == null) return (null, problem);
        var lines = now.Split('\n');
        Assert.That(lines[line.Value - 1], Does.Contain(step.Code));
        return (lines.Take(line.Value).Last(l => l.Contains("void ", StringComparison.Ordinal)).Trim(), null);
    }

    [TestCase(1, "void Win()")]
    [TestCase(2, "void Lose()")]
    [TestCase(3, "void Lose(int by) { score = 100; }")]
    public void TheSameWordsInAnotherMethodAreNotThePlace(int nth, string method)
    {
        var step = Step("score = 100;", nth);
        Assert.That(Go(step, Before), Is.EqualTo((method, (string?)null)));
        Assert.That(Go(step, "// one\n// two\n// three\n// four\n" + Before), Is.EqualTo((method, (string?)null)), "everything moved down");
        Assert.That(Go(step, Before.Replace("    int score;\n", "")), Is.EqualTo((method, (string?)null)), "everything moved up");
    }

    [Test]
    public void TheMethodCanMovePastTheOther()
    {
        string now = Before.Replace("    void Win()\n    {\n        score = 100;\n    }\n", "").Replace("    void Lose(int by)", "    void Win()\n    {\n        score = 100;\n    }\n    void Lose(int by)");
        Assert.That(Go(Step("score = 100;", 1), now), Is.EqualTo(("void Win()", (string?)null)));
        Assert.That(Go(Step("score = 100;", 2), now), Is.EqualTo(("void Lose()", (string?)null)));
    }

    [Test]
    public void TheMethodCanHaveChangedAroundTheLine() =>
        Assert.That(Go(Step("score = 100;", 2), Before.Replace("score = 0;", "score = 1;\n        score   = 3;")), Is.EqualTo(("void Lose()", (string?)null)));

    // Twice in one method, and one of them deleted: the other is not what was clicked.
    [TestCase(1, false)]
    [TestCase(2, true)]
    public void AnIdenticalLineThatSurvivesIsNotTheOneThatWasDeleted(int nth, bool found)
    {
        const string before = "class Scene\n{\n    int score;\n    void Lose()\n    {\n        First();\n        score = 100;\n        Second();\n        score = 100;\n        Third();\n    }\n}\n";
        string now = before.Replace("First();\n        score = 100;\n", "First();\n");
        var (line, problem) = SourcePlace.Find(Step("score = 100;", nth, before), before, now);

        Assert.That((line, problem != null), Is.EqualTo((found ? 8 : (int?)null, !found)));
        Assert.That(SourcePlace.Find(Step("score = 100;", nth, before), before, "// moved\n" + before.Replace("int score;", "int score, best;")).Line, Is.EqualTo(nth == 1 ? 8 : 10));
    }

    [Test]
    public void TwoBranchesThatSayTheSameAreNotMixedUp()
    {
        const string before = "class Scene\n{\n    void Lose()\n    {\n        if (a)\n        {\n            score = 100;\n        }\n        if (b)\n        {\n            score = 100;\n        }\n    }\n}\n";
        string now = before.Replace("        if (a)\n        {\n            score = 100;\n        }\n", "");
        Assert.That(SourcePlace.Find(Step("score = 100;", 1, before), before, now).Line, Is.Null);
    }

    [Test]
    public void ItRefusesWhatIsNotClear()
    {
        var lose = Step("score = 100;", 2);
        Assert.That(Go(lose, Before.Replace("score = 0;", "score = 100;")).Problem, Does.Contain("2 times"));
        Assert.That(Go(lose, Before.Replace("        score = 100;\n        score = 0;", "        score = 0;")).Problem, Does.Contain("has changed in Lose"));
        Assert.That(Go(lose, Before.Replace("void Lose()", "void Lost()")).Problem, Is.EqualTo("Lose is not in the code any more."));
        Assert.That(Go(lose, Before.Replace("    void Win()", "    void Lose()")).Problem, Does.Contain("more than one Lose"));
    }
}
