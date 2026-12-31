using System.Text.RegularExpressions;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Front;

public sealed partial class BriefWriter
{
    private sealed record Control(LogicEvent Event, string Keys, bool IsHeld);

    private List<BriefLine> Controls()
    {
        var controls = logic.Events.Where(e => e.Kind is TriggerKind.Key or TriggerKind.Pointer && e.Body.Steps.Count > 0).Select(e => new Control(e, Keys(e.Title, out bool held), held)).ToList();
        var actions = controls.Select(c => c.Event.Action).OfType<string>().Select(Words.Lower).ToList();
        // "SiegeDash", "SiegePulse": what every name begins with says nothing about any of them.
        string? shared = actions.Count > 2 && actions.All(a => a.Contains(' ')) && actions.Select(a => a.Split(' ')[0]).Distinct().Count() == 1 ? actions[0].Split(' ')[0] + " " : null;
        // A condition that stands before every key says when there is play at all.
        var always = controls.Where(c => c.Event.Kind == TriggerKind.Key).SelectMany(c => c.Event.Body.Steps.OfType<DecisionStep>().Take(1)).Select(d => d.Branches[0].Condition).GroupBy(c => c).Where(g => g.Count() > 2).Select(g => g.Key).ToHashSet();

        var lines = new List<BriefLine>();
        if (Help(controls) is { } help) lines.Add(help);
        foreach (var group in controls.GroupBy(c => Kept(c) is { } value ? "kept " + value[..value.LastIndexOf(' ')] : facts.Moves.TryGetValue(c.Event.Id, out var moved) && IsPlain(c.Event) ? $"{c.IsHeld} {string.Join(";", moved.Select(Thing).Distinct())}" : c.Event.Body.Steps is [ActionStep { Target: { } same }] ? same : c.Event.Id))
        {
            var first = group.First();
            var names = group.Select(c => Called(c.Event)).ToList();
            bool tells = group.Count() > 1 && names.All(n => n != null) && names.Distinct().Count() == names.Count && !(facts.Moves.ContainsKey(first.Event.Id) && IsPlain(first.Event));
            string keys = string.Join(", ", group.Select(c => tells ? $"{c.Keys} ({Called(c.Event)})" : c.Keys).Distinct());
            var details = group.SelectMany(c => steps.Where(s => s.Owner == c.Event.Id).Select(s => (group.Count() > 1 ? c.Keys + ": " : "") + Detail(s))).OfType<string>().ToList();
            var line = new BriefLine(first.IsHeld ? "Hold " + keys : keys, "", first.Event.Source, first.Event.Id) { Details = details };
            if (facts.Moves.TryGetValue(first.Event.Id, out var moves) && IsPlain(first.Event) && (first.IsHeld || Called(first.Event) == null || moves.Any(m => Thing(m) != "something")))
            {
                string things = Words.List(moves.Select(Thing).Distinct().Take(3).ToList(), "and");
                var told = line with { Text = things == "something" ? "move" : first.IsHeld ? $"move {things}" : $"set how {things} {(moves.Select(Thing).Distinct().Count() > 1 ? "move" : "moves")}", Step = moves[0].Source };
                // What all of these keys ask first is said. Anything that only some of them ask leaves its mark.
                var asked = group.SelectMany(c => steps.Where(s => s.Owner == c.Event.Id && s.Step is ActionStep a && Tells(a))).Select(s => s.Rule).DistinctBy(r => string.Join('\n', r.Select(n => n.Whole))).ToList();
                lines.Add(asked is [var same] ? Rule(told, same, null, _ => true) : told with { IsShort = asked.Count > 1, Rule = asked.SelectMany(r => r).Select(r => r.Whole).Where(r => !OwnKey().IsMatch(r)).Distinct().ToList() });
                continue;
            }
            // The engine moves things by such a value itself, which the game's code does not show.
            if (Kept(first) != null)
            {
                lines.Add(line with { Text = "set " + Words.List(group.Select(c => Kept(c)!).Distinct().ToList(), "and") });
                continue;
            }
            lines.Add(Outcomes(line, first.Event, Called, always, group.Count() > 1));

            string? Called(LogicEvent e) => e.Action is { } name && name.All(char.IsLetterOrDigit) && Words.Lower(name) is var words ? shared != null && words.StartsWith(shared, StringComparison.Ordinal) ? words[shared.Length..] : words : null;
        }
        return lines;
    }

