using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using GameEngine.Core;
using GameEngine.Core.Systems;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;
using SkiaSharp;

namespace GameEngine.Editor.Graph.Controls;

// The scene being traced, playing beside its graph. The host calls Step, so a test or a
// recording advances it by exact amounts.
public sealed class GamePreview : Control, IDisposable
{
    private Engine? engine;
    private LogicTrace? trace;
    private SceneLogic? logic;
    private StageReader? stages;

    public GamePreview()
    {
        ClipToBounds = true;
        Focusable = true;
        SizeChanged += (_, _) => engine?.SizeChanged((int)Bounds.Width, (int)Bounds.Height);
    }

    public HeatMap? Heat { get; private set; }
    public bool IsOnTracedScene => trace?.IsOnTracedScene != false;
    public Engine? Engine => engine;
    public string? Problem => engine?.Fault?.ToString();

    public void Play(LogicTrace next, SceneLogic logic, string contentFolder)
    {
        Dispose();
        trace = next;
        this.logic = logic;
        Heat = new HeatMap(next.Counts.Length, next.Unmeasured);
        engine = new Engine(audioEnabled: false, assetSource: Content(contentFolder));
        engine.RenderOptions.DrawFps = false;
        engine.SizeChanged(Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height));
        var scene = next.CreateScene();
        engine.ChangeScene(scene);
        engine.Tick(0);
        engine.NotifyFirstPresent();
        InvalidateVisual();
    }

    // A restarted scene is a new object, so the stage is always read from the one playing now.
    public IReadOnlySet<string>? CurrentStages()
    {
        if (trace is not { IsOnTracedScene: true, Current: { } playing } || logic == null) return null;
        if (stages?.Scene != playing) stages = new StageReader(playing, logic);
        return stages.Current();
    }

    public void Step(double seconds)
    {
        if (engine == null || trace == null) return;
        engine.Tick(seconds);
        engine.NotifyFirstPresent();
        Heat!.Update(trace.Counts, seconds);
        InvalidateVisual();
    }

    public void Press(GeKeys key) => engine?.Systems.TryGet<InputSystem>()?.KeyDown(key);
    public void Release(GeKeys key) => engine?.Systems.TryGet<InputSystem>()?.KeyUp(key);

    public static IAssetSource Content(string folder) => new DelegateAssetSource(path =>
    {
        string direct = Path.Combine(folder, path);
        return File.OpenRead(File.Exists(direct) ? direct : Path.Combine(folder, "assets", path));
    });

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (engine != null && Enum.TryParse<GeKeys>(e.Key.ToString(), out var key)) { Press(key); e.Handled = true; }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (engine != null && Enum.TryParse<GeKeys>(e.Key.ToString(), out var key)) { Release(key); e.Handled = true; }
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        engine?.InputManager.ReleaseAllKeys();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        engine?.Systems.TryGet<InputSystem>()?.PointerPressed(Pointer(e));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        engine?.Systems.TryGet<InputSystem>()?.PointerMoved(Pointer(e));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        engine?.Systems.TryGet<InputSystem>()?.PointerReleased(Pointer(e));
    }

    private GameEngine.Core.Pointer.PointerEvent Pointer(PointerEventArgs e)
    {
        var at = e.GetPosition(this);
        return new GameEngine.Core.Pointer.PointerEvent(new Vec2(at.X, at.Y));
    }

    public void Dispose()
    {
        engine?.Dispose();
        trace?.Dispose();
        engine = null;
        trace = null;
        Heat = null;
        stages = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (engine != null) context.Custom(new Draw(new Rect(Bounds.Size), engine));
    }

    private sealed class Draw(Rect bounds, Engine engine) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point p) => bounds.Contains(p);
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            using var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
            if (lease == null || engine.IsDisposed || engine.Systems.TryGet<RenderSystem>() is not { } renderer) return;
            lease.SkCanvas.Save();
            lease.SkCanvas.ClipRect(SKRect.Create((float)bounds.Width, (float)bounds.Height));
            renderer.DrawEntitiesToCanvas(lease.SkCanvas, engine.GetRenderSnapshot(), SKRect.Create((float)bounds.Width, (float)bounds.Height));
            lease.SkCanvas.Restore();
        }
    }
}
