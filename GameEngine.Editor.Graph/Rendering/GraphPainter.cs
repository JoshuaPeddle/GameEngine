using GameEngine.Editor.Graph.Layout;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Rendering;

public sealed record PaintState
{
    public string? SelectedNode { get; init; }
    public GraphRow? SelectedRow { get; init; }
    public string? HoveredNode { get; init; }

    // 0 to 1: how recently the code behind a site ran. Null when nothing is being traced.
    public Func<int, float>? Heat { get; init; }
    // Null for a step whose runs cannot be counted.
    public Func<int, long?>? Count { get; init; }

    // What an edit has just changed, and how strongly that still shows, from 1 down to 0.
    public GraphChanges? Changes { get; init; }
    public float ChangeStrength { get; init; } = 1;

    // The stages a running scene is in now.
    public IReadOnlySet<string>? Current { get; init; }
}

// Draws a laid out graph on any Skia canvas, so the window and the exported image are the same
// picture and an image can be made with no display.
public static class GraphPainter
{
    public static readonly SKColor Background = SKColor.Parse("#14161B");
    // The colour the code editor marks changed lines with.
    private static readonly SKColor Fresh = SKColor.Parse("#C98A2B");
    private static readonly SKColor CardFill = SKColor.Parse("#21252E");
    private static readonly SKColor CardEdge = SKColor.Parse("#3A4150");
    private static readonly SKColor Ink = SKColor.Parse("#E8ECF3");
    private static readonly SKColor Quiet = SKColor.Parse("#9AA5B8");
    private static readonly SKColor Hot = SKColor.Parse("#7CFFB2");
    private static readonly SKColor Selected = SKColor.Parse("#FFFFFF");

    private const float TitleOnlyBelow = 0.42f;

    public static (string Label, SKColor Color) Chip(RowKind kind) => kind switch
    {
        RowKind.Set => ("SET", SKColor.Parse("#B493F5")),
        RowKind.Move => ("MOVE", SKColor.Parse("#6FB1FF")),
        RowKind.Timer => ("TIMER", SKColor.Parse("#C9B458")),
        RowKind.Spawn => ("SPAWN", SKColor.Parse("#6FD28C")),
        RowKind.Remove => ("REMOVE", SKColor.Parse("#FF8A7A")),
        RowKind.Sound => ("SOUND", SKColor.Parse("#5FD0CF")),
        RowKind.Wait => ("WAIT", SKColor.Parse("#F5B65A")),
        RowKind.Say => ("SAY", SKColor.Parse("#E0C5A0")),
        RowKind.Scene => ("GO TO", SKColor.Parse("#FF9BD2")),
        RowKind.Look => ("LOOK", SKColor.Parse("#8D98AB")),
        RowKind.Call => ("DO", SKColor.Parse("#86A8E8")),
        RowKind.Code => ("AS CODE", SKColor.Parse("#FFD166")),
        RowKind.Detail => ("DETAIL", SKColor.Parse("#6D7788")),
        RowKind.Else => ("ELSE", SKColor.Parse("#F5B65A")),
        RowKind.Always => ("ALWAYS", SKColor.Parse("#F5B65A")),
        RowKind.Try => ("TRY", SKColor.Parse("#F5B65A")),
        RowKind.OnlyIf => ("ONLY IF", SKColor.Parse("#F5B65A")),
        RowKind.If => ("IF", SKColor.Parse("#F5B65A")),
        RowKind.Stop => ("STOP", SKColor.Parse("#FF8A7A")),
        _ => ("", SKColor.Parse("#8D98AB"))
    };

    private static SKColor Header(NodeStyle style) => style switch
    {
        NodeStyle.Event => SKColor.Parse("#8E2F3B"),
        NodeStyle.Table => SKColor.Parse("#7A3560"),
        NodeStyle.Decision => SKColor.Parse("#7A5520"),
        NodeStyle.Loop => SKColor.Parse("#4B5A2A"),
        NodeStyle.Method => SKColor.Parse("#2B4C7E"),
        NodeStyle.State => SKColor.Parse("#5B3F91"),
        _ => CardFill
    };