    // The one value a held key sets, when nothing in the game's code was found to move by it.
    private string? Kept(Control c) => c.IsHeld && !facts.Moves.ContainsKey(c.Event.Id) && IsPlain(c.Event)
        && c.Event.Body.Descendants().OfType<ActionStep>().Select(a => a.Subject).OfType<string>().Distinct().ToList() is [var only] && only.Contains(' ') ? only : null;

    // Nothing but values that are set, so what moves because of them is the news.
    private static bool IsPlain(LogicEvent e) => e.Body.Descendants().All(s => s is ActionStep { Kind: StepKind.State or StepKind.Motion or StepKind.Detail or StepKind.Visual, Target: null } or DecisionStep or GuardStep or StopStep);

    private static string Thing(ActionStep moved)
    {
        string subject = SceneFactsFinder.MovedThing(moved);
        return subject is "" or "transform" or "it" or "movement" ? "something" : "the " + subject;
    }

    private static string Keys(string title, out bool held)
    {
        held = title.EndsWith(", checked every frame", StringComparison.Ordinal) || title.StartsWith("While ", StringComparison.Ordinal) && title.EndsWith(" is down", StringComparison.Ordinal);
        return title switch
        {
            _ when title.EndsWith(", checked every frame", StringComparison.Ordinal) => title[..^21],
            _ when title.StartsWith("While ", StringComparison.Ordinal) && held => title[6..^8],
            "Pointer pressed" => "Click", "Pointer moved" => "Move the pointer", "Pointer released" => "Let go of the pointer",
            _ when title.EndsWith(" pressed", StringComparison.Ordinal) => title[..^8],
            _ when title.EndsWith(" pressed or let go", StringComparison.Ordinal) => title[..^18],
            _ => title
        };
    }

