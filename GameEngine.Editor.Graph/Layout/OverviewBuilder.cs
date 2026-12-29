using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Model;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Layout;

// One page that answers "what kind of game is this": its phases, what can trigger something,
// and which behaviour each trigger leads to. Every card is a summary; opening it shows the flow.
public sealed class OverviewBuilder(SceneLogic scene, ViewOptions options)
{
    private const int RowsPerCard = 7;
    private const int SharedHelper = 4;
    private const float ColumnGap = 110;
    private const float CardGap = 22;
    private const float CardWidth = 330;

    private readonly Dictionary<string, List<string?>> targets = [];

    public static GraphView Build(SceneLogic scene, ViewOptions options) => new OverviewBuilder(scene, options).Build();

    private GraphView Build()
    {
        var page = new GraphView { Title = scene.Name };
        float y = 0;
        foreach (var machine in scene.Machines.Take(3))
        {
            var part = StateMap.Build(machine);
            part.Offset(-part.Bounds.Left, y - part.Bounds.Top);
            page.Include(part);
            y = part.Bounds.Bottom + 60;
        }
        var map = Map();
        if (map.Nodes.Count > 0) map.Offset(-map.Bounds.Left, y - map.Bounds.Top);
        page.Include(map);
        return page;
    }

    private GraphView Map()
    {
        var view = new GraphView();
        var (tables, events) = FlowBuilder.Tables(scene, options);
        var column = new Dictionary<string, int>();
        var roots = tables.SelectMany(t => t.Nodes).ToList();
        foreach (var item in events)
        {
            var collisions = new List<LoopStep>();
            var rows = Rules(item.Body, collisions);
            if (rows.Count > 0) roots.Add(Card(item.Id, NodeStyle.Event, item.Title, item.Note, rows, item.Source, null));
            for (int i = 0; i < collisions.Count; i++)
                if (Rules(collisions[i].Body, []) is { Count: > 0 } touching)
                    roots.Add(Card($"{item.Id}/touch{i}", NodeStyle.Event, "When things touch", "each collision, every frame", touching, collisions[i].Source, null, collisions[i].Site));
        }
        foreach (var root in roots) column[root.Id] = 0;

        var callers = scene.Bodies.SelectMany(b => b.Descendants()).OfType<ActionStep>().Where(s => s.Target != null)
            .GroupBy(s => s.Target!).ToDictionary(g => g.Key, g => g.Count());
        var nodes = roots.ToDictionary(n => n.Id);
        foreach (var root in roots) Visit(root, 1, []);

        Place(nodes, column, callers);
        view.Nodes.AddRange(nodes.Values);
        foreach (var node in nodes.Values)
            foreach (var row in node.Rows.Where(r => r.Target != null && nodes.ContainsKey(r.Target) && callers.GetValueOrDefault(r.Target) < SharedHelper).DistinctBy(r => r.Target))
            {
                var to = nodes[row.Target!];
                bool forward = to.Bounds.Left > node.Bounds.Right;
                view.Wires.Add(new GraphWire
                {
                    From = node.Id, To = to.Id, Style = WireStyle.Call, Site = row.Site, Source = row.Source,
                    Start = new SKPoint(forward ? node.Bounds.Right : node.Bounds.Left, node.PortY(row)),
                    End = new SKPoint(forward ? to.Bounds.Left : to.Bounds.Right, to.Bounds.Top + 18)
                });
            }
        return view;

        bool Drawn(string target) => scene.Methods.TryGetValue(target, out var method) && !method.IsCosmetic && Rules(method.Body, null).Count > 0;

        void Visit(GraphNode from, int depth, HashSet<string> path)
        {
            var next = targets.TryGetValue(from.Id, out var all) ? all : from.Rows.Select(r => r.Target).ToList();
            foreach (var target in next.OfType<string>().Where(Drawn).Distinct())
            {
                if (path.Contains(target)) continue;
                if (!nodes.TryGetValue(target, out var node))
                {
                    var method = scene.Methods[target];
                    int uses = callers.GetValueOrDefault(target);
                    string note = string.Join("  ·  ", new[] { method.Owner.Length > 0 ? "in " + method.Owner : null, uses >= SharedHelper ? $"used in {uses} places" : null }.OfType<string>());
                    nodes[target] = node = Card(target, NodeStyle.Method, method.Title, note.Length > 0 ? note : null, Rules(method.Body, null), method.Source, target);
                }
                else if (column[target] >= depth) continue;
                column[target] = depth;
                path.Add(target);
                Visit(node, depth + 1, path);
                path.Remove(target);
            }
        }
    }

