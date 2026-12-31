using System.Text.RegularExpressions;
using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Front;

// Puts the first page of a game together from the steps of its graph. Three rules: a sentence says
// what a step says and nothing more, a condition that is left out leaves a mark, and words in
// quotation marks are the game's own, whole.
public sealed partial class BriefWriter
{
    private const int MostInALine = 4, LongestCondition = 60;

    private readonly SceneLogic logic;
    private readonly SceneFacts facts;
    private readonly List<Placed> steps = [];

    // A step, whose it is, and what has to hold for it to be reached from there.
    private sealed record Placed(string Owner, string Title, LogicStep Step, IReadOnlyList<Need> Rule, LogicBlock Block);

    // A condition. A later branch also needs every earlier one to have failed, which `Whole` has.
    private sealed record Need(string Said, string Whole)
    {
        public static implicit operator Need(string plain) => new(plain, plain);
    }

    private BriefWriter(ExtractedScene scene)
    {
        (logic, facts) = (scene.Logic, scene.Facts);
        foreach (var item in logic.Events) Place(item.Id, item.Title, item.Body, []);
        foreach (var method in logic.Methods.Values) Place(method.Id, method.Title, method.Body, []);
    }

    public static GameBrief Write(ExtractedScene scene) => new BriefWriter(scene).Page();

    private void Place(string owner, string title, LogicBlock block, IReadOnlyList<Need> rule)
    {
        foreach (var step in block.Steps)
        {
            steps.Add(new Placed(owner, title, step, rule, block));
            switch (step)
            {
                // Everything behind it in the same block needs it to hold.
                case GuardStep guard: rule = [.. rule, guard.Condition]; break;
                case DecisionStep choice: foreach (var branch in choice.Branches) Place(owner, title, branch.Body, [.. rule, new Need(branch.IsOtherwise ? Meaning(choice, branch) : branch.Condition, Meaning(choice, branch))]); break;
                case LoopStep loop: Place(owner, title, loop.Body, [.. rule, Low(loop.Text)]); break;
                case CallbackStep later: Place(owner, title, later.Body, [.. rule, Low(later.Text)]); break;
                default: foreach (var child in step.Children) Place(owner, title, child, [.. rule, "something may fail there"]); break;
            }
        }
    }

    private static string Meaning(DecisionStep choice, LogicBranch branch) => branch.Meaning ?? (branch.IsOtherwise && choice.Subject == null ? "otherwise" : branch.Condition);

    private GameBrief Page()
    {
        var numbered = logic.Machines.Where(m => m.IsNumbered).ToList();
        var named = logic.Machines.Except(numbered).ToList();
        var round = named.Where(m => m.States.Any(s => IsLast(m, s))).OrderByDescending(m => m.Transitions.Count).FirstOrDefault();
        var story = numbered.OrderBy(Depth).ThenByDescending(m => m.Transitions.Count).Select(m => Story(m, numbered)).ToList();

        var sections = new List<BriefSection>();
        if (round != null) sections.Add(Round(round));
        Add(BriefPart.Controls, "What you can do", null, Controls());
        Add(BriefPart.Buttons, "Buttons, by where they are", null, Buttons());
        Add(BriefPart.Counts, "What the screen counts", null, Counts());
        Add(BriefPart.Ends, "When it is over", null, Ends(round));
        Add(BriefPart.Modes, "What else changes", null, named.Where(m => m != round).Select(m => new BriefLine(m.Name, "is " + Words.List(m.States) + (m.Initial == null ? "" : $"; {m.Initial} at the start"), m.Transitions[0].Source, StateMap.NodeId(m, m.Initial ?? m.States[0]))).ToList());

        int asCode = steps.Count(s => s.Step is ActionStep { Kind: StepKind.Code }), lost = logic.Machines.Sum(m => m.NotFollowed.Count);
        var gaps = new List<string>();
        if (asCode > 0) gaps.Add(asCode == 1 ? "1 step that could not be put into words" : $"{asCode} steps that could not be put into words");
        if (lost > 0) gaps.Add(lost == 1 ? "1 place that changes a stage in a way that could not be followed" : $"{lost} places that change a stage in a way that could not be followed");
        if (logic.ErrorCount > 0) gaps.Add("whatever the errors in the code hide");
        return new GameBrief(Words.Split(SceneName().Replace(logic.Name, "")), Opening(), round, story, sections,
            "All of this is read from the code. Words in quotation marks are the game's own." + (gaps.Count == 0 ? "" : $" Not in it: {Words.List(gaps, "and")}."));

        void Add(BriefPart part, string title, string? note, IReadOnlyList<BriefLine> lines) { if (lines.Count > 0) sections.Add(new BriefSection(part, title, note, lines)); }
    }

