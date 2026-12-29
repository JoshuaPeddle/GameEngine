using GameEngine.Editor.Graph.Extraction;
using GameEngine.Editor.Graph.Model;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Layout;

// One page that answers "what kind of game is this": its stages, what can trigger something,
// and which behaviour each trigger leads to. A small scene shows a card per behaviour; a large
// one lists behaviours by the source file they live in, because a card each would not be read.
public sealed class OverviewBuilder(SceneLogic scene, ViewOptions options)
{
    public const int LargeScene = 30;

    private const int RowsPerCard = 8;
    private const int RowsPerEvent = 18;
    private const int SharedHelper = 4;
    private const float ColumnGap = 110;
    private const float CardGap = 22;
    private const float CardWidth = 330;

    private readonly Dictionary<string, List<string>> targets = [];
    private readonly Dictionary<string, int> callers = scene.Bodies.SelectMany(b => b.Descendants()).OfType<ActionStep>()
        .Where(s => s.Target != null).GroupBy(s => s.Target!).ToDictionary(g => g.Key, g => g.Count());

    public static GraphView Build(SceneLogic scene, ViewOptions options) => new OverviewBuilder(scene, options).Build();

    // The cards behind one line of a large scene's map.
    public static GraphView Area(SceneLogic scene, string area, ViewOptions options) => new OverviewBuilder(scene, options).AreaCards(area);

    public static IReadOnlyList<string> Areas(SceneLogic scene) => scene.Methods.Values.Select(m => AreaOf(scene, m)).Distinct().Order(StringComparer.Ordinal).ToList();

    public static string AreaOf(SceneLogic scene, LogicMethod method)
    {
        string file = Path.GetFileNameWithoutExtension(method.Source.FileName);
        string own = Path.GetFileNameWithoutExtension(scene.Source.FileName).Split('.')[0];
        if (file == own) return "Scene";
        string shared = own.StartsWith("Scene", StringComparison.Ordinal) ? own[5..] : own;
        string rest = file.StartsWith(own + ".", StringComparison.Ordinal) ? "Scene: " + Words.Title(file[(own.Length + 1)..])
            : shared.Length > 0 && file.StartsWith(shared, StringComparison.Ordinal) && file.Length > shared.Length ? Words.Title(file[shared.Length..]) : Words.Title(file);
        return rest;
    }

    private GraphView Build()
    {
        bool large = scene.Methods.Values.Count(m => !m.IsCosmetic) > LargeScene;
        var page = new GraphView { Title = scene.Name };
        float y = 0;
        foreach (var machine in scene.Machines.Take(large ? 4 : 2))
        {
            var part = StateMap.Build(machine);
            part.Offset(-part.Bounds.Left, y - part.Bounds.Top);
            page.Include(part);
            y = part.Bounds.Bottom + 60;
        }
        var map = large ? AreaMap() : Map(EventCards());
        if (map.Nodes.Count > 0) map.Offset(-map.Bounds.Left, y - map.Bounds.Top);
        page.Include(map);
        return page;
    }

    private List<GraphNode> EventCards()
    {
        var (tables, events) = FlowBuilder.Tables(scene, options);
        var roots = tables.SelectMany(t => t.Nodes).ToList();
        foreach (var item in events)
        {
            var collisions = new List<(LoopStep Loop, string? When)>();
            var rows = Rules(item.Body, collisions);
            if (rows.Count > 0) roots.Add(Card(item.Id, NodeStyle.Event, item.Title, item.Note, rows, item.Source, null));
            for (int i = 0; i < collisions.Count; i++)
                if (Rules(collisions[i].Loop.Body, []) is { Count: > 0 } touching)
                    roots.Add(Card($"{item.Id}/touch{i}", NodeStyle.Event, "When things touch", "each collision, every frame" + (collisions[i].When is { } when ? ", " + when : ""),
                        touching, collisions[i].Loop.Source, null, collisions[i].Loop.Site));
        }
        return roots;
    }

    private bool Drawn(string target) => scene.Methods.TryGetValue(target, out var method) && !method.IsCosmetic && Rules(method.Body, null).Count > 0;

    private bool Shared(string id) => callers.GetValueOrDefault(id) >= SharedHelper;

    private GraphNode MethodCard(LogicMethod method)
    {
        string note = string.Join("  ·  ", new[] { method.Owner.Length > 0 ? "in " + method.Owner : null, Shared(method.Id) ? $"used in {callers[method.Id]} places" : null }.OfType<string>());
        return Card(method.Id, NodeStyle.Method, method.Title, note.Length > 0 ? note : null, Rules(method.Body, null), method.Source, method.Id);
    }

