using GameEngine.Editor.Graph.Model;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Layout;

public sealed record ViewOptions
{
    public bool ShowLooks { get; init; }
    public bool ShowCode { get; init; }
    public int ExpandDepth { get; init; }

    // Node ids the reader has flipped away from the default for their depth.
    public IReadOnlySet<string> Toggled { get; init; } = new HashSet<string>();

    public bool Shows(LogicStep step) => step switch
    {
        ActionStep { Kind: StepKind.Detail } => ShowCode,
        ActionStep { Kind: StepKind.Visual } => ShowLooks,
        DecisionStep or LoopStep or CallbackStep or TryStep => step.Children.Any(Any),
        _ => true
    };

    // A branch that only stops still matters: it is what keeps the rest from running.
    public bool Any(LogicBlock block) => block.Steps.Any(Shows);
}

// Lays code out the way it reads: down the page for "and then", to the right for "if" and
// "for each". The structure is a tree, so wires never cross and an edit only moves what
// follows it.
public sealed class FlowBuilder(SceneLogic scene, ViewOptions options)
{
    private const float DownGap = 26;
    private const float RightGap = 64;
    private const float BranchGap = 18;
    private const float FramePadding = 16;

    private readonly GraphView view = new() { Title = scene.Name };
    private readonly Stack<string> inside = new();

    private sealed record Placed(GraphNode First, float Right, float Bottom);

    public static GraphView Event(SceneLogic scene, LogicEvent item, ViewOptions options) =>
        new FlowBuilder(scene, options).Build(item.Id, NodeStyle.Event, item.Title, item.Note, item.Body, item.Source, null);

    public static GraphView Method(SceneLogic scene, LogicMethod method, ViewOptions options) =>
        new FlowBuilder(scene, options).Build(method.Id, NodeStyle.Method, method.Title, method.Owner.Length > 0 ? "in " + method.Owner : null, method.Body, method.Source, method.Id);

    public static GraphView Everything(SceneLogic scene, ViewOptions options)
    {
        var page = new GraphView { Title = scene.Name };
        var (tables, rest) = Tables(scene, options);
        var parts = tables.Concat(rest.Where(e => options.Any(e.Body)).Select(e => Event(scene, e, options))).ToList();
        if (parts.Count == 0) return page;
        float tallest = parts.Max(p => p.Bounds.Height);
        float area = parts.Sum(p => (p.Bounds.Width + 60) * (p.Bounds.Height + 50));
        float limit = Math.Max(tallest, (float)Math.Sqrt(area) * 0.75f);
        float x = 0, y = 0, widest = 0;
        foreach (var part in parts)
        {
            var bounds = part.Bounds;
            if (y > 0 && y + bounds.Height > limit) { x += widest + 70; y = 0; widest = 0; }
            part.Offset(x - bounds.Left, y - bounds.Top);
            page.Include(part);
            y += bounds.Height + 50;
            widest = Math.Max(widest, bounds.Width);
        }
        return page;
    }

    // Keys and buttons that do one plain thing each read better as a table than as boxes.
    internal static (List<GraphView> Tables, List<LogicEvent> Others) Tables(SceneLogic scene, ViewOptions options)
    {
        var tables = new List<GraphView>();
        var rest = scene.Events.ToList();
        foreach (var (kind, title) in new[] { (TriggerKind.Key, "Keys"), (TriggerKind.Button, "Buttons") })
        {
            var simple = scene.Events.Where(e => e.Kind == kind && Simple(e, options) != null).ToList();
            if (simple.Count < 3) continue;
            rest.RemoveAll(simple.Contains);
            var shared = simple.Select(e => Simple(e, options)!.Condition).OfType<string>().GroupBy(c => c).Where(g => g.Count() * 2 > simple.Count).MaxBy(g => g.Count())?.Key;
            var node = new GraphNode
            {
                Id = "table:" + kind, Style = NodeStyle.Table, Title = title,
                Subtitle = shared == null ? $"{simple.Count} that each do one thing" : $"Unless a row says otherwise, only if {shared}",
                Rows = simple.Select(e =>
                {
                    var (step, condition) = Simple(e, options)!;
                    string words = shared == null ? condition == null ? "" : $", if {condition}"
                        : condition == shared ? "" : condition == null ? " (always)" : $" (if {condition})";
                    return new GraphRow { Kind = Kind(step.Kind), Lead = e.Title, Text = step.Text + words, Source = e.Source, Site = step.Site, Target = step.Target };
                }).ToList()
            };
            GraphMetrics.Measure(node, 0, 0);
            var table = new GraphView();
            table.Nodes.Add(node);
            tables.Add(table);
        }
        return (tables, rest);
    }