    // What the scene writes on the screen first: most games begin with their name.
    private List<string> Opening() => logic.Events.Where(e => e.Id == "start").SelectMany(e => e.Body.Steps).OfType<ActionStep>().Where(a => a.Kind == StepKind.Visual || a.Kind == StepKind.Spawn)
        .SelectMany(a => a.Shows).Where(s => s.When == null && !s.Text.Contains('{')).Select(s => s.Text.Trim()).Where(s => s.Length is > 2 and < 60 && !Reading().IsMatch(s) && !Letters(s).Equals(Letters(SceneName().Replace(logic.Name, "")), StringComparison.OrdinalIgnoreCase)).Distinct().Take(2).ToList();

    private static string Letters(string s) => string.Concat(s.Where(char.IsLetterOrDigit));

    private static bool IsLast(StateMachine m, string state) => state != m.Initial && m.Transitions.Any(t => t.To == state) && !m.Transitions.Any(t => t.From == state || t.From == null && t.To != state);

    private int Depth(StateMachine m)
    {
        int depth = 0;
        for (string at = m.Name; facts.After.TryGetValue(at, out var before) && depth < 20; at = before) depth++;
        return depth;
    }

    private string NameOf(StateMachine m) => facts.Titles.TryGetValue(m.Name, out var title) ? title : StageWord().Replace(m.Name, "");

    private BriefSection Round(StateMachine round) => new(BriefPart.Round, "How a game goes", null, round.Transitions.GroupBy(t => (t.From, t.To, Rule: string.Join('\n', t.Rule))).Select(g =>
    {
        var (t, triggers) = (g.First(), g.Select(x => x.Trigger).Distinct().ToList());
        string trigger = triggers.Count > 1 && triggers.All(x => x.EndsWith(" pressed", StringComparison.Ordinal)) ? Words.List(triggers.Select(x => x[..^8]).ToList()) + " pressed" : triggers[0];
        return Rule(new BriefLine($"{t.From ?? "Anywhere"} to {t.To}", "", t.Source, StateMap.NodeId(round, t.To)), Needs(t.Rule), trigger, keep: _ => true) with { Quote = SaidAt(t.Source) };
    }).ToList());

    private static List<Need> Needs(IEnumerable<string> rule) => rule.Select(r => (Need)r).ToList();

    private BriefSection Story(StateMachine quest, List<StateMachine> all)
    {
        var lines = quest.Transitions.GroupBy(t => t.To).OrderBy(g => quest.States.ToList().IndexOf(g.Key)).Select(g =>
        {
            string lead = g.Key == quest.States[^1] ? "Done" : g.Any(t => t.From == quest.Initial) ? "Begins" : "Then";
            var ways = g.Select(t => Rule(new BriefLine(lead, "", t.Source, StateMap.NodeId(quest, t.To)), Needs(t.Rule), t.Trigger, c => !all.Any(m => c.Contains(m.Variable, StringComparison.Ordinal)))).ToList();
            var first = ways[0];
            return first with
            {
                Text = string.Join("; or ", ways.Select(w => w.Text).Where(w => w.Length > 0).Distinct()), IsShort = ways.Any(w => w.IsShort),
                Details = ways.SelectMany(w => w.Details).Distinct().ToList(), Quote = g.Select(t => SaidAt(t.Source)).FirstOrDefault(q => q != null)
            };
        }).ToList();
        string? before = facts.After.TryGetValue(quest.Name, out var other) ? NameOf(all.Single(m => m.Name == other)) : null;
        return new BriefSection(BriefPart.Story, NameOf(quest), before == null ? "from the start" : "after " + before, lines);
    }

