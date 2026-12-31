using System.Text.RegularExpressions;
using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// What ties the parts of a game together, for a page that tells about the whole of it. Worked
// out only when somebody asks, because it goes through all of the game's code.
//   Titles: what the screen calls a line of numbered stages while it is under way.
//   After: which one has to have come so far before another can begin.
//   Moves: the steps that move something because of what an event sets.
public sealed record SceneFacts(IReadOnlyDictionary<string, string> Titles, IReadOnlyDictionary<string, string> After, IReadOnlyDictionary<string, IReadOnlyList<ActionStep>> Moves)
{
    public static SceneFacts None { get; } = new(new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, IReadOnlyList<ActionStep>>());
}

internal sealed class SceneFactsFinder(CodeModel code, ShownTexts shown, SceneLogic logic, IReadOnlyDictionary<string, ISymbol> stages,
    IReadOnlyDictionary<string, IReadOnlyList<ISymbol>> written)
{
    public SceneFacts Find()
    {
        var after = After();
        return new SceneFacts(Titles(after), after, Moves());
    }

    // `ruin quest stage is 3` in the rule for a first step names the one that comes before. The
    // longest name is looked for first, because "quest stage" is part of it.
    private Dictionary<string, string> After()
    {
        var numbered = logic.Machines.Where(m => m.IsNumbered).ToList();
        var after = new Dictionary<string, string>();
        foreach (var machine in numbered)
        {
            if (machine.Transitions.FirstOrDefault(t => t.From == machine.Initial) is not { } begins) continue;
            foreach (string rule in begins.Rule)
            {
                string left = rule;
                foreach (var other in numbered.Where(o => o != machine).OrderByDescending(o => o.Variable.Length))
                {
                    string name = Regex.Escape(other.Variable);
                    if (Regex.IsMatch(left, $@"\b{name} (is|≥|>) [1-9]")) after.TryAdd(machine.Name, other.Name);
                    left = Regex.Replace(left, $@"\b{name}\b", "");
                }
            }
        }
        // Two that wait for each other say nothing about an order.
        foreach (var name in after.Keys.ToList())
        {
            var seen = new HashSet<string> { name };
            for (string? at = name; after.TryGetValue(at, out var next); at = next) if (!seen.Add(next)) { after.Remove(name); break; }
        }
        return after;
    }

    private Dictionary<string, string> Titles(Dictionary<string, string> after)
    {
        var numbered = logic.Machines.Where(m => m.IsNumbered && stages.ContainsKey(m.Name) && m.States.Count > 1).ToList();
        var best = new Dictionary<string, string>();
        foreach (var candidate in shown.Followed)
        {
            var titles = new Dictionary<string, string>();
            foreach (var machine in numbered)
            {
                var before = new HashSet<string>();
                for (string at = machine.Name; after.TryGetValue(at, out var one) && before.Add(one); at = one) { }
                int first = machine.Initial == null ? 0 : machine.States.ToList().IndexOf(machine.Initial);
                if (first + 1 >= machine.States.Count) continue;
                string? At(int state)
                {
                    var known = new Dictionary<ISymbol, long>(SymbolEqualityComparer.Default);
                    foreach (var other in numbered) known[stages[other.Name]] = other == machine ? other.Values[state] : before.Contains(other.Name) ? other.Values[^1] : other.Values[Math.Max(0, other.Initial == null ? 0 : other.States.ToList().IndexOf(other.Initial))];
                    return shown.Decide(candidate, known);
                }
                // A title of its own is one that is gone again when the last stage is reached.
                if (At(first + 1) is { Length: > 2 and <= 40 } title && !title.Contains('{') && At(machine.States.Count - 1) != title) titles[machine.Name] = title;
            }
            if (titles.Values.Distinct().Count() == titles.Count && titles.Count > best.Count) best = titles;
        }
        return best;
    }

    private Dictionary<string, IReadOnlyList<ActionStep>> Moves()
    {
        var found = new Dictionary<string, IReadOnlyList<ActionStep>>();
        if (written.Count == 0) return found;
        var steps = logic.Bodies.SelectMany(b => b.Descendants()).OfType<ActionStep>().Where(a => a.Kind is StepKind.Motion or StepKind.State or StepKind.Timer)
            .Select(a => (Step: a, Node: NodeOf(a.Source))).Where(s => s.Node != null).Select(s => (s.Step, Reads: Reads(s.Node!), Writes: Written(s.Node!))).ToList();
        foreach (var (item, symbols) in written)
        {
            var known = new HashSet<ISymbol>(symbols, SymbolEqualityComparer.Default);
            var moving = new List<ActionStep>();
            // What a key sets can pass through a variable or two before something moves by it.
            for (int hop = 0; hop < 3; hop++)
            {
                var next = new List<ISymbol>();
                foreach (var (step, reads, writes) in steps.Where(s => s.Reads.Overlaps(known)))
                    if (step.Kind == StepKind.Motion) { if (!moving.Contains(step)) moving.Add(step); }
                    else next.AddRange(writes);
                if (moving.Count > 0 || next.All(known.Contains)) break;
                known.UnionWith(next);
            }
            // Two entities can have the same component, each with values of its own. What a key sets
            // on the player's says nothing about whoever else has one.
            if (symbols.Any(s => CodeModel.Is(s.ContainingType, "Component")))
            {
                var subjects = logic.Events.Where(e => e.Id == item).SelectMany(e => e.Body.Descendants()).OfType<ActionStep>().Select(a => a.Subject).OfType<string>().ToList();
                moving.RemoveAll(m => MovedThing(m) is not { Length: > 0 } thing || !subjects.Any(s => s.StartsWith(thing + " ", StringComparison.Ordinal)));
            }
            if (moving.Count > 0) found[item] = moving;
        }
        return found;
    }

    // "player velocity" is about the player.
    public static string MovedThing(ActionStep moved) => Regex.Replace(moved.Subject ?? "", " (velocity|position|position [XY]|velocity [XY])$", "");

    private SyntaxNode? NodeOf(SourceSpan span) => code.Compilation.SyntaxTrees.FirstOrDefault(t => t.FilePath == span.FilePath)?.GetRoot(code.Cancel)
        .FindNode(new Microsoft.CodeAnalysis.Text.TextSpan(span.Start, span.Code.Length), getInnermostNodeForTie: true);

    private static IEnumerable<ISymbol> Kept(IEnumerable<ISymbol?> symbols) => symbols.OfType<ISymbol>().Where(s => s is IFieldSymbol or IPropertySymbol).Select(s => s.OriginalDefinition);

    private List<ISymbol> Written(SyntaxNode node) => Kept(node.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>().Select(a => code.Symbol(CodeModel.Strip(a.Left)))).ToList();

    // Everything a step's outcome hangs on: what it is worked out from, and what it is asked first.
    private HashSet<ISymbol> Reads(SyntaxNode node)
    {
        var read = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var locals = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var from = new Queue<SyntaxNode>(node.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>().Select(a => (SyntaxNode)a.Right));
        foreach (var asked in node.Ancestors().TakeWhile(a => a is not MemberDeclarationSyntax and not AnonymousFunctionExpressionSyntax).OfType<IfStatementSyntax>()) from.Enqueue(asked.Condition);
        while (from.TryDequeue(out var part))
            foreach (var name in part.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
                if (code.Symbol(name) is ILocalSymbol local) { if (locals.Add(local) && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value }) from.Enqueue(value); }
                else read.UnionWith(Kept([code.Symbol(name)]));
        return read;
    }
}