    private GraphView Map(List<GraphNode> roots)
    {
        var column = roots.ToDictionary(r => r.Id, _ => 0);
        var nodes = roots.ToDictionary(n => n.Id);
        foreach (var root in roots) Visit(root, 1, []);
        int last = column.Where(c => !Shared(c.Key)).Select(c => c.Value).DefaultIfEmpty(0).Max() + 1;
        foreach (var id in column.Keys.Where(Shared).ToList()) column[id] = last;
        Place(nodes, column);

        var view = new GraphView();
        view.Nodes.AddRange(nodes.Values);
        foreach (var node in nodes.Values)
            foreach (var row in node.Rows.Where(r => r.Target != null && nodes.ContainsKey(r.Target) && !Shared(r.Target)).DistinctBy(r => r.Target))
                view.Wires.Add(Call(node, row, nodes[row.Target!]));
        return view;

        void Visit(GraphNode from, int depth, HashSet<string> path)
        {
            var next = targets.TryGetValue(from.Id, out var all) ? all : from.Rows.Select(r => r.Target).OfType<string>().ToList();
            foreach (var target in next.Where(Drawn).Distinct())
            {
                if (path.Contains(target)) continue;
                if (!nodes.TryGetValue(target, out var node)) nodes[target] = node = MethodCard(scene.Methods[target]);
                else if (column[target] >= depth) continue;
                column[target] = depth;
                path.Add(target);
                Visit(node, depth + 1, path);
                path.Remove(target);
            }
        }
    }

    private static GraphWire Call(GraphNode from, GraphRow row, GraphNode to)
    {
        bool forward = to.Bounds.Left > from.Bounds.Right;
        return new GraphWire
        {
            From = from.Id, To = to.Id, Style = WireStyle.Call, Site = row.Site, Source = row.Source,
            Start = new SKPoint(forward ? from.Bounds.Right : from.Bounds.Left, from.PortY(row)),
            End = new SKPoint(forward ? to.Bounds.Left : to.Bounds.Right, to.Bounds.Top + 18)
        };
    }

    private GraphView AreaMap()
    {
        var view = new GraphView();
        float eventsHeight = 0;
        var (tables, events) = FlowBuilder.Tables(scene, options);
        var left = tables.SelectMany(t => t.Nodes).ToList();
        var others = events.Where(e => e.Kind != TriggerKind.Frame && Rules(e.Body, []).Count > 0).ToList();
        foreach (var frame in events.Where(e => e.Kind == TriggerKind.Frame)) left.Add(Card(frame.Id, NodeStyle.Event, frame.Title, null, Rules(frame.Body, null), frame.Source, null));
        if (others.Count > 0)
        {
            var node = new GraphNode
            {
                Id = "table:other", Style = NodeStyle.Table, Title = "Other triggers", Subtitle = "Each does several things, open to see",
                Rows = others.Select(e => new GraphRow { Kind = RowKind.Call, Lead = e.Title, Text = Summary(e.Body), Source = e.Source, Target = e.Id }).ToList()
            };
            GraphMetrics.Measure(node, 0, 0);
            left.Insert(0, node);
        }
        foreach (var node in left) { node.Offset(-node.Bounds.Left, eventsHeight - node.Bounds.Top); eventsHeight = node.Bounds.Bottom + CardGap; }
        view.Nodes.AddRange(left);

        var areas = scene.Methods.Values.Where(m => !m.IsCosmetic).GroupBy(m => AreaOf(scene, m)).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(group =>
        {
            var node = new GraphNode
            {
                Id = "area:" + group.Key, Style = NodeStyle.Method, Title = group.Key, Subtitle = group.First().Source.FileName,
                Rows = group.OrderBy(m => m.Source.StartLine).Select(m => new GraphRow { Kind = RowKind.Call, Lead = m.Title, Text = Summary(m.Body), Source = m.Source, Target = m.Id }).ToList()
            };
            GraphMetrics.Measure(node, 0, 0, 400);
            return node;
        }).ToList();

        // Shortest column first keeps the block roughly as tall as the triggers beside it.
        int columns = Math.Max(2, (int)Math.Ceiling(areas.Sum(a => a.Bounds.Height + CardGap) / Math.Max(1400, eventsHeight)));
        var heights = new float[columns];
        float startX = left.Select(n => n.Bounds.Right).DefaultIfEmpty(0).Max() + ColumnGap;
        foreach (var area in areas)
        {
            int c = Array.IndexOf(heights, heights.Min());
            area.Offset(startX + c * 430 - area.Bounds.Left, heights[c] - area.Bounds.Top);
            heights[c] = area.Bounds.Bottom + CardGap;
        }
        view.Nodes.AddRange(areas);
        return view;
    }

    private GraphView AreaCards(string area)
    {
        var nodes = scene.Methods.Values.Where(m => AreaOf(scene, m) == area && !m.IsCosmetic).OrderBy(m => callers.GetValueOrDefault(m.Id)).ThenBy(m => m.Source.StartLine).Select(MethodCard).ToList();
        var called = nodes.SelectMany(n => targets[n.Id]).ToHashSet();
        return Map(nodes.OrderBy(n => called.Contains(n.Id)).ToList());
    }