    public static SKBitmap ToBitmap(GraphView view, float scale = 1.5f, PaintState? state = null, float margin = 40)
    {
        var bounds = view.Bounds;
        string[] legend = state?.Count == null ? [RowsLegend] : [RowsLegend, CountsLegend];
        var lines = legend.SelectMany(l => GraphMetrics.Wrap(l, GraphMetrics.SmallFont, Math.Max(520, bounds.Width), 8)).ToList();
        bounds = new SKRect(bounds.Left, bounds.Top - lines.Count * 16 - 14, Math.Max(bounds.Right, bounds.Left + 520), bounds.Bottom);
        const float largest = 16000;
        scale = Math.Min(scale, largest / Math.Max(1, Math.Max(bounds.Width, bounds.Height) + margin * 2));
        var bitmap = new SKBitmap((int)Math.Ceiling((bounds.Width + margin * 2) * scale), (int)Math.Ceiling((bounds.Height + margin * 2) * scale));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(Background);
        canvas.Scale(scale);
        canvas.Translate(margin - bounds.Left, margin - bounds.Top);
        using var quiet = Fill(Quiet);
        for (int i = 0; i < lines.Count; i++) canvas.DrawText(lines[i], bounds.Left, bounds.Top + 12 + i * 16, SKTextAlign.Left, GraphMetrics.SmallFont, quiet);
        Paint(canvas, view, 1, bounds, state ?? new PaintState());
        return bitmap;
    }

    // `zoom` only picks the level of detail; the caller has already scaled the canvas.
    public static void Paint(SKCanvas canvas, GraphView view, float zoom, SKRect visible, PaintState state)
    {
        foreach (var frame in view.Frames.Where(f => f.Depth >= 0 && f.Bounds.IntersectsWith(visible))) Frame(canvas, frame);
        foreach (var wire in view.Wires) Wire(canvas, wire, zoom, state);
        foreach (var node in view.Nodes.Where(n => n.Bounds.IntersectsWith(visible))) Node(canvas, node, zoom, state);
        if (zoom >= TitleOnlyBelow * 0.6f)
            foreach (var wire in view.Wires.Where(w => w.Label.Count > 0)) Label(canvas, wire);
    }

    private static SKPaint Fill(SKColor color) => new() { Color = color, IsAntialias = true };
    private static SKPaint Line(SKColor color, float width) => new() { Color = color, IsAntialias = true, IsStroke = true, StrokeWidth = width, StrokeCap = SKStrokeCap.Round };

    private static void Frame(SKCanvas canvas, GraphFrame frame)
    {
        using var fill = Fill(new SKColor(0x6F, 0x95, 0xD8, 16));
        using var edge = Line(new SKColor(0x6F, 0x95, 0xD8, 70), 1.2f);
        canvas.DrawRoundRect(frame.Bounds, 12, 12, fill);
        canvas.DrawRoundRect(frame.Bounds, 12, 12, edge);
    }

    private static void Wire(SKCanvas canvas, GraphWire wire, float zoom, PaintState state)
    {
        bool near = state.HoveredNode != null && (wire.From == state.HoveredNode || wire.To == state.HoveredNode)
            || state.SelectedNode != null && (wire.From == state.SelectedNode || wire.To == state.SelectedNode);
        var color = wire.Style switch
        {
            WireStyle.Next => SKColor.Parse("#7F8BA0"),
            WireStyle.Branch => SKColor.Parse("#F5B65A"),
            WireStyle.Transition => SKColor.Parse("#A98BEA"),
            _ => SKColor.Parse("#5F7FB8")
        };
        float heat = wire.Site >= 0 ? state.Heat?.Invoke(wire.Site) ?? 0 : 0;
        if (near) color = Selected;
        else if (heat > 0) color = Mix(color, Hot, heat);
        using var paint = Line(color.WithAlpha((byte)(wire.Style == WireStyle.Call && !near ? 150 : 230)), (near ? 2.6f : 1.8f + heat * 1.6f) / Math.Clamp(zoom, 0.5f, 1));
        using var path = new SKPathBuilder();
        path.MoveTo(wire.Start);
        SKPoint arrow;
        if (wire.Style == WireStyle.Next)
        {
            if (Math.Abs(wire.Start.X - wire.End.X) < 1) path.LineTo(wire.End);
            else
            {
                float middle = (wire.Start.Y + wire.End.Y) / 2;
                path.LineTo(wire.Start.X, middle);
                path.LineTo(wire.End.X, middle);
                path.LineTo(wire.End);
            }
            arrow = new SKPoint(0, 1);
        }
        else if (wire.Bow > 0)
        {
            float low = Math.Max(wire.Start.Y, wire.End.Y) + wire.Bow;
            const float r = 14;
            float side = wire.End.X < wire.Start.X ? -1 : 1, down = wire.Start.X;
            if (wire.LeavesSideways)
            {
                down += r * 2;
                path.LineTo(down - r, wire.Start.Y);
                path.QuadTo(new SKPoint(down, wire.Start.Y), new SKPoint(down, wire.Start.Y + r));
            }
            path.LineTo(down, low - r);
            path.QuadTo(new SKPoint(down, low), new SKPoint(down + r * side, low));
            path.LineTo(wire.End.X - r * side, low);
            path.QuadTo(new SKPoint(wire.End.X, low), new SKPoint(wire.End.X, low - r));
            path.LineTo(wire.End);
            arrow = new SKPoint(0, -1);
        }
        else
        {
            float direction = wire.End.X >= wire.Start.X ? 1 : -1;
            float reach = Math.Clamp(Math.Abs(wire.End.X - wire.Start.X) * 0.5f, 26, 160);
            path.CubicTo(new SKPoint(wire.Start.X + reach * direction, wire.Start.Y), new SKPoint(wire.End.X - reach * direction, wire.End.Y), wire.End);
            arrow = new SKPoint(direction, 0);
        }
        using var drawn = path.Detach();
        canvas.DrawPath(drawn, paint);
        using var head = Fill(paint.Color);
        using var tip = new SKPathBuilder();
        const float size = 7;
        tip.MoveTo(wire.End);
        tip.LineTo(wire.End.X - arrow.X * size - arrow.Y * size * 0.6f, wire.End.Y - arrow.Y * size - arrow.X * size * 0.6f);
        tip.LineTo(wire.End.X - arrow.X * size + arrow.Y * size * 0.6f, wire.End.Y - arrow.Y * size + arrow.X * size * 0.6f);
        tip.Close();
        using var triangle = tip.Detach();
        canvas.DrawPath(triangle, head);
    }