    private sealed record OneThing(ActionStep Step, string? Condition);

    private static OneThing? Simple(LogicEvent item, ViewOptions options) =>
        item.Body.Steps.Where(options.Shows).ToList() switch
        {
            [ActionStep only] => new(only, null),
            [DecisionStep { Subject: null, Branches: [var branch] }] when branch.Body.Steps.Where(options.Shows).ToList() is [ActionStep only] => new(only, branch.Condition),
            _ => null
        };

    private GraphView Build(string id, NodeStyle style, string title, string? note, LogicBlock body, SourceSpan source, string? method)
    {
        if (method != null) inside.Push(method);
        var header = Header(id, style, title, note, body, source, method);
        GraphMetrics.Measure(header, 0, 0);
        view.Nodes.Add(header);
        var placed = Block(body, 0, header.Bounds.Bottom + DownGap, id, 0);
        if (placed != null) Down(header, placed.First);
        return view;
    }

    private GraphNode Header(string id, NodeStyle style, string title, string? note, LogicBlock body, SourceSpan source, string? method, bool expanded = false)
    {
        var hidden = body.Descendants().OfType<ActionStep>().Where(s => !options.Shows(s)).ToList();
        int looks = hidden.Count(s => s.Kind == StepKind.Visual), code = hidden.Count - looks;
        string? rest = hidden.Count == 0 ? null : "Not shown: " + string.Join(", ", new[]
            { code > 0 ? $"{code} code detail{(code == 1 ? "" : "s")}" : null, looks > 0 ? $"{looks} visual{(looks == 1 ? "" : "s")}" : null }.OfType<string>());
        return new GraphNode { Id = id, Style = style, Title = title, Subtitle = string.Join("  ·  ", new[] { note, rest }.OfType<string>()) is { Length: > 0 } s ? s : null, Source = source, MethodId = method, IsExpanded = expanded };
    }