    // What a behaviour touches, without when or why.
    private string Summary(LogicBlock body)
    {
        var steps = body.Descendants().OfType<ActionStep>().ToList();
        var parts = new List<string>();
        void Part(string verb, IEnumerable<string?> names, int most)
        {
            var list = names.OfType<string>().Select(n => n.Length > 26 ? Words.Clip(n, 26) : n).Distinct().ToList();
            if (list.Count == 0) return;
            parts.Add($"{verb} {string.Join(", ", list.Take(most))}{(list.Count > most ? $" +{list.Count - most}" : "")}");
        }
        Part("spawns", steps.Where(s => s.Kind == StepKind.Spawn).Select(s => s.Subject), 3);
        Part("changes", steps.Where(s => s.Kind == StepKind.State).Select(s => s.Subject), 4);
        Part("goes to", steps.Where(s => s.Kind == StepKind.Scene).Select(s => s.Text.Replace("Go to ", "").ToLowerInvariant()), 2);
        Part("runs", steps.Where(s => s.Kind == StepKind.Call && s.Target != null && scene.Methods.ContainsKey(s.Target)).Select(s => scene.Methods[s.Target!].Title.ToLowerInvariant()), 3);
        if (parts.Count == 0 && steps.Any(s => s.Kind == StepKind.Motion)) parts.Add("moves things");
        if (parts.Count == 0 && steps.Any(s => s.Kind == StepKind.Say)) parts.Add("tells the player something");
        return parts.Count == 0 ? "small helper" : string.Join("; ", parts);
    }

    private GraphNode Card(string id, NodeStyle style, string title, string? note, List<GraphRow> rows, SourceSpan source, string? method, int site = -1)
    {
        targets[id] = rows.Select(r => r.Target).OfType<string>().ToList();
        int most = style == NodeStyle.Event ? RowsPerEvent : RowsPerCard;
        var shown = rows.Count <= most ? rows : [.. rows.Take(most - 1), new GraphRow { Kind = RowKind.More, Text = $"{rows.Count - most + 1} more, open to see" }];
        var node = new GraphNode { Id = id, Style = style, Title = title, Subtitle = note, Rows = shown, Source = source, MethodId = method, Site = site };
        GraphMetrics.Measure(node, 0, 0, CardWidth);
        return node;
    }

    private void Place(Dictionary<string, GraphNode> nodes, Dictionary<string, int> column)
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
            if (Shared(node.Id)) return float.MaxValue;
            var own = ports.Where(p => p.Target == node.Id).Select(p => p.Y).ToList();
            return own.Count == 0 ? float.MaxValue : own.Average();
        }
    }

    // Flattens a flow into "if this: that" lines. Conditions pile up as the code nests; the last
    // two are shown and an ellipsis says when there were more.
    private List<GraphRow> Rules(LogicBlock body, List<(LoopStep Loop, string? When)>? collisions)
    {
        var rows = new List<GraphRow>();
        string? current = null;
        Walk(body, []);
        return rows;

        void Walk(LogicBlock block, IReadOnlyList<string> when)
        {
            foreach (var step in block.Steps.Where(options.Shows))
                switch (step)
                {
                    case ActionStep { Kind: StepKind.Timer }: break;
                    case ActionStep action: Add(action, Lead(when)); break;
                    case GuardStep guard: when = [.. when, guard.Condition]; break;
                    case LoopStep { IsCollision: true } touching when collisions != null: collisions.Add((touching, Lead(when))); break;
                    case LoopStep loop: Walk(loop.Body, loop.IsCollision ? [.. when, "things touch"] : loop.Text.StartsWith("For each", StringComparison.Ordinal) ? [.. when, "for each" + loop.Text[8..]] : when); break;
                    case DecisionStep decision:
                        foreach (var branch in decision.Branches) Walk(branch.Body, [.. when, When(decision, branch)]);
                        if (decision.Rest != null) when = [.. when, decision.Rest];
                        break;
                }
        }

        static string When(DecisionStep decision, LogicBranch branch) =>
            decision.Question != null ? $"{decision.Question.Replace("Which ", "").TrimEnd('?')} is {branch.Condition}"
            : branch.IsOtherwise ? branch.Meaning ?? "none of those" : branch.Condition;

        static string? Lead(IReadOnlyList<string> when)
        {
            if (when.Count == 0) return null;
            var last = when.TakeLast(2).ToList();
            var each = last.Where(w => w.StartsWith("for each", StringComparison.Ordinal)).Select(w => Words.Clip(w, 80)).ToList();
            string tests = Words.All(last.Where(w => !w.StartsWith("for each", StringComparison.Ordinal)).Select(w => Words.Clip(w, 110)));
            return (when.Count > 2 ? "… " : "") + string.Join(", ", each.Append(tests.Length > 0 ? "if " + tests : "").Where(t => t.Length > 0));
        }

        void Add(ActionStep action, string? lead)
        {
            var kind = FlowBuilder.Kind(action.Kind);
            string words = Words.Clip(action.Text, 70);
            bool same = rows.Count > 0 && lead == current;
            if (same && rows[^1] is { Target: null } last && action.Target == null && last.Kind == kind && last.Text.Length + words.Length < 100)
                rows[^1] = new GraphRow { Kind = kind, Lead = last.Lead, Continues = last.Continues, Text = last.Text + ";  " + words, Source = last.Source, Site = last.Site };
            else rows.Add(new GraphRow { Kind = kind, Lead = same ? null : lead, Continues = same && lead != null, Text = words, Source = action.Source, Site = action.Site, Target = action.Target });
            current = lead;
        }
    }
}