    public static SKRect LabelBox(GraphWire wire)
    {
        float width = wire.Label.Max(line => GraphMetrics.SmallFont.MeasureText(line)) + 12, height = wire.Label.Count * 15 + 6;
        return SKRect.Create(wire.LabelAt.X, wire.Bow > 0 ? wire.LabelAt.Y : wire.LabelAt.Y - height / 2, width, height);
    }

    private static void Label(SKCanvas canvas, GraphWire wire)
    {
        var font = GraphMetrics.SmallFont;
        var box = LabelBox(wire);
        using var fill = Fill(Background.WithAlpha(235));
        using var edge = Line(SKColor.Parse("#4A3F66"), 1);
        canvas.DrawRoundRect(box, 5, 5, fill);
        canvas.DrawRoundRect(box, 5, 5, edge);
        using var ink = Fill(Ink);
        for (int i = 0; i < wire.Label.Count; i++) canvas.DrawText(wire.Label[i], box.Left + 6, box.Top + 14 + i * 15, SKTextAlign.Left, font, ink);
    }

    private static void Node(SKCanvas canvas, GraphNode node, float zoom, PaintState state)
    {
        var box = node.Bounds;
        float heat = node.Site >= 0 ? state.Heat?.Invoke(node.Site) ?? 0 : 0;
        foreach (var row in node.Rows) if (row.Site >= 0) heat = Math.Max(heat, state.Heat?.Invoke(row.Site) ?? 0);
        if (state.Current?.Contains(node.Id) == true) heat = 1;
        bool chosen = node.Id == state.SelectedNode;

        if (heat > 0.02f)
        {
            using var glow = Line(Hot.WithAlpha((byte)(heat * 130)), 7);
            canvas.DrawRoundRect(SKRect.Inflate(box, 2, 2), 10, 10, glow);
        }
        if (state.Changes is { } edit && (edit.Nodes.Contains(node.Id) || node.Rows.Any(edit.Rows.Contains)))
        {
            using var glow = Line(Fresh.WithAlpha((byte)(state.ChangeStrength * 200)), 5);
            canvas.DrawRoundRect(SKRect.Inflate(box, 3, 3), 11, 11, glow);
        }
        using (var fill = Fill(CardFill)) canvas.DrawRoundRect(box, 8, 8, fill);
        if (node.HeaderHeight > 0)
        {
            canvas.Save();
            using var corners = new SKRoundRect(box, 8, 8);
            canvas.ClipRoundRect(corners, SKClipOperation.Intersect, true);
            using var band = Fill(Header(node.Style));
            canvas.DrawRect(SKRect.Create(box.Left, box.Top, box.Width, node.Rows.Count == 0 ? box.Height : node.HeaderHeight), band);
            canvas.Restore();
        }
        var edgeColor = chosen ? Selected : node.Id == state.HoveredNode ? Quiet : Mix(node.Style is NodeStyle.State ? SKColor.Parse("#A98BEA") : CardEdge, Hot, heat);
        using (var edge = Line(edgeColor, chosen ? 2.4f : 1.2f)) canvas.DrawRoundRect(box, 8, 8, edge);

        if (zoom < TitleOnlyBelow && node.Title.Length > 0) { BigTitle(canvas, node, zoom); return; }
        using var ink = Fill(Ink);
        using var quiet = Fill(new SKColor(0xD5, 0xDC, 0xE8, 190));
        float y = box.Top + 9;
        if (node.Title.Length > 0)
        {
            foreach (var line in node.TitleLines) { canvas.DrawText(line, box.Left + GraphMetrics.Padding, y + 14, SKTextAlign.Left, GraphMetrics.TitleFont, ink); y += GraphMetrics.LineHeight; }
            foreach (var line in node.SubtitleLines) { canvas.DrawText(line, box.Left + GraphMetrics.Padding, y + 11, SKTextAlign.Left, GraphMetrics.SmallFont, quiet); y += 15; }
        }
        foreach (var row in node.Rows) Row(canvas, node, row, zoom, state);
    }

