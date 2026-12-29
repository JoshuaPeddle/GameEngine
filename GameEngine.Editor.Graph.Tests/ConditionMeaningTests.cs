using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Tests;

// Writes random conditions, reads the graph's English back as logic, and checks that both agree
// for every value the variables can take. Saying the opposite of the code is the worst mistake
// this tool could make, and it is easy to make when a condition is turned round.
[Parallelizable(ParallelScope.All)]
public class ConditionMeaningTests
{
    private abstract record Test
    {
        public sealed record Flag(string Name) : Test;
        public sealed record Compare(string Sign, int Value) : Test;
        public sealed record Among(bool Negated, int[] Values) : Test;
        public sealed record Not(Test Inner) : Test;
        public sealed record Join(bool And, Test Left, Test Right) : Test;

        public string Code() => this switch
        {
            Flag f => f.Name,
            Compare c => $"wave {c.Sign} {c.Value}",
            Among a => $"wave is {(a.Negated ? "not (" : "")}{string.Join(" or ", a.Values)}{(a.Negated ? ")" : "")}",
            Not n => $"!({n.Inner.Code()})",
            Join j => $"({j.Left.Code()}) {(j.And ? "&&" : "||")} ({j.Right.Code()})",
            _ => throw new InvalidOperationException()
        };

        public bool Holds(Dictionary<string, bool> flags, int wave) => this switch
        {
            Flag f => flags[f.Name],
            Compare c => c.Sign switch { "==" => wave == c.Value, "!=" => wave != c.Value, "<" => wave < c.Value, "<=" => wave <= c.Value, ">" => wave > c.Value, _ => wave >= c.Value },
            Among a => a.Values.Contains(wave) != a.Negated,
            Not n => !n.Inner.Holds(flags, wave),
            Join j => j.And ? j.Left.Holds(flags, wave) && j.Right.Holds(flags, wave) : j.Left.Holds(flags, wave) || j.Right.Holds(flags, wave),
            _ => throw new InvalidOperationException()
        };

        public static Test Make(Random random, int depth) => depth == 0 || random.Next(4) == 0
            ? random.Next(3) switch
            {
                0 => new Flag(new[] { "paused", "debug", "armed" }[random.Next(3)]),
                1 => new Compare(new[] { "==", "!=", "<", "<=", ">", ">=" }[random.Next(6)], random.Next(4)),
                _ => new Among(random.Next(2) == 0, Enumerable.Range(0, 4).OrderBy(_ => random.Next()).Take(random.Next(1, 4)).ToArray())
            }
            : random.Next(4) == 0 ? new Not(Make(random, depth - 1)) : new Join(random.Next(2) == 0, Make(random, depth - 1), Make(random, depth - 1));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void TheEnglishMeansWhatTheCodeMeans(int seed)
    {
        var random = new Random(seed);
        var tests = Enumerable.Range(0, 120).Select(_ => Test.Make(random, 3)).ToList();
        var logic = Sources.Update(string.Join("\n", tests.Select(t => $"foreach (var q in queue) {{ if ({t.Code()}) score++; if ({t.Code()}) continue; score--; }}")),
            "private bool paused, debug, armed; private int wave, score; private List<int> queue = [];");
        var loops = logic.Frame().OfType<LoopStep>().ToList();
        Assert.That(loops, Has.Count.EqualTo(tests.Count));

        for (int i = 0; i < tests.Count; i++)
        {
            string straight = loops[i].Body.Steps.OfType<DecisionStep>().Single().Branches.Single().Condition;
            string turned = loops[i].Body.Steps.OfType<GuardStep>().Single().Condition;
            if (straight.Contains('…') || turned.Contains('…')) continue;
            for (int values = 0; values < 8 * 5; values++)
            {
                var flags = new Dictionary<string, bool> { ["paused"] = (values & 1) != 0, ["debug"] = (values & 2) != 0, ["armed"] = (values & 4) != 0 };
                bool holds = tests[i].Holds(flags, values / 8);
                Assert.That(new English(straight, flags, values / 8).Read(), Is.EqualTo(holds), $"{tests[i].Code()}\nreads as: {straight}\nwith wave {values / 8}, {string.Join(", ", flags)}");
                Assert.That(new English(turned, flags, values / 8).Read(), Is.EqualTo(!holds), $"not ({tests[i].Code()})\nreads as: {turned}\nwith wave {values / 8}, {string.Join(", ", flags)}");
            }
        }
    }

    // The plainest reading of the phrases: "and" binds tighter than "or", brackets first.
    private sealed class English(string text, Dictionary<string, bool> flags, int wave)
    {
        private int at;

        public bool Read()
        {
            bool result = Either();
            Assert.That(at, Is.EqualTo(text.Length), $"could not read all of: {text}");
            return result;
        }

        private bool Take(string word)
        {
            if (string.CompareOrdinal(text, at, word, 0, word.Length) != 0) return false;
            at += word.Length;
            return true;
        }

        private bool Either()
        {
            bool result = Both();
            while (Take(" or ")) result |= Both();
            return result;
        }

        private bool Both()
        {
            bool result = One();
            while (Take(" and ")) result &= One();
            return result;
        }

        private bool One()
        {
            if (Take("not ")) return !One();
            if (Take("(")) { bool inner = Either(); Assert.That(Take(")"), text); return inner; }
            foreach (var (name, value) in flags) if (Take(name)) return value;
            Assert.That(Take("wave "), $"at {at} of: {text}");
            if (Take("< ")) return wave < Number();
            if (Take("≤ ")) return wave <= Number();
            if (Take("> ")) return wave > Number();
            if (Take("≥ ")) return wave >= Number();
            Assert.That(Take("is "), $"at {at} of: {text}");
            if (Take("neither ")) { int first = Number(); Assert.That(Take(" nor "), text); return wave != first & wave != Number(); }
            if (Take("none of ")) return !Numbers().Contains(wave);
            return Take("not ") ? wave != Number() : Numbers().Contains(wave);
        }

        private List<int> Numbers()
        {
            var numbers = new List<int> { Number() };
            while (at + 4 < text.Length && (text[at..].StartsWith(", ", StringComparison.Ordinal) && char.IsDigit(text[at + 2]) || text[at..].StartsWith(" or ", StringComparison.Ordinal) && char.IsDigit(text[at + 4])))
            {
                at += text[at] == ',' ? 2 : 4;
                numbers.Add(Number());
            }
            return numbers;
        }

        private int Number()
        {
            Assert.That(at < text.Length && char.IsDigit(text[at]), $"at {at} of: {text}");
            return text[at++] - '0';
        }
    }
}
