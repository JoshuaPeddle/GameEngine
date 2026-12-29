using System.Globalization;
using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Tests;

// The same check for amounts: random arithmetic goes into English and is worked out again from it.
[Parallelizable(ParallelScope.All)]
public class ValueMeaningTests
{
    private static readonly string[] Names = ["score", "lives", "wave"];

    private abstract record Value
    {
        public sealed record Number(int N) : Value;
        public sealed record Name(string Of) : Value;
        public sealed record Minus(Value Inner) : Value;
        public sealed record Math(string Sign, Value Left, Value Right) : Value;
        public sealed record Pick(string Method, Value Left, Value Right) : Value;
        public sealed record Choice(string Flag, Value Yes, Value No) : Value;

        // Brackets only where C# needs them, so the words cannot lean on ones that happen to be there.
        public string Code(int level = 0) => this switch
        {
            Number n => n.N.ToString(CultureInfo.InvariantCulture),
            Name n => n.Of,
            Minus m => m.Inner is Minus ? $"-({m.Inner.Code()})" : $"-{m.Inner.Code(3)}",
            Math { Sign: "+" or "-" } m => Wrap(level > 1, $"{m.Left.Code(1)} {m.Sign} {m.Right.Code(2)}"),
            Math m => Wrap(level > 2, $"{m.Left.Code(2)} {m.Sign} {m.Right.Code(3)}"),
            Pick p => $"Math.{p.Method}({p.Left.Code()}, {p.Right.Code()})",
            Choice c => Wrap(level > 0, $"{c.Flag} ? {c.Yes.Code()} : {c.No.Code()}"),
            _ => throw new InvalidOperationException()
        };

        private static string Wrap(bool needed, string code) => needed ? $"({code})" : code;

        public long Work(Dictionary<string, long> numbers, Dictionary<string, bool> flags) => this switch
        {
            Number n => n.N,
            Name n => numbers[n.Of],
            Minus m => -m.Inner.Work(numbers, flags),
            Math m => m.Sign switch
            {
                "+" => m.Left.Work(numbers, flags) + m.Right.Work(numbers, flags),
                "-" => m.Left.Work(numbers, flags) - m.Right.Work(numbers, flags),
                "*" => m.Left.Work(numbers, flags) * m.Right.Work(numbers, flags),
                _ => m.Right.Work(numbers, flags) is not 0 and var by ? m.Left.Work(numbers, flags) % by : 0
            },
            Pick p => p.Method == "Max" ? System.Math.Max(p.Left.Work(numbers, flags), p.Right.Work(numbers, flags)) : System.Math.Min(p.Left.Work(numbers, flags), p.Right.Work(numbers, flags)),
            Choice c => flags[c.Flag] ? c.Yes.Work(numbers, flags) : c.No.Work(numbers, flags),
            _ => throw new InvalidOperationException()
        };

        public static Value Make(Random random, int depth) => depth == 0 || random.Next(5) == 0
            ? random.Next(2) == 0 ? new Number(random.Next(1, 9)) : new Name(Names[random.Next(3)])
            : random.Next(6) switch
            {
                0 => new Minus(Make(random, depth - 1)),
                1 => new Pick(random.Next(2) == 0 ? "Max" : "Min", Make(random, depth - 1), Make(random, depth - 1)),
                2 => new Choice(random.Next(2) == 0 ? "paused" : "armed", Make(random, depth - 1), Make(random, depth - 1)),
                3 => new Math("%", Make(random, depth - 1), Make(random, 0)),
                _ => new Math(new[] { "+", "-", "*" }[random.Next(3)], Make(random, depth - 1), Make(random, depth - 1))
            };
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void TheAmountInWordsIsTheAmountInCode(int seed)
    {
        var random = new Random(seed);
        var values = Enumerable.Range(0, 150).Select(_ => Value.Make(random, 3)).ToList();
        var logic = Sources.Update(string.Join("\n", values.Select(v => $"total = {v.Code()};")), "private long total; private int score, lives, wave; private bool paused, armed;");
        var said = logic.Frame().OfType<ActionStep>().Where(s => s.Source.Code.StartsWith("total", StringComparison.Ordinal)).ToList();
        Assert.That(said, Has.Count.EqualTo(values.Count));

        int read = 0;
        for (int i = 0; i < values.Count; i++)
        {
            string words = said[i].Text["Total = ".Length..];
            if (words.Contains('…')) continue;
            read++;
            for (int turn = 0; turn < 24; turn++)
            {
                var numbers = Names.ToDictionary(n => n, _ => (long)random.Next(-6, 7));
                var flags = new Dictionary<string, bool> { ["paused"] = (turn & 1) != 0, ["armed"] = (turn & 2) != 0 };
                Assert.That(new English(words, numbers, flags).Read(), Is.EqualTo(values[i].Work(numbers, flags)), $"{values[i].Code()}\nreads as: {words}\nwith {string.Join(", ", numbers)}, {string.Join(", ", flags)}");
            }
        }
        Assert.That(read, Is.GreaterThan(100));
    }

    private sealed class English(string text, Dictionary<string, long> numbers, Dictionary<string, bool> flags)
    {
        private int at;

        public long Read()
        {
            long result = Choice();
            Assert.That(at, Is.EqualTo(text.Length), $"could not read all of: {text}");
            return result;
        }

        private bool Take(string word)
        {
            if (string.CompareOrdinal(text, at, word, 0, word.Length) != 0) return false;
            at += word.Length;
            return true;
        }

        private void Need(string word) => Assert.That(Take(word), $"no \"{word}\" at {at} of: {text}");

        private long Choice()
        {
            long yes = Sum();
            if (!Take(" if ")) return yes;
            bool turned = Take("not ");
            bool holds = Take("paused") ? flags["paused"] : Take("armed") && flags["armed"];
            Need(", otherwise ");
            long no = Choice();
            return holds != turned ? yes : no;
        }

        private long Sum()
        {
            long total = Product();
            while (true)
                if (Take(" + ")) total += Product();
                else if (Take(" - ")) total -= Product();
                else return total;
        }

        private long Product()
        {
            long total = One();
            while (Take(" × ")) total *= One();
            return total;
        }

        private long One()
        {
            if (Take("-")) return -One();
            if (Take("(")) { long inner = Choice(); Need(")"); return inner; }
            if (Take("the larger of ")) { long a = Sum(); Need(" and "); return Math.Max(a, Sum()); }
            if (Take("the smaller of ")) { long a = Sum(); Need(" and "); return Math.Min(a, Sum()); }
            if (Take("the remainder of ")) { long a = One(); Need(" ÷ "); long by = One(); return by == 0 ? 0 : a % by; }
            foreach (var (name, value) in numbers) if (Take(name)) return value;
            int start = at;
            while (at < text.Length && char.IsDigit(text[at])) at++;
            Assert.That(at, Is.GreaterThan(start), $"no amount at {at} of: {text}");
            return long.Parse(text[start..at], CultureInfo.InvariantCulture);
        }
    }
}