    // All of the graph in a corner, without words: where things are, what is lit or changed, and
    // which part of it is on screen.
    public static void PaintMap(SKCanvas canvas, GraphView view, SKRect place, SKRect visible, PaintState state, bool faint = false)
    {
        using var layer = new SKPaint { Color = SKColors.White.WithAlpha(faint ? (byte)90 : (byte)255) };
        canvas.SaveLayer(SKRect.Inflate(place, 2, 2), layer);
        float scale = MapScale(view, place);
        using (var back = Fill(new SKColor(0x1D, 0x20, 0x27, 235))) canvas.DrawRoundRect(place, 6, 6, back);
        using (var edge = Line(CardEdge, 1)) canvas.DrawRoundRect(place, 6, 6, edge);
        canvas.Save();
        canvas.ClipRect(SKRect.Inflate(place, -2, -2));
        canvas.Translate(place.MidX - view.Bounds.MidX * scale, place.MidY - view.Bounds.MidY * scale);
        canvas.Scale(scale);
        foreach (var node in view.Nodes)
        {
            float heat = state.Heat is { } hot ? node.Rows.Where(r => r.Site >= 0).Select(r => hot(r.Site)).DefaultIfEmpty().Max() : 0;
            bool changed = state.Changes is { } edit && (edit.Nodes.Contains(node.Id) || node.Rows.Any(edit.Rows.Contains));
            var color = Mix(Mix(Header(node.Style) == CardFill ? CardEdge : Header(node.Style), new SKColor(255, 255, 255), 0.15f), Hot, heat);
            using var fill = Fill(node.Id == state.SelectedNode ? Selected : changed ? Mix(color, Fresh, state.ChangeStrength) : color);
            canvas.DrawRect(node.Bounds, fill);
        }
        using var here = Line(Ink, 1.4f / scale);
        using var light = Fill(Ink.WithAlpha(24));
        canvas.DrawRect(visible, light);
        canvas.DrawRect(visible, here);
        canvas.Restore();
        canvas.Restore();
    }

    public const float MapMargin = 6;

    public static float MapScale(GraphView view, SKRect place) =>
        Math.Min((place.Width - MapMargin * 2) / Math.Max(1, view.Bounds.Width), (place.Height - MapMargin * 2) / Math.Max(1, view.Bounds.Height));

    // Far out, one readable name per box beats a page of unreadable rows.
    private static void BigTitle(SKCanvas canvas, GraphNode node, float zoom)
    {
        var box = node.Bounds;
        float size = Math.Clamp(12 / zoom, 14, 54);
        using var font = new SKFont(GraphMetrics.TitleFont.Typeface, size) { Edging = SKFontEdging.Antialias, Subpixel = true };
        var lines = GraphMetrics.Wrap(node.Title, font, box.Width - 16, Math.Max(1, (int)((box.Height - 6) / (size * 1.15f))));
        using var ink = Fill(Ink);
        canvas.Save();
        canvas.ClipRect(box);
        for (int i = 0; i < lines.Count; i++) canvas.DrawText(lines[i], box.Left + 9, box.Top + size * (1 + i * 1.15f), SKTextAlign.Left, font, ink);
        canvas.Restore();
    }

