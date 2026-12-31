using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Rendering;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Controls;

// A pan and zoom surface for a laid out graph. Drag to pan, scroll to zoom at the pointer.
public sealed class GraphCanvas : Control
{
    public const float MinimumZoom = 0.05f;
    public const float MaximumZoom = 2.5f;

    private static readonly IBrush Nothing = Brush.Parse(GraphPainter.Background.ToString());
    private static readonly IPen FocusPen = new Pen(Brush.Parse("#7FB2FF"), 2);

    private GraphView? graph;
    private PaintState state = new();
    private Point pressed;
    private Point last;
    private bool dragging;
    private bool fitPending;
    // All of it was asked for, which stays so when the room for it changes.
    private bool showsWhole;

    public GraphCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, change) =>
        {
            if (showsWhole) { Fit(whole: true); return; }
            if (fitPending && fillsView) Start();
            else if (fitPending) Fit();
            // What was in the middle stays there when somebody drags the panel's border.
            else if (!change.WidthChanged) SettleMap();
            else if (change.PreviousSize.Width > 0) Look(new SKPoint(Pan.X + (float)(change.NewSize.Width - change.PreviousSize.Width) / 2, Pan.Y), Zoom);
        };
        GotFocus += (_, _) => InvalidateVisual();
        LostFocus += (_, _) => InvalidateVisual();
    }

    public event Action<GraphView>? Shown;
    public event Action<GraphNode?, GraphRow?>? Selected;
    public event Action<GraphNode, GraphRow?>? Opened;

    public float Zoom { get; private set; } = 1;
    public SKPoint Pan { get; private set; }

    public GraphView? Graph => graph;

    public PaintState State
    {
        get => state;
        set { state = value; InvalidateVisual(); }
    }

    // Opens on the whole graph. With little room, only when all of it can be read there, and else at
    // reading size on the card named, or at the beginning.
    public void Show(GraphView view, bool keepPlace = false, bool littleRoom = false, GraphNode? on = null)
    {
        graph = view;
        Shown?.Invoke(view);
        (start, fillsView) = (on, littleRoom);
        shownLast = null;
        if (keepPlace) { SettleMap(); InvalidateVisual(); }
        else if (littleRoom) Start();
        else Fit();
    }

    // Nothing to show for now, because another game is being read.
    public void Clear()
    {
        gliding++;
        (graph, start, shownLast, mapAt) = (null, null, null, null);
        State = new PaintState();
        InvalidateVisual();
    }

    private GraphNode? start;
    private bool fillsView;

    private void Start()
    {
        fitPending = Bounds.Width < 1;
        if (fitPending || graph == null) return;
        var (pan, zoom) = Framing(graph.Bounds);
        if (zoom < Readable) (pan, zoom) = Around(start?.Bounds ?? SKRect.Create(graph.Bounds.Left, graph.Bounds.Top, 0, 0));
        Look(pan, zoom);
    }

    // A readable view with this in it, filled with as much of the rest as there is room for: one
    // card in the middle would leave half the panel empty beside it.
    private (SKPoint Pan, float Zoom) Around(SKRect area)
    {
        const float margin = 24;
        float width = (float)Bounds.Width, height = (float)Bounds.Height;
        float zoom = Math.Clamp((width - margin * 2) / Math.Max(1, graph!.Bounds.Width), Readable, Reading);
        float wide = width / zoom, tall = height / zoom, edge = margin / zoom;
        float left = Within(area.MidX - wide / 2, graph.Bounds.Left - edge, graph.Bounds.Right + edge - wide);
        // Near the top, because what follows from it is below and beside it.
        float top = Within(area.Top - Math.Max(edge, Math.Min(tall / 4, (tall - area.Height) / 2)), graph.Bounds.Top - edge, graph.Bounds.Bottom + edge - tall);
        return (new SKPoint(-left * zoom, -top * zoom), zoom);

        // All of it fits this way: in the middle. Otherwise no further than its ends.
        static float Within(float wanted, float first, float last) => last < first ? (first + last) / 2 : Math.Clamp(wanted, first, last);
    }

    public void Look(SKPoint pan, float zoom)
    {
        gliding++;
        showsWhole = false;
        Zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);
        Pan = pan;
        fitPending = false;
        SettleMap();
        InvalidateVisual();
    }

    public void Fit(bool whole = false)
    {
        fillsView = false;
        fitPending = Bounds.Width < 1;
        if (fitPending || graph == null) return;
        // Tall graphs start readable at the top rather than whole and tiny, unless all of it is asked for.
        var (pan, zoom) = Framing(graph.Bounds, whole ? MinimumZoom : 0.45f);
        Look(pan, zoom);
        showsWhole = whole;
    }

    public (SKPoint Pan, float Zoom) Framing(SKRect area, float smallest = MinimumZoom, float largest = 1.25f)
    {
        const float margin = 28;
        float width = (float)Bounds.Width, height = (float)Bounds.Height;
        float whole = Math.Min((width - margin * 2) / Math.Max(1, area.Width), (height - margin * 2) / Math.Max(1, area.Height));
        float zoom = Math.Clamp(whole, smallest, largest);
        float x = area.Width * zoom <= width - margin ? (width - area.Width * zoom) / 2 : margin;
        float y = area.Height * zoom <= height - margin ? (height - area.Height * zoom) / 2 : margin;
        return (new SKPoint(x - area.Left * zoom, y - area.Top * zoom), zoom);
    }

    // The smallest size at which rows can still be read, and the one it goes to from further away.
    public const float Readable = 0.7f;
    public const float Reading = 0.8f;

    // The whole card where there is room for it, or else its full width at the row that matters.
    public void Reveal(GraphNode node, GraphRow? row)
    {
        const float margin = 24;
        float zoom = Zoom < Readable ? Reading : Zoom;
        if (node.Bounds.Width * zoom > Bounds.Width - margin * 2 && zoom > Readable)
        {
            Zoom = zoom = Readable;
            InvalidateVisual();
        }
        bool fits = node.Bounds.Height * zoom <= Bounds.Height - margin * 2;
        Reveal(fits ? node.Bounds
            : row == null ? SKRect.Create(node.Bounds.Left, node.Bounds.Top, node.Bounds.Width, Math.Min(node.Bounds.Height, 60))
            : SKRect.Create(node.Bounds.Left, node.Bounds.Top + row.Top, node.Bounds.Width, row.Height));
    }

    // Where the small map is, in the corner, when only part of the graph is on screen.
    public SKRect? MapPlace
    {
        get
        {
            if (graph == null || Bounds.Width < 420 || Bounds.Height < 300) return null;
            var (all, width, height) = (graph.Bounds, (float)Bounds.Width, (float)Bounds.Height);
            if (all.Left * Zoom + Pan.X >= -1 && all.Top * Zoom + Pan.Y >= -1 && all.Right * Zoom + Pan.X <= width + 1 && all.Bottom * Zoom + Pan.Y <= height + 1) return null;
            float scale = Math.Min(140 / Math.Max(1, all.Width), 170 / Math.Max(1, all.Height)), edge = GraphPainter.MapMargin * 2;
            float wide = Math.Max(36, all.Width * scale + edge), tall = Math.Max(36, all.Height * scale + edge);
            var at = mapAt ?? new SKPoint(width, height);
            return SKRect.Create(Math.Clamp(at.X, 10, width - wide - 10), Math.Clamp(at.Y, 10, height - tall - 10), wide, tall);
        }
    }

    // The map covers part of a card, because there is no free place for it. The card shows through
    // and keeps its clicks; only where the map has nothing under it, it is there for the pointer.
    public bool MapIsFaint => mapCovers && !overMap;

    // Raised when the map appears, goes or finds another place.
    public event Action? MapChanged;

    private bool IsOnMap(Point at) => MapPlace is { } map && map.Contains((float)at.X, (float)at.Y) && (!mapCovers || Hit(at).Node == null);

    private SKPoint? mapAt;
    private bool mapCovers, overMap, held;
    // What was brought into view last. The map covers anything else first.
    private SKRect? shownLast;

    // Finds the map a place along the edges where it covers nothing, starting at the bottom right.
    // Only when the view has come to rest, and it stays where it is while that place is free.
    private void SettleMap()
    {
        if (held) return;
        if (MapPlace is not { } now) { mapCovers = false; MapChanged?.Invoke(); return; }
        float width = (float)Bounds.Width, height = (float)Bounds.Height, right = width - now.Width - 10, bottom = height - now.Height - 10;
        var visible = SKRect.Create(-Pan.X / Zoom, -Pan.Y / Zoom, width / Zoom, height / Zoom);
        var taken = graph!.Nodes.Select(n => n.Bounds).Concat(graph.Wires.Where(w => w.Label.Count > 0).Select(GraphPainter.LabelBox)).Where(visible.IntersectsWith).Select(OnScreen).ToList();
        // A card is found by its title, so that is the last part of it to be covered.
        var titles = graph.Nodes.Where(n => n.HeaderHeight > 0 && visible.IntersectsWith(n.Bounds)).Select(n => OnScreen(SKRect.Create(n.Bounds.Left, n.Bounds.Top, n.Bounds.Width, n.HeaderHeight))).ToList();
        var shown = shownLast is { } last ? OnScreen(last) : SKRect.Empty;

        var best = new SKPoint(now.Left, now.Top);
        float least = Covered(best);
        if (least > 0)
            foreach (var place in Down(bottom, right).Concat(Across(right, bottom)).Concat(Across(right, 10)).Concat(Down(bottom, 10)))
            {
                float covered = Covered(place);
                if (covered >= least - 0.5f) continue;
                (best, least) = (place, covered);
                if (least <= 0) break;
            }
        (mapAt, mapCovers) = (best, least > 0);
        MapChanged?.Invoke();
        InvalidateVisual();

        static IEnumerable<SKPoint> Down(float bottom, float x) { for (float y = bottom; y >= 10; y -= 12) yield return new SKPoint(x, y); }
        static IEnumerable<SKPoint> Across(float right, float y) { for (float x = right; x >= 10; x -= 12) yield return new SKPoint(x, y); }
        SKRect OnScreen(SKRect area) => new(area.Left * Zoom + Pan.X - 4, area.Top * Zoom + Pan.Y - 4, area.Right * Zoom + Pan.X + 4, area.Bottom * Zoom + Pan.Y + 4);
        float Covered(SKPoint at)
        {
            var map = SKRect.Create(at.X, at.Y, now.Width, now.Height);
            return taken.Sum(area => Shared(area, map)) + titles.Sum(area => Shared(area, map)) * 5 + Shared(shown, map) * 1000;
        }
        static float Shared(SKRect a, SKRect b) => a.IntersectsWith(b) ? (Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) * (Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top)) : 0;
    }

    private bool onMap;

    private void GoToOnMap(SKRect place, Point at)
    {
        float scale = GraphPainter.MapScale(graph!, place);
        float x = graph!.Bounds.MidX + ((float)at.X - place.MidX) / scale, y = graph.Bounds.MidY + ((float)at.Y - place.MidY) / scale;
        Look(new SKPoint((float)Bounds.Width / 2 - x * Zoom, (float)Bounds.Height / 2 - y * Zoom), Zoom);
    }

    // Brings part of the graph into view at a size that can be read, moving no further than that takes.
    public void Reveal(SKRect area)
    {
        if (Bounds.Width < 1) return;
        shownLast = area;
        if (Zoom < Readable)
        {
            var (pan, zoom) = Around(area);
            Glide(pan, zoom);
            return;
        }
        const float margin = 24;
        float left = area.Left * Zoom + Pan.X, top = area.Top * Zoom + Pan.Y, right = area.Right * Zoom + Pan.X, bottom = area.Bottom * Zoom + Pan.Y;
        float width = (float)Bounds.Width, height = (float)Bounds.Height;
        float x = left < margin || right - left > width - margin * 2 ? margin - left : right > width - margin ? width - margin - right : 0;
        float y = top < margin || bottom - top > height - margin * 2 ? margin - top : bottom > height - margin ? height - margin - bottom : 0;
        if (Math.Abs(x) + Math.Abs(y) < 1) { SettleMap(); return; }
        Glide(new SKPoint(Pan.X + x, Pan.Y + y), Zoom);
    }

    private int gliding;

    private void Glide(SKPoint to, float zoom)
    {
        int mine = ++gliding;
        showsWhole = false;
        if (TopLevel.GetTopLevel(this) is not { } window) { Look(to, zoom); return; }
        var from = Pan;
        float size = Zoom;
        TimeSpan? began = null;
        window.RequestAnimationFrame(Next);

        void Next(TimeSpan now)
        {
            if (mine != gliding) return;
            began ??= now;
            double part = Math.Min(1, (now - began.Value).TotalMilliseconds / 220), eased = 1 - Math.Pow(1 - part, 3);
            Zoom = (float)(size + (zoom - size) * eased);
            Pan = new SKPoint((float)(from.X + (to.X - from.X) * eased), (float)(from.Y + (to.Y - from.Y) * eased));
            InvalidateVisual();
            if (part < 1) window.RequestAnimationFrame(Next); else SettleMap();
        }
    }

    public SKPoint ToGraph(Point point) => new(((float)point.X - Pan.X) / Zoom, ((float)point.Y - Pan.Y) / Zoom);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        pressed = last = e.GetPosition(this);
        dragging = false;
        e.Pointer.Capture(this);
        e.Handled = true;
        held = true;
        onMap = IsOnMap(pressed);
        if (onMap) { GoToOnMap(MapPlace!.Value, pressed); return; }
        if (e.ClickCount == 2 && Hit(pressed) is ({ } node, var row)) Opened?.Invoke(node, row);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            if (onMap) { if (MapPlace is { } map) GoToOnMap(map, at); return; }
            dragging |= Math.Abs(at.X - pressed.X) + Math.Abs(at.Y - pressed.Y) > 5;
            if (dragging) Look(new SKPoint(Pan.X + (float)(at.X - last.X), Pan.Y + (float)(at.Y - last.Y)), Zoom);
            last = at;
            return;
        }
        SetOverMap(IsOnMap(at));
        string? hovered = overMap ? null : Hit(at).Node?.Id;
        if (hovered != state.HoveredNode) State = state with { HoveredNode = hovered };
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SetOverMap(false);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        held = false;
    }

    private void SetOverMap(bool over)
    {
        if (over == overMap) return;
        overMap = over;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        held = false;
        SettleMap();
        if (dragging || onMap) return;
        var (node, row) = Hit(e.GetPosition(this));
        Select(node, row);
        if (node == null) return;
        // Not before a second click can land, which has to find the card where it was.
        int still = gliding;
        DispatcherTimer.RunOnce(() => { if (still == gliding && state.SelectedNode == node.Id && graph?.Nodes.Contains(node) == true) Reveal(node, row); }, TimeSpan.FromMilliseconds(450));
    }

    public void Select(GraphNode? node, GraphRow? row)
    {
        State = state with { SelectedNode = node?.Id, SelectedRow = row };
        Selected?.Invoke(node, row);
    }

    // Arrows move from step to step, Space goes to the step's code, Enter opens what it leads to.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (graph == null || graph.Nodes.Count == 0 || e.KeyModifiers != KeyModifiers.None) return;
        var node = graph.Nodes.FirstOrDefault(n => n.Id == state.SelectedNode);
        var row = state.SelectedRow != null && node?.Rows.Contains(state.SelectedRow) == true ? state.SelectedRow : null;
        switch (e.Key)
        {
            case Key.Down or Key.Up or Key.Left or Key.Right when node == null: Highlight(graph.Nodes[0], null); break;
            case Key.Down: Step(1); break;
            case Key.Up: Step(-1); break;
            case Key.Right: Beside(1); break;
            case Key.Left: Beside(-1); break;
            case Key.Space when node != null: Select(node, row); break;
            case Key.Enter when node != null:
                if ((row?.Target ?? node.MethodId) != null || node.IsExpanded) Opened?.Invoke(node, row); else Select(node, row);
                break;
            default: return;
        }
        e.Handled = true;

        // Through the rows of a card, then on to the next card.
        void Step(int by)
        {
            int at = row == null ? -1 : node!.Rows.ToList().IndexOf(row), next = at + by;
            if (next >= -1 && next < node!.Rows.Count) { Highlight(node, next < 0 ? null : node.Rows[next]); return; }
            int card = graph!.Nodes.IndexOf(node!) + by;
            if (card >= 0 && card < graph.Nodes.Count) Highlight(graph.Nodes[card], by < 0 ? graph.Nodes[card].Rows.LastOrDefault() : null);
        }

        // The nearest card on that side, looking across from where the reader is.
        void Beside(int side)
        {
            float x = node!.Bounds.MidX, y = row == null ? node.Bounds.Top : node.Bounds.Top + row.Top;
            var next = graph!.Nodes.Where(n => n != node && (side > 0 ? n.Bounds.Left >= node.Bounds.Right : n.Bounds.Right <= node.Bounds.Left))
                .MinBy(n => Math.Abs(n.Bounds.MidX - x) + 2 * Math.Max(0, Math.Max(n.Bounds.Top - y, y - n.Bounds.Bottom)));
            if (next != null) Highlight(next, null);
        }
    }

    // Selects without going anywhere, for moving about.
    private void Highlight(GraphNode node, GraphRow? row)
    {
        State = state with { SelectedNode = node.Id, SelectedRow = row };
        Reveal(node, row);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomAt(e.GetPosition(this), Zoom * (float)Math.Pow(1.18, e.Delta.Y));
        e.Handled = true;
    }

    public void ZoomAt(Point at, float zoom)
    {
        zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);
        var fixedPoint = ToGraph(at);
        Look(new SKPoint((float)at.X - fixedPoint.X * zoom, (float)at.Y - fixedPoint.Y * zoom), zoom);
    }

    private (GraphNode? Node, GraphRow? Row) Hit(Point point)
    {
        var at = ToGraph(point);
        return graph?.NodeAt(at) is { } node ? (node, GraphView.RowAt(node, at)) : (null, null);
    }

    public override void Render(DrawingContext context)
    {
        if (graph != null) context.Custom(new Draw(new Rect(Bounds.Size), graph, state, Pan, Zoom, MapPlace, MapIsFaint));
        else context.FillRectangle(Nothing, new Rect(Bounds.Size));
        if (IsFocused) context.DrawRectangle(FocusPen, new Rect(Bounds.Size).Deflate(1));
    }

    private sealed class Draw(Rect bounds, GraphView graph, PaintState state, SKPoint pan, float zoom, SKRect? map, bool faint) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            using var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
            if (lease == null) return;
            var canvas = lease.SkCanvas;
            canvas.Save();
            canvas.ClipRect(SKRect.Create((float)bounds.Width, (float)bounds.Height));
            canvas.Clear(GraphPainter.Background);
            canvas.Translate(pan.X, pan.Y);
            canvas.Scale(zoom);
            var visible = SKRect.Create(-pan.X / zoom, -pan.Y / zoom, (float)bounds.Width / zoom, (float)bounds.Height / zoom);
            GraphPainter.Paint(canvas, graph, zoom, visible, state);
            canvas.Restore();
            if (map is { } place) GraphPainter.PaintMap(canvas, graph, place, visible, state, faint);
        }
    }
}
