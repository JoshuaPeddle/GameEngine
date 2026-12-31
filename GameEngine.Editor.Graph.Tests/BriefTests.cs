using System.Text.RegularExpressions;
using GameEngine.Editor.Graph.Front;
using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Tests;

// The first page of a game makes claims to somebody who will not check them. So this does, for
// every scene there is, against the code and the steps and not against what the writer thinks.
[Parallelizable(ParallelScope.All)]
public class BriefTests
{
    private static IEnumerable<string> Scenes => Sources.DemoScenes;

    private static GameBrief Page(string name) => BriefWriter.Write(Sources.Demo.Extract(name));

    private static IEnumerable<BriefLine> Lines(string name) => Page(name).All.SelectMany(s => s.Lines);

    private static BriefLine Line(GameBrief page, BriefPart part, string lead) => page.All.Where(s => s.Part == part).SelectMany(s => s.Lines).First(l => l.Lead == lead);

    // Every piece between the holes of a quotation is written in the game's code as it stands there.
    [TestCaseSource(nameof(Scenes))]
    public void QuotationsAreTheGamesOwnWords(string name)
    {
        var written = Sources.Demo.Compilation.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantTokens()).Where(t => t.IsKind(SyntaxKind.StringLiteralToken) || t.IsKind(SyntaxKind.InterpolatedStringTextToken))
            .Select(t => Regex.Replace(t.ValueText.ReplaceLineEndings(" "), @"\s+", " ").Trim()).Where(t => t.Length > 0).ToHashSet();
        var page = Page(name);
        foreach (var quote in page.All.SelectMany(s => s.Lines).Select(l => l.Quote).OfType<string>().Concat(page.Opening))
            foreach (var piece in Regex.Split(quote, @"\{[^}]*\}").Select(p => Regex.Replace(p, @"\s+", " ").Trim()).Where(p => p.Length > 1))
                Assert.That(written.Any(w => w.Contains(piece, StringComparison.OrdinalIgnoreCase) || piece.Contains(w, StringComparison.OrdinalIgnoreCase) && w.Length > 3), piece);
    }

    // A condition is said, or its absence is marked, and the details always have it.
    [TestCaseSource(nameof(Scenes))]
    public void AConditionThatIsLeftOutLeavesItsMark(string name)
    {
        foreach (var line in Lines(name))
        {
            string details = string.Join("\n", line.Details);
            foreach (string condition in line.Rule)
            {
                Assert.That(details.Contains(condition, StringComparison.Ordinal) || line.Text.Contains(condition, StringComparison.Ordinal), $"{line.Lead}: {condition} is nowhere");
                bool isSaid = Parts(condition).All(p => line.Text.Contains(Bare(p), StringComparison.Ordinal) || SaysTheKey(line, p));
                Assert.That(isSaid || line.Shown.EndsWith('…'), $"{line.Lead}: \"{line.Shown}\" does not say that it needs {condition}");
            }
        }

        // "W or Space is down" is what "Hold W or Space" says.
        static bool SaysTheKey(BriefLine line, string p) => Regex.Match(p, "^(.+) is down$") is { Success: true } key && line.Lead.StartsWith("Hold ", StringComparison.Ordinal) && line.Lead.Contains(key.Groups[1].Value, StringComparison.Ordinal);

        static IEnumerable<string> Parts(string c) => Regex.Split(c, " and ").Select(p => p.Trim('(', ')'));
        // "beside (Elder)" is shown as "beside the Elder".
        static string Bare(string p) => Regex.Replace(p, @"^([a-z]+) \(([A-Z][\w ]*)$", "$1 the $2");
    }

    // The same from the other side: whatever the code behind a key asks, without what the writer noted.
    [TestCaseSource(nameof(Scenes))]
    public void WhatAKeyAsksIsOnItsLine(string name)
    {
        var logic = Sources.Demo.Extract(name).Logic;
        var lines = Page(name).Sections.Where(s => s.Part == BriefPart.Controls).SelectMany(s => s.Lines).ToList();
        foreach (var item in logic.Events.Where(e => e.Kind is TriggerKind.Key))
        {
            if (lines.FirstOrDefault(l => l.Target == item.Id && l.Lead != "The game says") is not { } line) continue;
            var asked = item.Body.Descendants().SelectMany(s => s switch { GuardStep { IsSafety: false } g => [g.Condition], DecisionStep d => d.Branches.Where(b => !b.IsOtherwise && !b.IsSafety).Select(b => b.Condition), _ => Enumerable.Empty<string>() })
                .SelectMany(c => c.Split(" and ")).Select(c => c.Trim('(', ')')).Where(c => !Regex.IsMatch(c, " (is down|is up|was pressed|was let go)$")).Distinct().ToList();
            foreach (string condition in asked)
                if (!line.Text.Contains(condition, StringComparison.Ordinal)) Assert.That(line.Shown, Does.EndWith("…"), $"{line.Lead}: \"{line.Shown}\" does not say that it asks whether {condition}");
        }
    }

    // The place a line leads to exists, and the code there is the code of the claim.
    [TestCaseSource(nameof(Scenes))]
    public void EveryLineLeadsToACardThatIsThere(string name)
    {
        var logic = Sources.Demo.Extract(name).Logic;
        var spans = logic.Bodies.SelectMany(b => b.Descendants()).Select(s => (s.Source.FilePath, s.Source.Start)).Concat(logic.Machines.SelectMany(m => m.Transitions).Select(t => (t.Source.FilePath, t.Source.Start)))
            .Concat(logic.Events.Select(e => (e.Source.FilePath, e.Source.Start))).Append((logic.Source.FilePath, logic.Source.Start)).ToHashSet();
        foreach (var line in Lines(name))
        {
            Assert.That(line.Target.StartsWith("state:", StringComparison.Ordinal) ? logic.Machines.Any(m => m.States.Any(s => line.Target == $"state:{m.Name}:{s}"))
                : line.Target == GameBrief.WholeScene || logic.Methods.ContainsKey(line.Target) || logic.Events.Any(e => e.Id == line.Target), line.Target);
            Assert.That(spans, Does.Contain((line.Source.FilePath, line.Source.Start)), line.Lead);
            if (line.Step is { } step) Assert.That(spans, Does.Contain((step.FilePath, step.Start)), line.Lead);
        }
    }

    // What makes a number go up or down is checked with the compiler: the behaviour named really
    // adds to it or takes from it.
    [TestCaseSource(nameof(Scenes))]
    public void WhatChangesANumberReallyDoes(string name)
    {
        var logic = Sources.Demo.Extract(name).Logic;
        foreach (var line in Page(name).Sections.Where(s => s.Part == BriefPart.Counts).SelectMany(s => s.Lines))
        {
            string text = line.Text;
            foreach (Match said in Regex.Matches(text, @"(?<title>[a-z][a-z0-9 ]*?) \((?<amount>[+−][\d.]+)\)"))
            {
                string title = Regex.Replace(said.Groups["title"].Value, "^.*(with|and) ", "");
                var code = logic.Methods.Values.Where(m => (m.Title.Equals(title, StringComparison.OrdinalIgnoreCase) || m.Title.Equals("Handle " + title, StringComparison.OrdinalIgnoreCase))).Select(m => m.Source.Code).Concat(logic.Events.Where(e => e.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).Select(e => e.Source.Code)).ToList();
                Assert.That(code, Is.Not.Empty, title);
                string amount = said.Groups["amount"].Value;
                bool up = amount[0] == '+';
                string number = amount[1..];
                Assert.That(code.Any(c => number == "1" && c.Contains(up ? "++" : "--") || Regex.IsMatch(c, $@"{(up ? @"\+" : "-")}=? ?{Regex.Escape(number)}\b")), $"{title} {amount}");
            }
        }
    }

    [TestCaseSource(nameof(Scenes))]
    public void EveryKeyAndButtonOfTheGameIsOnThePage(string name)
    {
        var logic = Sources.Demo.Extract(name).Logic;
        string page = string.Join("\n", Lines(name).Select(l => l.Lead + "\n" + l.Text + "\n" + string.Join("\n", l.Details)));
        foreach (var item in logic.Events.Where(e => e.Kind == TriggerKind.Key))
            foreach (Match key in Regex.Matches(Regex.Replace(item.Title, "( pressed| let go|, checked every frame|While | is down| is up| or let go)", ""), @"[A-Za-z0-9]+"))
                if (key.Value != "or") Assert.That(page, Does.Contain(key.Value), item.Title);
        foreach (var button in logic.Events.Where(e => e.Kind == TriggerKind.Button)) Assert.That(page, Does.Contain(button.Title));
    }

    // Read by hand from Emberbrook's code: `QuestTitle`, and who has to be done before whom.
    [Test]
    public void EmberbrooksQuestsHaveTheirNamesAndTheirOrder()
    {
        var story = Page("SceneEmberbrook").Story;

        Assert.That(story.Select(s => (s.Title, s.Note)), Is.EqualTo(new[]
        {
            ("THE COPPER PROMISE", "from the start"), ("Bridge", "after THE COPPER PROMISE"), ("THE SUNKEN BELL", "after THE COPPER PROMISE"),
            ("RIVER'S BOUNTY", "after THE SUNKEN BELL"), ("THE ASHEN TRAIL", "after RIVER'S BOUNTY")
        }));
        Assert.That(story[0].Lines[0].Quote, Is.EqualTo("Elin: Mine six copper ore, forge a sword, then defeat three mosslings. I'll pay 40 coins."));
        Assert.That(story[1].Lines[^1].Text, Does.Contain("“4 logs + 1 bar”, when count of Log ≥ 4 and count of Bar ≥ 1; or “Repair / 45c”, when beside the Merchant and coins ≥ 45"));
    }

    [Test]
    public void VoidSiegeIsToldAsAPlayerWould()
    {
        var page = Page("SceneVoidSiege");

        Assert.That(Line(page, BriefPart.Controls, "Hold W or Up, S or Down, A or Left, D or Right").Shown, Is.EqualTo("move the player"));
        Assert.That(Line(page, BriefPart.Controls, "Space").Shown, Is.EqualTo("start wave when phase is Ready; dash when phase is Combat …"));
        Assert.That(Line(page, BriefPart.Ends, "Victory").Shown, Is.EqualTo("when enemies remaining is 0 and wave is 5 …"));
        Assert.That(Line(page, BriefPart.Counts, "Wave, out of 5").Shown, Is.EqualTo("goes up with start wave (+1)"));
        Assert.That(page.Sections[1].Lines[0].Quote, Does.StartWith("WASD / ARROWS move  SPACE dash  E EMP"));
    }

    // The enemy has a component of the same kind, with values of its own.
    [Test]
    public void AKeyMovesOnlyWhatItWasBoundTo()
    {
        Assert.That(Line(Page("SceneSideScroll2"), BriefPart.Controls, "Hold W or Space").Shown, Is.EqualTo("move the player when player can jump and |player velocity Y| < 0.1"));
    }

    // No stages, no story: it says what there is, and that there is nothing more.
    [Test]
    public void AGameWithoutStagesGetsAShortHonestPage()
    {
        var snake = Page("SceneSnake");
        Assert.That((snake.Round, snake.Story.Count), Is.EqualTo(((StateMachine?)null, 0)));
        Assert.That(snake.Sections.Single(s => s.Part == BriefPart.Ends).Lines.Select(l => $"{l.Lead} {l.Shown}"), Is.EqualTo(new[] { "It starts over when snake head hits wall …", "It starts over when snake head hits snake body …" }));

        Assert.That(Line(Page("ScenePong"), BriefPart.Ends, "Nothing found").Text, Is.EqualTo("no step that ends the game or starts it over by itself"));
    }

    // Up asks nothing and down does, so one line for both may not sound as if neither did.
    [Test]
    public void KeysOnOneLineThatAskDifferentThingsLeaveAMark()
    {
        var (_, scene) = Sources.Scene("""
            private bool alive = true; private double way; private Entity hero = null!;
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
            {
                hero = entities.CreateEntity("hero"); hero.AddComponent(new CTransform());
                input.AddAction(GeKeys.W, "Up"); input.OnPressed("Up", () => way = -1);
                input.AddAction(GeKeys.S, "Down"); input.OnPressed("Down", () => { if (alive) way = 1; });
            }
            public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { hero.GetComponent<CTransform>().Velocity = new Vec2(0, way * 100); }
            """);

        var line = BriefWriter.Write(scene).Sections.Single(s => s.Part == BriefPart.Controls).Lines.Single();
        Assert.That((line.Lead, line.Shown), Is.EqualTo(("W, S", "set how the hero moves …")));
        Assert.That(string.Join("\n", line.Details), Does.Contain("if alive"));
    }

    [Test]
    public void ATitleIsOnlyGivenToTheStagesItGoesWith()
    {
        // The second line has a title of its own nowhere, so it keeps the name of its variable.
        var (_, scene) = Sources.Scene("""
            private int hunt, repair; private CText title = new("", 20);
            private string Title => hunt < 2 ? "THE HUNT" : "HOME";
            public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> reset)
            {
                input.AddAction(GeKeys.H, "Hunt"); input.OnPressed("Hunt", () => { if (hunt == 0) hunt = 1; else if (hunt == 1) hunt = 2; });
                input.AddAction(GeKeys.R, "Repair"); input.OnPressed("Repair", () => { if (hunt == 2 && repair == 0) repair = 1; else if (repair == 1) repair = 2; });
            }
            public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { title.Text = Title; }
            """);

        Assert.That(BriefWriter.Write(scene).Story.Select(s => (s.Title, s.Note)), Is.EqualTo(new[] { ("THE HUNT", "from the start"), ("Repair", "after THE HUNT") }));
    }
}