    private Placed? Block(LogicBlock block, float x, float y, string path, int depth)
    {
        GraphNode? first = null;
        (string Id, SKPoint Exit)? previous = null;
        float right = x, bottom = y;
        var rows = new List<GraphRow>();
        int index = 0, firstRow = 0;

        void Attach(GraphNode node, float? spine = null)
        {
            first ??= node;
            if (previous is { } from)
                view.Wires.Add(new GraphWire { From = from.Id, To = node.Id, Style = WireStyle.Next, Start = from.Exit, End = spine is { } at ? new SKPoint(at, node.Bounds.Top) : Entry(node) });
        }

        void Flush()
        {
            if (rows.Count == 0) return;
            var card = new GraphNode { Id = $"{path}/{firstRow}", Style = NodeStyle.Card, Title = "", Rows = Merge(rows), Source = rows[0].Source, Site = rows[0].Site };
            rows = [];
            GraphMetrics.Measure(card, x, y);
            view.Nodes.Add(card);
            Attach(card);
            previous = (card.Id, Exit(card.Bounds));
            right = Math.Max(right, card.Bounds.Right);
            bottom = card.Bounds.Bottom;
            y = bottom + DownGap;
        }

        foreach (var step in block.Steps)
        {
            index++;
            if (!options.Shows(step)) continue;
            string id = $"{path}/{index}";
            if (rows.Count == 0) firstRow = index;
            switch (step)
            {
                case ActionStep { Target: { } target } call when scene.Methods.TryGetValue(target, out var method) && IsOpen(id, depth) && !inside.Contains(target) && options.Any(method.Body):
                {
                    Flush();
                    var header = Header(id, NodeStyle.Method, call.Text, method.Owner.Length > 0 ? "in " + method.Owner : null, method.Body, call.Source, target, expanded: true);
                    GraphMetrics.Measure(header, x + FramePadding, y + FramePadding);
                    float spine = x + GraphMetrics.SpineInset;
                    var frame = new GraphFrame { Title = method.Title, Depth = depth };
                    view.Frames.Add(frame);
                    view.Nodes.Add(header);
                    Attach(header, spine);
                    inside.Push(target);
                    var body = Block(method.Body, x + FramePadding, header.Bounds.Bottom + DownGap, id, depth + 1);
                    inside.Pop();
                    if (body != null) Down(header, body.First);
                    var area = new SKRect(x, y, Math.Max(header.Bounds.Right, body?.Right ?? 0) + FramePadding, (body?.Bottom ?? header.Bounds.Bottom) + FramePadding);
                    frame.Bounds = area;
                    previous = (header.Id, new SKPoint(spine, area.Bottom));
                    right = Math.Max(right, area.Right);
                    bottom = area.Bottom;
                    y = bottom + DownGap;
                    break;
                }
                case ActionStep action:
                    rows.Add(Row(action));
                    break;
                case GuardStep guard:
                    rows.Add(new GraphRow { Kind = RowKind.OnlyIf, Text = guard.Condition + (guard.Otherwise == null ? "" : $" (otherwise {guard.Otherwise})"), Source = guard.Source, Site = guard.Site });
                    break;
                case StopStep stop:
                    rows.Add(new GraphRow { Kind = RowKind.Stop, Text = stop.Text, Source = stop.Source, Site = stop.Site });
                    break;
                case DecisionStep decision:
                    Flush();
                    Fork(id, NodeStyle.Decision, "", decision.Branches, decision, decision.Branches.Select((b, i) => (b.IsOtherwise && decision.Subject == null ? RowKind.Else : RowKind.If,
                        b.IsOtherwise && decision.Subject == null ? "otherwise" : i > 0 && decision.Subject == null ? "otherwise, if " + b.Condition : b.Condition)).ToList());
                    break;
                case TryStep attempt:
                    Flush();
                    var parts = new List<LogicBranch> { new("", false, attempt.Body, attempt.Source, attempt.Site) };
                    parts.AddRange(attempt.Handlers);
                    if (attempt.Finally != null) parts.Add(new LogicBranch("", false, attempt.Finally, attempt.Source, -1));
                    Fork(id, NodeStyle.Decision, "", parts, attempt, parts.Select((p, i) => i == 0 ? (RowKind.Try, "this") : i <= attempt.Handlers.Count ? (RowKind.If, p.Condition["if ".Length..]) : (RowKind.Always, TryStep.AfterwardsText)).ToList());
                    break;
                case CallbackStep later:
                    Flush();
                    Fork(id, NodeStyle.Loop, Extraction.Words.Sentence(later.Text), [new LogicBranch("", false, later.Body, later.Source, later.Site)], later, null);
                    break;
                case LoopStep loop:
                    Flush();
                    Fork(id, loop.IsCollision ? NodeStyle.Event : NodeStyle.Loop, loop.IsCollision ? "When things touch" : loop.Text,
                        [new LogicBranch("", false, loop.Body, loop.Source, loop.Site)], loop, null);
                    break;
            }
        }
        Flush();
        return first == null ? null : new Placed(first, right, bottom);

        void Fork(string id, NodeStyle style, string title, IReadOnlyList<LogicBranch> branches, LogicStep step, IReadOnlyList<(RowKind Kind, string Text)>? labels)
        {
            bool loop = labels == null;
            // A branch with nothing to draw keeps its row: "otherwise" means nothing without it.
            var forkRows = labels == null ? [] : branches.Select((b, i) => new GraphRow { Kind = labels[i].Kind, Text = labels[i].Text + (options.Any(b.Body) ? "" : " (nothing shown)"), Source = b.Source, Site = b.Site }).ToList();
            var node = new GraphNode { Id = id, Style = style, Title = title, Subtitle = style == NodeStyle.Event ? "each collision, every frame" : null, Rows = forkRows, Source = step.Source, Site = step.Site };
            GraphMetrics.Measure(node, x, y);
            view.Nodes.Add(node);
            Attach(node);
            float branchX = node.Bounds.Right + RightGap, branchY = y;
            for (int i = 0; i < branches.Count; i++)
            {
                var body = Block(branches[i].Body, branchX, branchY, $"{id}.{i}", depth);
                if (body == null) continue;
                float portY = loop ? node.Bounds.Top + node.HeaderHeight / 2 : node.PortY(forkRows[i]);
                view.Wires.Add(new GraphWire
                {
                    From = id, To = body.First.Id, Style = WireStyle.Branch, Site = branches[i].Site,
                    Start = new SKPoint(node.Bounds.Right, portY),
                    End = new SKPoint(body.First.Bounds.Left, body.First.Bounds.Top + 18)
                });
                right = Math.Max(right, body.Right);
                bottom = Math.Max(bottom, body.Bottom);
                branchY = body.Bottom + BranchGap;
            }
            previous = (id, Exit(node.Bounds));
            right = Math.Max(right, node.Bounds.Right);
            bottom = Math.Max(bottom, node.Bounds.Bottom);
            y = bottom + DownGap;
        }
    }

