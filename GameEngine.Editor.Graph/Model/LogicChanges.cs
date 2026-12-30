using System.Text;

namespace GameEngine.Editor.Graph.Model;

// Which triggers and behaviours read differently after an edit. Compares what a reader is told,
// so moving code or changing a comment is no change.
public sealed record LogicChanges(IReadOnlySet<string> Changed, IReadOnlyList<string> Titles, IReadOnlyList<string> Removed)
{
    public static LogicChanges None { get; } = new(new HashSet<string>(), [], []);

    public bool Any => Changed.Count + Removed.Count > 0;

    public static LogicChanges Between(SceneLogic before, SceneLogic after)
    {
        var old = Bodies(before).ToDictionary(b => b.Id, b => (b.Title, Text: Said(b.Body)));
        var changed = new HashSet<string>();
        var titles = new List<string>();
        foreach (var (id, title, body) in Bodies(after))
            if (!old.Remove(id, out var was) || was.Text != Said(body)) { changed.Add(id); titles.Add(title); }
        return new LogicChanges(changed, titles.Distinct().ToList(), old.Values.Select(o => o.Title).Distinct().ToList());
    }

    private static IEnumerable<(string Id, string Title, LogicBlock Body)> Bodies(SceneLogic scene) =>
        scene.Events.Select(e => (e.Id, e.Title, e.Body)).Concat(scene.Methods.Values.Select(m => (m.Id, m.Title, m.Body)));

    private static string Said(LogicBlock body)
    {
        var text = new StringBuilder();
        Write(body);
        return text.ToString();

        void Write(LogicBlock block)
        {
            text.Append('{');
            foreach (var step in block.Steps)
            {
                switch (step)
                {
                    case ActionStep a: text.Append(a.Kind).Append(a.Text).Append(a.Extra); break;
                    case GuardStep g: text.Append("only if ").Append(g.Condition).Append(g.Otherwise); break;
                    case StopStep s: text.Append(s.Text); break;
                    case LoopStep l: text.Append(l.Text); Write(l.Body); break;
                    case CallbackStep c: text.Append(c.Text); Write(c.Body); break;
                    case DecisionStep d: foreach (var branch in d.Branches) { text.Append(branch.Condition); Write(branch.Body); } break;
                    case TryStep t:
                        Write(t.Body);
                        foreach (var handler in t.Handlers) { text.Append(handler.Condition); Write(handler.Body); }
                        if (t.Finally != null) Write(t.Finally);
                        break;
                }
                text.Append('\n');
            }
            text.Append('}');
        }
    }
}
