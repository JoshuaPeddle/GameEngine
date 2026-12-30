using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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

    private GraphView? graph;
    private PaintState state = new();
    private Point pressed;
    private Point last;
    private bool dragging;
    private bool fitPending;

    public GraphCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, _) => { if (fitPending) Fit(); };
    }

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

    public void Show(GraphView view, bool keepPlace = false)
    {
        graph = view;
        if (keepPlace) InvalidateVisual();
        else Fit();
    }

    public void Look(SKPoint pan, float zoom)
    {
        Zoom = Math.Clamp(zoom, MinimumZoom, MaximumZoom);
        Pan = pan;
        fitPending = false;
        InvalidateVisual();
    }

    public void Fit()
    {
        fitPending = Bounds.Width < 1;
        if (fitPending || graph == null) return;
        // Tall graphs start readable at the top rather than whole and tiny.
        var (pan, zoom) = Framing(graph.Bounds, 0.45f);
        Look(pan, zoom);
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

    public SKPoint ToGraph(Point point) => new(((float)point.X - Pan.X) / Zoom, ((float)point.Y - Pan.Y) / Zoom);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        pressed = last = e.GetPosition(this);
        dragging = false;
        e.Pointer.Capture(this);
        if (e.ClickCount == 2 && Hit(pressed) is ({ } node, var row)) Opened?.Invoke(node, row);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            dragging |= Math.Abs(at.X - pressed.X) + Math.Abs(at.Y - pressed.Y) > 5;
            if (dragging) Look(new SKPoint(Pan.X + (float)(at.X - last.X), Pan.Y + (float)(at.Y - last.Y)), Zoom);
            last = at;
            return;
        }
        string? hovered = Hit(at).Node?.Id;
        if (hovered != state.HoveredNode) State = state with { HoveredNode = hovered };
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        if (dragging) return;
        var (node, row) = Hit(e.GetPosition(this));
        Select(node, row);
    }

    public void Select(GraphNode? node, GraphRow? row)
    {
        State = state with { SelectedNode = node?.Id, SelectedRow = row };
        Selected?.Invoke(node, row);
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
        if (graph != null) context.Custom(new Draw(new Rect(Bounds.Size), graph, state, Pan, Zoom));
        else context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
    }

    private sealed class Draw(Rect bounds, GraphView graph, PaintState state, SKPoint pan, float zoom) : ICustomDrawOperation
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
        }
    }
}
