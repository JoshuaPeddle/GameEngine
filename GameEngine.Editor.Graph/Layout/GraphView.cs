using GameEngine.Editor.Graph.Model;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Layout;

public enum NodeStyle { Event, Table, Card, Decision, Loop, Method, State, Note }

public enum RowKind { Set, Move, Timer, Spawn, Remove, Sound, Say, Scene, Look, Call, Code, Detail, OnlyIf, If, Else, Try, Always, Wait, Stop, More }

public enum WireStyle { Next, Branch, Call, Transition }

public sealed class GraphRow
{
    public required RowKind Kind { get; init; }
    public string? Lead { get; init; }
    public required string Text { get; init; }
    public SourceSpan? Source { get; init; }
    // Every step a row stands for, when it sums up more than one.
    public IReadOnlyList<SourceSpan> Sources { get; init; } = [];
    public int Site { get; init; } = -1;
    public string? Target { get; init; }

    // Runs only under the condition above it, named on this row or an earlier one.
    public bool IsConditional { get; init; }
    public bool Continues { get; init; }
    public float Indent => IsConditional ? GraphMetrics.Indent : 0;

    internal IReadOnlyList<string> LeadLines { get; set; } = [];
    internal IReadOnlyList<string> Lines { get; set; } = [];
    public float Top { get; internal set; }
    public float Height { get; internal set; }
}

public sealed class GraphNode
{
    public required string Id { get; init; }
    public required NodeStyle Style { get; init; }
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    public IReadOnlyList<GraphRow> Rows { get; init; } = [];
    public SourceSpan? Source { get; init; }
    public int Site { get; init; } = -1;
    public string? MethodId { get; init; }
    public bool IsExpanded { get; init; }

    internal IReadOnlyList<string> TitleLines { get; set; } = [];
    internal IReadOnlyList<string> SubtitleLines { get; set; } = [];
    public float HeaderHeight { get; internal set; }
    public SKRect Bounds { get; internal set; }

    public float PortY(GraphRow row) => Bounds.Top + row.Top + Math.Min(row.Height, GraphMetrics.LineHeight) / 2 + 3;
    internal void Offset(float x, float y) => Bounds = SKRect.Create(Bounds.Left + x, Bounds.Top + y, Bounds.Width, Bounds.Height);
}

public sealed class GraphWire
{
    public required string From { get; init; }
    public required string To { get; init; }
    public required WireStyle Style { get; init; }
    public SKPoint Start { get; internal set; }
    public SKPoint End { get; internal set; }
    public IReadOnlyList<string> Label { get; init; } = [];
    public SKPoint LabelAt { get; internal set; }
    public float Bow { get; init; }
    public bool LeavesSideways { get; init; }
    public int Site { get; init; } = -1;
    public SourceSpan? Source { get; init; }

    internal void Offset(float x, float y)
    {
        Start = new SKPoint(Start.X + x, Start.Y + y);
        End = new SKPoint(End.X + x, End.Y + y);
        LabelAt = new SKPoint(LabelAt.X + x, LabelAt.Y + y);
    }
}

public sealed class GraphFrame
{
    public required string Title { get; init; }
    public required int Depth { get; init; }
    public SKRect Bounds { get; internal set; }
    internal void Offset(float x, float y) => Bounds = SKRect.Create(Bounds.Left + x, Bounds.Top + y, Bounds.Width, Bounds.Height);
}

public sealed class GraphView
{
    public string Title { get; init; } = "";
    public List<GraphNode> Nodes { get; } = [];
    public List<GraphWire> Wires { get; } = [];
    public List<GraphFrame> Frames { get; } = [];

    public SKRect Bounds
    {
        get
        {
            var bounds = SKRect.Empty;
            foreach (var part in Nodes.Select(n => n.Bounds).Concat(Frames.Select(f => f.Bounds)))
                bounds = bounds.IsEmpty ? part : SKRect.Union(bounds, part);
            return bounds;
        }
    }

    public GraphNode? NodeAt(SKPoint point) => Nodes.LastOrDefault(n => n.Bounds.Contains(point));

    public static GraphRow? RowAt(GraphNode node, SKPoint point) =>
        node.Rows.FirstOrDefault(r => point.Y >= node.Bounds.Top + r.Top && point.Y < node.Bounds.Top + r.Top + r.Height);

    internal void Offset(float x, float y)
    {
        foreach (var node in Nodes) node.Offset(x, y);
        foreach (var wire in Wires) wire.Offset(x, y);
        foreach (var frame in Frames) frame.Offset(x, y);
    }

    internal void Include(GraphView other)
    {
        Nodes.AddRange(other.Nodes);
        Wires.AddRange(other.Wires);
        Frames.AddRange(other.Frames);
    }
}