    // Says under which rule something happens. A condition about the key that is pressed is said by
    // the line itself. Clocks and what `keep` turns down are left to the
    // details, and leave the mark.
    private static BriefLine Rule(BriefLine line, IReadOnlyList<Need> rule, string? trigger, Func<string, bool> keep, int most = 2)
    {
        rule = rule.Where(r => !OwnKey().IsMatch(r.Whole)).ToList();
        var parts = rule.SelectMany(r => Split(r.Said)).Distinct().Where(p => !OwnKey().IsMatch(p)).ToList();
        var said = parts.Where(p => keep(p) && !Clock().IsMatch(p) && !Inside().IsMatch(p) && p.Length <= LongestCondition).ToList();
        // The last conditions are the ones closest to what happens.
        if (said.Count > most) said = said.TakeLast(most).ToList();
        string how = trigger is null or "Every frame" ? "" : Trigger(trigger);
        string when = said.Count == 0 ? "" : "when " + Words.All(said.Select(Plainly));
        if (how.Length + when.Length + line.Text.Length == 0 && parts.Count > 0) when = "under conditions that are in the details";
        string text = string.Join(line.Text.Length > 0 || how.Length == 0 ? " " : ", ", new[] { line.Text, how, when }.Where(s => s.Length > 0));
        var whole = rule.Select(r => r.Whole).ToList();
        return line with { Text = text, Rule = whole, IsShort = line.IsShort || said.Count < parts.Count || rule.Any(r => r.Said != r.Whole), Details = [.. line.Details, .. rule.Count == 0 ? [] : new[] { (trigger == null ? "" : trigger + ", ") + "if " + Words.All(whole) }] };
    }

    // The parts of a condition that each have to hold. Inside brackets it is left as it is.
    private static IEnumerable<string> Split(string condition)
    {
        while (condition.StartsWith('(') && Words.IsWhole(condition)) condition = condition[1..^1];
        if (!Words.IsBracketed(condition, " or ")) { yield return condition; yield break; }
        int level = 0, from = 0;
        for (int i = 0; i < condition.Length; i++)
        {
            if (condition[i] == '(') level++;
            else if (condition[i] == ')') level--;
            else if (level == 0 && string.CompareOrdinal(condition, i, " and ", 0, 5) == 0)
            {
                foreach (var part in Split(condition[from..i])) yield return part;
                from = i + 5;
            }
        }
        if (from == 0) yield return condition; else foreach (var part in Split(condition[from..])) yield return part;
    }

    // "beside (Elder)" is how a call reads. "(((a) and b))" has brackets that nobody needs.
    private static string Plainly(string condition)
    {
        while (condition.StartsWith('(') && Words.IsWhole(condition)) condition = condition[1..^1];
        return Asked().Replace(condition, "$1 the $2");
    }

    private static string Trigger(string title) => title.EndsWith(" pressed", StringComparison.Ordinal) ? title[..^8] : title.Contains(", ", StringComparison.Ordinal) || title.StartsWith("When ", StringComparison.Ordinal) || title.StartsWith("While ", StringComparison.Ordinal) ? Low(title) : $"“{title}”";

    // What the game says where this is done: only a text that is said as a whole, whatever happens.
    private string? SaidAt(SourceSpan source)
    {
        var at = steps.FirstOrDefault(s => s.Step.Source.FilePath == source.FilePath && s.Step.Source.Start == source.Start) ?? steps.FirstOrDefault(s => s.Step is ActionStep && s.Step.Source.FilePath == source.FilePath && s.Step.Source.StartLine == source.StartLine);
        return at == null ? null : Said(at.Block);
    }

    private static string? Said(LogicBlock block) => block.Steps.OfType<ActionStep>().Where(a => a.Kind == StepKind.Say).Select(a => a.Shows).FirstOrDefault(s => s is [{ When: null }] && ShownTexts.HasWords(s[0].Text))?[0].Text;

    private static string Low(string s) => s.Length > 1 && char.IsUpper(s[1]) ? s : s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];

    [GeneratedRegex("^Scene(?=[A-Z])")] private static partial Regex SceneName();
    // What the code keeps in hand while it looks through things, and nobody playing sees.
    [GeneratedRegex(@"^there is |^not \(for every |^the (first|second) thing |time since |^for each |^not .* held$")] private static partial Regex Inside();
    [GeneratedRegex(@"^\(?([A-Z][\w ]*|[A-Z][\w]* or [A-Z][\w]*) (is down|is up|was pressed|was let go)\)?$")] private static partial Regex OwnKey();
    [GeneratedRegex(@"^([a-z]+) \(([A-Z][\w ]*)\)$")] private static partial Regex Asked();
    // "Score: 0" is a number to watch and not what a game says about itself.
    [GeneratedRegex(@"^[A-Za-z ]+[: ]*\d+(/\d+)?$|:$")] private static partial Regex Reading();
    [GeneratedRegex("(?i) stage$")] private static partial Regex StageWord();
    // "invulnerability has run out": a wait, which a player feels and does not think of.
    [GeneratedRegex("(has run out|is still running|have run out)$")] private static partial Regex Clock();
}