    private bool IsOpen(string id, int depth) => depth < options.ExpandDepth != options.Toggled.Contains(id);

    private void Down(GraphNode from, GraphNode to) =>
        view.Wires.Add(new GraphWire { From = from.Id, To = to.Id, Style = WireStyle.Next, Start = Exit(from.Bounds), End = Entry(to) });

    private static SKPoint Exit(SKRect bounds) => new(bounds.Left + GraphMetrics.SpineInset, bounds.Bottom);
    private static SKPoint Entry(GraphNode node) => new(node.Bounds.Left + GraphMetrics.SpineInset, node.Bounds.Top);

    internal static RowKind Kind(StepKind kind) => kind switch
    {
        StepKind.State => RowKind.Set,
        StepKind.Motion => RowKind.Move,
        StepKind.Timer => RowKind.Timer,
        StepKind.Spawn => RowKind.Spawn,
        StepKind.Remove => RowKind.Remove,
        StepKind.Sound => RowKind.Sound,
        StepKind.Say => RowKind.Say,
        StepKind.Wait => RowKind.Wait,
        StepKind.Scene => RowKind.Scene,
        StepKind.Visual => RowKind.Look,
        StepKind.Call => RowKind.Call,
        StepKind.Code => RowKind.Code,
        _ => RowKind.Detail
    };

    private static GraphRow Row(ActionStep step) => new()
    {
        Kind = Kind(step.Kind), Text = step.Extra == null ? step.Text : $"{step.Text} ({step.Extra})", Source = step.Source, Site = step.Site, Target = step.Target
    };

    // Runs of the same routine work ("count down a, count down b") collapse into one row.
    private static List<GraphRow> Merge(List<GraphRow> rows)
    {
        var merged = new List<GraphRow>();
        for (int i = 0; i < rows.Count;)
        {
            int end = i + 1;
            string? shared = Shared(rows[i]);
            while (shared != null && end < rows.Count && rows[end].Kind == rows[i].Kind && Shared(rows[end]) == shared) end++;
            int least = rows[i].Kind == RowKind.Timer ? 2 : 4;
            if (end - i >= least)
            {
                var names = rows.Skip(i).Take(end - i).Select(r => Name(r.Text[shared!.Length..])).ToList();
                var counted = names.GroupBy(n => n).Select(g => g.Count() == 1 ? g.Key : $"{g.Key} ×{g.Count()}");
                merged.Add(new GraphRow { Kind = rows[i].Kind, Text = shared + string.Join(", ", counted), Source = rows[i].Source, Site = rows[i].Site });
            }
            else merged.AddRange(rows.Skip(i).Take(end - i));
            i = end;
        }
        return merged;

        static string Name(string text) => text.Contains(" (", StringComparison.Ordinal) ? text[..text.IndexOf(" (", StringComparison.Ordinal)] : text;
        static string? Shared(GraphRow row) => new[] { "Count down ", "Count up ", "Spawn ", "Put up text: ", "Show ", "Hide " }
            .FirstOrDefault(p => row.Kind is RowKind.Timer or RowKind.Spawn or RowKind.Look && row.Text.StartsWith(p, StringComparison.Ordinal));
    }
}
