using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Model;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Layout;

// Draws a state machine left to right from where the game starts. Steps forward run between
// the columns, steps back loop underneath.
internal static class StateMap
{
    private const float ColumnGap = 270;
    private const float RowGap = 52;

    public static GraphView Build(StateMachine machine)
    {
        var view = new GraphView { Title = machine.Name };
        var moves = machine.Transitions.Where(t => t.From != null).ToList();
        var used = machine.States.Where(s => s == machine.Initial || machine.Transitions.Any(t => t.From == s || t.To == s)).ToList();
        var level = Levels(machine, moves, used);
        var title = new GraphNode { Id = "machine:" + machine.Name, Style = NodeStyle.Note, Title = machine.Name, Subtitle = "What moves the game from one stage to the next" + (machine.Initial == null ? ". The first stage depends on the code" : "") };
        GraphMetrics.Measure(title, 0, 0);
        view.Nodes.Add(title);

        if (machine.NotFollowed.Count > 0)
        {
            var gaps = new GraphNode
            {
                Id = "machine:" + machine.Name + ":gaps", Style = NodeStyle.Note, Title = "This map may be missing moves", Subtitle = "The code below also sets it, in a way that could not be followed",
                Rows = machine.NotFollowed.Take(5).Select(g => new GraphRow { Kind = RowKind.Code, Text = Words.Clip(string.Join(' ', g.Code.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), 120), Source = g }).ToList()
            };
            GraphMetrics.Measure(gaps, title.Bounds.Right + 40, 0);
            view.Nodes.Add(gaps);
        }

        var nodes = new Dictionary<string, GraphNode>();
        float x = 0, top = view.Nodes.Max(n => n.Bounds.Bottom) + 34;
        var jumps = machine.Transitions.Where(t => t.From == null).ToLookup(t => t.To);
        foreach (var group in used.GroupBy(s => level[s]).OrderBy(g => g.Key))
        {
            float y = top, widest = 0;
            foreach (var state in group.OrderBy(s => moves.Count(t => t.From == s && level[t.To] <= level[s])))
            {
                var node = new GraphNode
                {
                    Id = NodeId(machine, state), Style = NodeStyle.State, Title = state, Subtitle = state == machine.Initial ? "starts here" : null,
                    Rows = jumps[state].DistinctBy(t => (t.Trigger, t.Condition)).Take(4)
                        .Select(t => new GraphRow { Kind = RowKind.If, Lead = "from any stage", Text = Text(t), Source = t.Source, Site = t.Site }).ToList()
                };
                GraphMetrics.Measure(node, x, y, node.Rows.Count > 0 ? 290 : 160);
                nodes[state] = node;
                view.Nodes.Add(node);
                y = node.Bounds.Bottom + RowGap;
                widest = Math.Max(widest, node.Bounds.Width);
            }
            x += widest + ColumnGap;
        }

        float deep = 0;
        var outgoing = new Dictionary<string, int>();
        float floor = nodes.Values.Max(n => n.Bounds.Bottom);
        foreach (var pair in moves.GroupBy(t => (From: t.From!, t.To)))
        {
            var start = nodes[pair.Key.From].Bounds;
            var end = nodes[pair.Key.To].Bounds;
            var label = Label(pair.ToList());
            SKPoint a, b, at;
            float bow = 0;
            bool sideways = false;
            if (end.Left > start.Right)
            {
                int slot = outgoing[pair.Key.From] = outgoing.GetValueOrDefault(pair.Key.From) + 1;
                a = new SKPoint(start.Right, start.Top + 12 + slot * 9);
                b = new SKPoint(end.Left, end.MidY);
                at = new SKPoint(end.Left - ColumnGap + 40, end.MidY - 6);
            }
            else
            {
                sideways = nodes.Values.Any(n => n.Bounds.Top > start.Bottom && n.Bounds.Left < start.MidX && n.Bounds.Right > start.MidX);
                a = sideways ? new SKPoint(start.Right, start.MidY) : new SKPoint(start.MidX + 14, start.Bottom);
                b = new SKPoint(end.MidX - 14, end.Bottom);
                float tall = label.Count * 15 + 6;
                bow = floor - Math.Max(a.Y, b.Y) + deep + 34 + tall / 2;
                deep += tall + 26;
                at = new SKPoint(Math.Min(a.X, b.X) + 30, Math.Max(a.Y, b.Y) + bow - tall / 2);
            }
            // One line of code can serve several moves; a count on it would not say which happened.
            var lines = pair.Select(t => t.Site).ToHashSet();
            bool own = !moves.Any(t => (t.From, t.To) != (pair.Key.From, pair.Key.To) && lines.Contains(t.Site));
            view.Wires.Add(new GraphWire
            {
                From = nodes[pair.Key.From].Id, To = nodes[pair.Key.To].Id, Style = WireStyle.Transition, Start = a, End = b, Bow = bow, LeavesSideways = sideways,
                Label = label, LabelAt = at, Source = pair.First().Source, Site = own ? pair.First().Site : -1
            });
        }
        if (deep > 0) view.Frames.Add(new GraphFrame { Title = "", Depth = -1, Bounds = new SKRect(0, floor, 1, floor + 34 + deep) });
        return view;
    }

    public static string NodeId(StateMachine machine, string state) => $"state:{machine.Name}:{state}";

    private static Dictionary<string, int> Levels(StateMachine machine, List<StateTransition> transitions, List<string> used)
    {
        var level = new Dictionary<string, int>();
        var queue = new Queue<string>();
        if (machine.Initial != null) { level[machine.Initial] = 0; queue.Enqueue(machine.Initial); }
        while (queue.TryDequeue(out var state))
            foreach (var next in transitions.Where(t => t.From == state).Select(t => t.To))
                if (level.TryAdd(next, level[state] + 1)) queue.Enqueue(next);
        int beyond = level.Count == 0 ? 0 : level.Values.Max() + 1;
        foreach (var state in used) level.TryAdd(state, beyond);
        return level;
    }

    private static string Text(StateTransition t) => t.Condition == null ? t.Trigger : $"{t.Trigger}, if {Words.Clip(t.Condition, 90)}";

    private static List<string> Label(List<StateTransition> transitions)
    {
        var lines = new List<string>();
        foreach (var group in transitions.GroupBy(t => t.Condition).Take(3))
        {
            var triggers = group.Select(t => t.Trigger).Distinct().ToList();
            string trigger = triggers.Count > 1 && triggers.All(t => t.EndsWith(" pressed", StringComparison.Ordinal))
                ? Words.List(triggers.Select(t => t[..^8]).ToList()) + " pressed" : Words.List(triggers.Take(3).ToList());
            string text = group.Key == null ? trigger : trigger == "Every frame" ? "When " + group.Key : $"{trigger}, if {group.Key}";
            lines.AddRange(GraphMetrics.Wrap(text, GraphMetrics.SmallFont, ColumnGap - 60));
        }
        return lines;
    }
}