    // What a key does, once for each way it can go: the behaviour it starts, or else the name the
    // code has for the action.
    private BriefLine Outcomes(BriefLine line, LogicEvent item, Func<LogicEvent, string?> called, HashSet<string> always, bool several)
    {
        var said = new List<string>();
        var whole = new List<string>();
        var names = new List<string>();
        bool isShort = false;
        string? quote = null;
        // `Click` does nothing but call `Click`: what that does is the answer.
        string owner = item.Body.Descendants().OfType<ActionStep>().Where(Tells).ToList() is [{ Target: { } inside }] && logic.Methods.TryGetValue(inside, out var same) && same.Title.Equals(line.Lead, StringComparison.OrdinalIgnoreCase) ? inside : item.Id;
        var ways = steps.Where(s => s.Owner == owner && s.Step is ActionStep a && Tells(a)).GroupBy(s => string.Join('\n', s.Rule.Select(r => r.Whole))).ToList();
        bool anyCalls = ways.Any(w => w.Any(s => IsBehaviour((ActionStep)s.Step)));
        foreach (var way in ways)
        {
            // A value kept for the next frame, beside what the key is for.
            if (anyCalls && way.All(s => ((ActionStep)s.Step).Kind == StepKind.State)) { isShort = true; continue; }
            var rule = way.First().Rule.Where(r => !always.Contains(r.Whole)).ToList();
            var parts = way.Select(s => (ActionStep)s.Step).ToList();
            // Set first and called after: then the call is a side of it, as the burst of a dash is.
            var calls = parts[0].Kind == StepKind.State && called(item) != null && !several ? [] : parts.Where(IsBehaviour).ToList();
            var named = calls.Count > 0 ? calls.Select(a => Deed(logic.Methods[a.Target!].Title)).Distinct().ToList()
                : parts.Where(a => a.Kind is StepKind.Scene or StepKind.Say or StepKind.Spawn or StepKind.Remove).Select(a => a.Kind == StepKind.Say ? "say something" : Doing(a.Text)).Distinct().ToList();
            if (named.Count == 0) named = [several || called(item) is not { } name ? Low(Setting(parts[0])) : name];
            // What a behaviour asks before it does anything is a rule for the key too.
            if (calls is [var only]) rule.AddRange(Needs(FirstAsked(logic.Methods[only.Target!].Body)));
            names.AddRange(named);
            if (named.Count > 2) { named = named.Take(2).ToList(); isShort = true; }
            var told = Rule(new BriefLine("", Words.List(named, "and"), line.Source, line.Target), rule, null, _ => true);
            isShort |= told.IsShort || way.First().Rule.Any(r => always.Contains(r.Whole));
            if (!said.Contains(told.Text)) said.Add(told.Text);
            whole.AddRange(told.Details.Select(d => $"{Words.List(named, "and")}: {d}"));
            // With several ways it would not be clear which of them the game says it for.
            if (ways.Count == 1) quote = calls is [var speaking] ? Said(new LogicBlock(logic.Methods[speaking.Target!].Body.Steps.ToList())) : Said(way.First().Block);
        }
        // A click does another thing in every place, and all those places say less than the things.
        if (item.Kind == TriggerKind.Pointer && said.Count > 2) { said = ["one of: " + string.Join(", ", names.Distinct())]; isShort = true; }
        if (said.Count > MostInALine) { said = said.Take(MostInALine).ToList(); isShort = true; }
        string? name2 = called(item);
        // The code's own word for it helps when the behaviour is called something else.
        string lead = name2 != null && !several && !said.Any(s => s.Contains(name2, StringComparison.OrdinalIgnoreCase)) ? $"{line.Lead} ({name2})" : line.Lead;
        return line with { Lead = lead, Text = said.Count == 0 ? "changes only how things look" : string.Join("; ", said), IsShort = isShort, Details = [.. whole.Distinct(), .. line.Details], Quote = quote };
    }

    // "Handle snake head food collision": every behaviour handles something, so that says nothing.
    private static string Deed(string title) => title.StartsWith("Handle ", StringComparison.Ordinal) ? title[7..] : Low(title);

    private static string Doing(string text) => OneSet().Replace(text, "") is var plain && plain == "Restart this scene" ? "start over" : Low(plain);

    private bool IsBehaviour(ActionStep a) => a.Kind == StepKind.Call && a.Target != null && logic.Methods.TryGetValue(a.Target, out var m) && !m.IsCosmetic
        // One that only plays a sound is part of how things feel, as looks are.
        && !m.Body.Descendants().OfType<ActionStep>().All(s => s.Kind is StepKind.Sound or StepKind.Timer or StepKind.Detail or StepKind.Visual || s.Subject?.Contains("sound", StringComparison.Ordinal) == true);

    private static string Setting(ActionStep a) => a.Kind == StepKind.State && a.Subject != null && !a.Text.Contains(" becomes ", StringComparison.Ordinal) ? "set " + a.Subject : a.Text;

    private static List<string> FirstAsked(LogicBlock body) => body.Steps.TakeWhile(s => s is GuardStep or ActionStep { Kind: StepKind.Detail } || s is DecisionStep { Branches: [var only] } && only.Body.Steps.LastOrDefault() is StopStep)
        .OfType<GuardStep>().Where(g => !g.IsSafety).Select(g => g.Condition).ToList();

    private static bool Tells(ActionStep a) => a.Kind is not (StepKind.Detail or StepKind.Visual or StepKind.Sound or StepKind.Timer or StepKind.Code) && !(a.Kind == StepKind.Call && a.Target == null);

    private static string? Detail(Placed s) => s.Step switch
    {
        ActionStep { Kind: StepKind.Detail or StepKind.Visual } => null,
        ActionStep a => a.Text + (s.Rule.Count == 0 ? "" : ", if " + Words.All(s.Rule.Select(r => r.Whole))),
        _ => null
    };