    private GraphNode Card(string id, NodeStyle style, string title, string? note, List<GraphRow> rows, SourceSpan source, string? method, int site = -1)
    {
        targets[id] = rows.Select(r => r.Target).ToList();
        var shown = rows.Count <= RowsPerCard ? rows
            : [.. rows.Take(RowsPerCard - 1), new GraphRow { Kind = RowKind.More, Text = $"{rows.Count - RowsPerCard + 1} more, open to see" }];
        var node = new GraphNode { Id = id, Style = style, Title = title, Subtitle = note, Rows = shown, Source = source, MethodId = method, Site = site };
        GraphMetrics.Measure(node, 0, 0, CardWidth);
        return node;
    }

    private static void Place(Dictionary<string, GraphNode> nodes, Dictionary<string, int> column, Dictionary<string, int> callers)
    {
        var order = nodes.Keys.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i);
        var ports = new List<(string Target, float Y)>();
        float x = 0;
        foreach (var group in nodes.Values.GroupBy(n => column[n.Id]).OrderBy(g => g.Key))
        {
            float y = 0;
            var sorted = group.OrderBy(Wanted).ThenBy(n => order[n.Id]).ToList();
            foreach (var node in sorted)
            {
                if (Wanted(node) is var wanted and < float.MaxValue) y = Math.Max(y, wanted - 18);
                node.Offset(x - node.Bounds.Left, y - node.Bounds.Top);
                y = node.Bounds.Bottom + CardGap;
            }
            foreach (var node in sorted) ports.AddRange(node.Rows.Where(r => r.Target != null).Select(r => (r.Target!, node.PortY(r))));
            x += sorted.Max(n => n.Bounds.Width) + ColumnGap;
        }

        float Wanted(GraphNode node)
        {
            if (column[node.Id] == 0) return 0;
            if (callers.GetValueOrDefault(node.Id) >= SharedHelper) return float.MaxValue;
            var own = ports.Where(p => p.Target == node.Id).Select(p => p.Y).ToList();
            return own.Count == 0 ? float.MaxValue : own.Average();
        }
    }

    // Flattens a flow into "if this: that" lines, keeping only the nearest condition.
    private List<GraphRow> Rules(LogicBlock body, List<LoopStep>? collisions)
    {
        var rows = new List<GraphRow>();
        Walk(body, null);
        return rows;

        void Walk(LogicBlock block, string? condition)
        {
            foreach (var step in block.Steps.Where(options.Shows))
                switch (step)
                {
                    case ActionStep { Kind: StepKind.Timer }: break;
                    case ActionStep action: Add(action, condition); break;
                    case GuardStep guard: condition = guard.Condition; break;
                    case LoopStep { IsCollision: true } touching when collisions != null: collisions.Add(touching); break;
                    case LoopStep loop:
                        Walk(loop.Body, loop.IsCollision ? "things touch" : loop.Text.StartsWith("For each", StringComparison.Ordinal) ? "for each" + loop.Text[8..] : condition);
                        break;
                    case DecisionStep decision:
                        foreach (var branch in decision.Branches) Walk(branch.Body, Words(decision, branch));
                        break;
                }
        }

        static string Words(DecisionStep decision, LogicBranch branch) =>
            decision.Question != null ? $"{decision.Question.Replace("Which ", "").TrimEnd('?')} is {branch.Condition}"
            : !branch.IsOtherwise ? branch.Condition
            : decision.Branches.Count == 2 ? $"it is not the case that {decision.Branches[0].Condition}" : "none of those";

        void Add(ActionStep action, string? condition)
        {
            string? lead = condition == null ? null : (condition.StartsWith("for each", StringComparison.Ordinal) ? "" : "if ") + Extraction.Words.Clip(condition, 80);
            var kind = FlowBuilder.Kind(action.Kind);
            string words = Extraction.Words.Clip(action.Text, 70);
            if (rows.LastOrDefault() is { Target: null } last && action.Target == null && last.Lead == lead && last.Kind == kind && last.Text.Length + words.Length < 100)
                rows[^1] = new GraphRow { Kind = kind, Lead = lead, Text = last.Text + ";  " + words, Source = last.Source, Site = last.Site };
            else rows.Add(new GraphRow { Kind = kind, Lead = lead, Text = words, Source = action.Source, Site = action.Site, Target = action.Target });
        }
    }
}