    private static void Row(SKCanvas canvas, GraphNode node, GraphRow row, float zoom, PaintState state)
    {
        float left = node.Bounds.Left, top = node.Bounds.Top + row.Top;
        float heat = row.Site >= 0 ? state.Heat?.Invoke(row.Site) ?? 0 : 0;
        if (heat > 0.02f || row == state.SelectedRow)
        {
            using var band = Fill(row == state.SelectedRow ? Selected.WithAlpha(36) : Hot.WithAlpha((byte)(heat * 60)));
            canvas.DrawRoundRect(SKRect.Create(left + 5, top - 1, node.Bounds.Width - 10, row.Height - 1), 4, 4, band);
        }
        if (state.Changes?.Rows.Contains(row) == true)
        {
            using var band = Fill(Fresh.WithAlpha((byte)(state.ChangeStrength * 80)));
            canvas.DrawRoundRect(SKRect.Create(left + 5, top - 1, node.Bounds.Width - 10, row.Height - 1), 4, 4, band);
        }
        var (label, color) = Chip(row.Kind);
        if (label.Length > 0)
        {
            using var chip = Fill(color.WithAlpha(46));
            using var word = Fill(color);
            canvas.DrawRoundRect(SKRect.Create(left + GraphMetrics.Padding - 2, top + 2, GraphMetrics.ChipWidth - 8, 14), 3, 3, chip);
            float width = GraphMetrics.ChipFont.MeasureText(label);
            canvas.DrawText(label, left + GraphMetrics.Padding - 2 + (GraphMetrics.ChipWidth - 8 - width) / 2, top + 12.4f, SKTextAlign.Left, GraphMetrics.ChipFont, word);
        }
        if (zoom < TitleOnlyBelow) return;
        float x = left + GraphMetrics.Padding + GraphMetrics.ChipWidth, y = top;
        using var ink = Fill(row.Kind == RowKind.More ? Quiet : Ink);
        if (row.IsConditional)
        {
            // Everything that depends on the condition sits inside its bracket.
            float from = row.Continues ? top - GraphMetrics.RowGap : top + row.LeadLines.Count * GraphMetrics.LineHeight;
            using var under = Fill(SKColor.Parse("#F5B65A").WithAlpha(26));
            using var bracket = Fill(SKColor.Parse("#F5B65A").WithAlpha(150));
            canvas.DrawRect(new SKRect(x, from, node.Bounds.Right - 6, top + row.Height - 3), under);
            canvas.DrawRect(SKRect.Create(x, from, 3, top + row.Height - 3 - from), bracket);
        }
        using var lead = Fill(SKColor.Parse("#F2C987"));
        foreach (var line in row.LeadLines) { canvas.DrawText(line, x, y + 13.5f, SKTextAlign.Left, GraphMetrics.LeadFont, lead); y += GraphMetrics.LineHeight; }
        x += row.Indent;
        foreach (var line in row.Lines) { canvas.DrawText(line, x, y + 13.5f, SKTextAlign.Left, row.Kind is RowKind.Code or RowKind.Detail ? GraphMetrics.CodeFont : GraphMetrics.TextFont, ink); y += GraphMetrics.LineHeight; }
        if (row.Target != null && row.Lines.Count > 0)
        {
            float end = x + GraphMetrics.TextFont.MeasureText(row.Lines[^1]) + 8;
            using var arrow = Line(color, 1.6f);
            canvas.DrawLine(end, y - 8.5f, end + 4, y - 5.5f + 0.5f, arrow);
            canvas.DrawLine(end + 4, y - 5, end, y - 1.5f, arrow);
        }
        if (state.Count is { } count && row.Kind is not RowKind.More && (row.Site >= 0 || row.Source != null && node.Style != NodeStyle.State))
        {
            long? runs = row.Site >= 0 ? count(row.Site) : null;
            string times = runs switch { null => "?", 0 => "not yet", < 1000 => "×" + runs, < 10_000 => $"×{runs / 1000.0:0.0}k", < 1_000_000 => $"×{runs / 1000}k", _ => $"×{runs / 1_000_000.0:0.0}m" };
            using var tint = Fill(runs is > 0 ? Hot : SKColor.Parse("#8A95A8"));
            canvas.DrawText(times, node.Bounds.Right - 8, top + 13, SKTextAlign.Right, GraphMetrics.SmallFont, tint);
        }
    }

    // The word a row starts with.
    public static string Word(RowKind kind) => Chip(kind).Label;

    public static readonly string CountsLegend = "×12  ran 12 times in this run, from wherever it was called.   not yet  has not run in this run; it still might.   ?  cannot be counted here.";

    public static readonly string RowsLegend = "A bracketed row runs only if the line above it holds. … stands for more conditions; open the card to see them all. AS CODE is shown as written because it could not be put into words.";

    private static SKColor Mix(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + (b.Red - a.Red) * t), (byte)(a.Green + (b.Green - a.Green) * t), (byte)(a.Blue + (b.Blue - a.Blue) * t), a.Alpha);
}