    // A text on the screen that names most of the keys is the game explaining itself.
    private BriefLine? Help(List<Control> controls)
    {
        var keys = controls.Where(c => c.Event.Kind == TriggerKind.Key).SelectMany(c => c.Keys.Split([" or ", ", "], StringSplitOptions.RemoveEmptyEntries)).Select(k => k.Trim()).Distinct().ToList();
        if (keys.Count < 3) return null;
        var texts = steps.Where(s => s.Step is ActionStep).SelectMany(s => ((ActionStep)s.Step).Shows.Select(t => (Step: s, t.Text, t.When)))
            .Select(t => (t.Step, t.Text, t.When, Named: keys.Count(k => Regex.IsMatch(t.Text, $@"(?<![A-Za-z]){Regex.Escape(k)}(?![A-Za-z])", k.Length > 1 ? RegexOptions.IgnoreCase : RegexOptions.None)))).Where(t => t.Named >= Math.Max(3, keys.Count / 5)).OrderByDescending(t => t.Named).ToList();
        if (texts.Count == 0) return null;
        var (step, text, when, _) = texts[0];
        return new BriefLine("The game says", when == null ? "" : "when " + when, step.Step.Source, step.Owner) { Quote = Spaces().Replace(text.Trim(), "  "), Step = step.Step.Source, Rule = when == null ? [] : [when], Details = [] };
    }

    private List<BriefLine> Buttons()
    {
        var buttons = logic.Events.Where(e => e.Kind == TriggerKind.Button).ToList();
        var notes = buttons.ToDictionary(e => e.Id, e => e.Note == null ? [] : Visible().Replace(e.Note, "").Split(" and ").ToList());
        // "Not on the welcome page" stands before most of them and tells nothing about one.
        var usual = notes.Values.SelectMany(n => n.Distinct()).GroupBy(n => n).Where(g => g.Count() * 3 > buttons.Count).Select(g => g.Key).ToHashSet();
        return buttons.GroupBy(e => notes[e.Id].FirstOrDefault(n => !usual.Contains(n) && !n.StartsWith("not ", StringComparison.Ordinal)) ?? "").OrderBy(g => g.Key.Length == 0).ThenByDescending(g => g.Count()).Select(g => new BriefLine(
            g.Key.Length == 0 ? "Elsewhere" : "When " + g.Key.Trim('(', ')'), string.Join(", ", g.Select(e => Caption(e.Title)).Where(t => t.Length > 1).Distinct()), g.First().Source, g.First().Id)
            { IsShort = g.Any(e => notes[e.Id].Count > (g.Key.Length == 0 ? 0 : 1)), Details = g.Select(e => e.Title + (e.Note == null ? "" : ", " + e.Note)).ToList() }).Where(l => l.Text.Length > 0).ToList();
    }

    private static string Caption(string title) => Holes().Replace(title, "").Trim('<', '>', ' ', ':', '/', '…');

    // Numbers the game writes on the screen are the ones it wants a player to follow.
    private List<BriefLine> Counts()
    {
        var lines = new List<BriefLine>();
        foreach (var (step, name, label, most) in OnScreen())
        {
            var changes = steps.Where(s => s.Step is ActionStep { Kind: StepKind.State } a && a.Subject == name).Select(s => (Place: s, Way: Way((ActionStep)s.Step, name))).Where(c => c.Way != 0).ToList();
            if (changes.Count == 0) continue;
            var parts = new List<string>();
            bool isShort = false;
            foreach (var (way, word) in new[] { (1, "up"), (-1, "down") })
            {
                var these = changes.Where(c => c.Way == way).GroupBy(c => c.Place.Owner).ToList();
                if (these.Count == 0) continue;
                // What happens by itself has no name of its own, only its condition.
                bool ByItself(Placed p) => p.Title == "Every frame";
                var named = these.Where(g => !ByItself(g.First().Place)).Take(MostInALine).Select(g => Where(g.First().Place) + Amount(g.Select(c => (ActionStep)c.Place.Step).ToList())).Distinct().ToList();
                var alone = these.Where(g => ByItself(g.First().Place)).Select(g => g.First().Place.Rule.Count == 0 ? "with time" : g.First().Place.Rule.SelectMany(r => Split(r.Said)).LastOrDefault(r => !Clock().IsMatch(r) && !Inside().IsMatch(r) && r.Length <= LongestCondition) is { } last ? "when " + Plainly(last) : "by itself").Distinct().ToList();
                if (these.Count - alone.Count > MostInALine) named.Add($"{these.Count - alone.Count - MostInALine} more");
                parts.Add($"{word} " + string.Join(", and ", new[] { named.Count == 0 ? "" : "with " + Words.List(named, "and"), Words.List(alone, "and") }.Where(p => p.Length > 0)));
                isShort |= these.Count > MostInALine || these.Any(g => g.Any(c => c.Place.Rule.Count > 0));
            }
            lines.Add(new BriefLine(Words.Sentence(label.ToLowerInvariant()) + (most == null ? "" : $", out of {most}"), "goes " + string.Join("; ", parts), changes[0].Place.Step.Source, changes[0].Place.Owner)
                { IsShort = isShort, Step = changes[0].Place.Step.Source, Details = [.. label.Equals(name, StringComparison.OrdinalIgnoreCase) ? [] : new[] { $"The code calls it {name}." }, .. changes.Select(c => $"{c.Place.Title}: {Detail(c.Place)}")] });
        }
        return lines;

        string Where(Placed p) => logic.Events.Any(e => e.Id == p.Owner) ? $"“{p.Title}”" : Deed(p.Title);

        string Amount(List<ActionStep> all) => all is [var one] && Plain().Match(one.Text) is { Success: true } m ? $" ({m.Value.Replace('-', '−')})" : "";
    }

    private static int Way(ActionStep a, string name) => a.Text switch
    {
        var t when Plain().Match(t) is { Success: true } m => m.Value[0] == '+' ? 1 : -1,
        var t when t.StartsWith("Add ", StringComparison.Ordinal) || t.Contains(": add ", StringComparison.Ordinal) => 1,
        var t when t.StartsWith("Take ", StringComparison.Ordinal) || t.Contains(": take away ", StringComparison.Ordinal) => -1,
        _ => 0
    };

    private IEnumerable<(Placed Step, string Name, string Label, string? Most)> OnScreen()
    {
        var seen = new HashSet<string>();
        foreach (var step in steps)
            if (step.Step is ActionStep { Kind: not StepKind.Say } a)
                foreach (var shown in a.Shows)
                    if (!ShownTexts.HasWords(shown.Text)) { foreach (Match m in Alone().Matches(shown.Text)) if (seen.Add(m.Groups[1].Value)) yield return (step, m.Groups[1].Value, m.Groups[1].Value, null); }
                    else foreach (Match m in Labelled().Matches(shown.Text))
                        if (seen.Add(m.Groups["name"].Value)) yield return (step, m.Groups["name"].Value, m.Groups["label"].Value, m.Groups["most"] is { Success: true } most ? most.Value : null);
    }

    private List<BriefLine> Ends(StateMachine? round)
    {
        var lines = new List<BriefLine>();
        if (round != null)
            foreach (var t in round.Transitions.Where(t => IsLast(round, t.To)).DistinctBy(t => (t.To, string.Join('\n', t.Rule))))
                lines.Add(Rule(new BriefLine(t.To, "", t.Source, StateMap2(round, t.To)), Needs(t.Rule), t.Trigger, _ => true) with { Quote = SaidAt(t.Source) });

        // The scene starts over or gives way to another, other than by a key made for that.
        foreach (var s in steps.Where(s => s.Step is ActionStep { Kind: StepKind.Scene } && logic.Events.FirstOrDefault(e => e.Id == s.Owner)?.Kind is not (TriggerKind.Key or TriggerKind.Button or TriggerKind.Pointer)))
        {
            var line = Rule(new BriefLine(Words.Sentence(Doing(((ActionStep)s.Step).Text)) is "Start over" ? "It starts over" : OneSet().Replace(((ActionStep)s.Step).Text, ""), "", s.Step.Source, s.Owner) { Step = s.Step.Source }, s.Rule, null, _ => true);
            if (!lines.Any(l => l.Lead == line.Lead && l.Text == line.Text)) lines.Add(line with { Quote = Said(s.Block) });
        }

        // A number on the screen that runs out.
        var shown = OnScreen().Select(o => o.Name).ToHashSet();
        foreach (var s in steps.Where(s => s.Step is GuardStep g && shown.Any(n => g.Condition == n + " ≤ 0" || g.Condition.StartsWith(n + " ≤ 0 and ", StringComparison.Ordinal))))
        {
            var rest = s.Block.Steps.SkipWhile(b => b != s.Step).Skip(1).ToList();
            if (round != null && rest.OfType<ActionStep>().Any(a => a.Subject == round.Variable)) continue;
            var said = rest.OfType<ActionStep>().Where(Tells).Where(a => a.Kind != StepKind.Say).Select(a => a.Kind == StepKind.Call && a.Target != null ? Deed(logic.Methods[a.Target].Title) : Low(a.Text)).ToList();
            string asked = ((GuardStep)s.Step).Condition;
            foreach (var (_, name, label, _) in OnScreen()) if (asked.StartsWith(name + " ≤ 0", StringComparison.Ordinal)) asked = asked == name + " ≤ 0" ? label.ToLowerInvariant() + " runs out" : label.ToLowerInvariant() + asked[name.Length..];
            lines.Add(new BriefLine("When " + asked, string.Join("; ", said.Take(3)), s.Step.Source, s.Owner)
                { IsShort = said.Count > 3 || rest.Any(r => r is LoopStep or DecisionStep) || s.Rule.Count > 0, Quote = Said(new LogicBlock(rest)), Step = s.Step.Source, Details = steps.Where(p => p.Owner == s.Owner && p.Rule.Any(r => r.Whole == ((GuardStep)s.Step).Condition)).Select(Detail).OfType<string>().ToList() });
        }
        // Words such as these are put up for an end that is only a flag in the code.
        if (lines.Count == 0)
            foreach (var s in steps.Where(s => s.Step is ActionStep a && a.Shows.Any(t => OverWords().IsMatch(t.Text))).Take(2))
                lines.Add(new BriefLine("The game has the words", "", s.Step.Source, s.Owner) { Quote = ((ActionStep)s.Step).Shows.First(t => OverWords().IsMatch(t.Text)).Text, IsShort = true, Step = s.Step.Source, Details = ["When they are shown is in the graph."] });
        if (lines.Count == 0) lines.Add(new BriefLine("Nothing found", "no step that ends the game or starts it over by itself", logic.Source, GameBrief.WholeScene));
        return lines;
    }

    private static string StateMap2(StateMachine machine, string state) => Layout.StateMap.NodeId(machine, state);

    [GeneratedRegex(@"[+-]\d+(\.\d+)?(?= |$|\))")] private static partial Regex Plain();
    [GeneratedRegex(@"(?<label>[A-Za-z]+)[ :]*\{(?<name>[^{}""]+)\}(/(?<most>\d+))?")] private static partial Regex Labelled();
    [GeneratedRegex("^visible when ")] private static partial Regex Visible();
    [GeneratedRegex(@"( ?/ ?)?\{[^}]*\}(c)?( each)?")] private static partial Regex Holes();
    [GeneratedRegex(@" \((if one is set|unless this scene is already being left)\)$")] private static partial Regex OneSet();
    [GeneratedRegex(@"(?i)\b(game over|you (win|won|lose|lost|died|made it)|victory|defeat(ed)?|level complete|the end)\b")] private static partial Regex OverWords();
    [GeneratedRegex(@"\{([^{}""]+)\}")] private static partial Regex Alone();
    [GeneratedRegex(@" {2,}")] private static partial Regex Spaces();
}
