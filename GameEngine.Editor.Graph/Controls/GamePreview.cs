using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using GameEngine.Core;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.Graph.Worker;
using GameEngine.Runner.Avalonia;

namespace GameEngine.Editor.Graph.Controls;

// Shows a game that runs in another process and passes on what the player does. Steps are asked
// for and awaited, so a slow or stuck game never holds up the window.
public sealed class GamePreview : Control, IDisposable
{
    private readonly List<string> down = [];
    private readonly List<string> up = [];
    private readonly List<PlayPointer> pointer = [];
    private readonly HostKeys keys = new();
    private readonly WayOut wayOut;
    private bool releaseAll;
    private PlayedScene? game;
    private WriteableBitmap? picture;

    public GamePreview()
    {
        ClipToBounds = true;
        Focusable = true;
        wayOut = new WayOut(this);
        AutomationProperties.SetHelpText(this, "Shift+Escape goes back to the editor.");
    }

    public HeatMap? Heat { get; private set; }
    public PlayedScene? Game => game;
    public bool IsStepping { get; private set; }

    // As sharp as the screen, up to twice: more than that costs time and cannot be seen.
    private double Density => Math.Clamp(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1, 1, 2);
    private int PixelWidth => Math.Max(1, (int)(Bounds.Width * Density));
    private int PixelHeight => Math.Max(1, (int)(Bounds.Height * Density));

    public async Task PlayAsync(TracedScene traced, CancellationToken cancel = default, bool allowRealSaves = false)
    {
        Dispose();
        var started = await traced.StartAsync(PixelWidth, PixelHeight, cancel, allowRealSaves);
        if (cancel.IsCancellationRequested) { started.Dispose(); cancel.ThrowIfCancellationRequested(); }
        game = started;
        Heat = new HeatMap(started.Counts.Length, started.Unmeasured);
        Show(started);
    }

    // Runs the game on by this much. Does nothing while the last step is still running.
    public async Task StepAsync(double seconds)
    {
        if (game is not { Problem: null } playing || IsStepping) return;
        IsStepping = true;
        try
        {
            playing.Resize(PixelWidth, PixelHeight);
            var request = new PlayRequest { Id = 0, Operation = PlayRequest.Advance, Ticks = [seconds], KeysDown = [.. down], KeysUp = [.. up], Pointer = [.. pointer], ReleaseAllKeys = releaseAll, Picture = true };
            down.Clear();
            up.Clear();
            pointer.Clear();
            releaseAll = false;
            await playing.AskAsync(request);
            if (game != playing) return;
            Heat!.Update(playing.Counts, seconds);
            Show(playing);
        }
        finally { IsStepping = false; }
    }

    private void Show(PlayedScene playing)
    {
        if (playing.Problem != null) return;
        if (picture == null || picture.PixelSize.Width != playing.Width || picture.PixelSize.Height != playing.Height)
        {
            picture?.Dispose();
            picture = new WriteableBitmap(new PixelSize(playing.Width, playing.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }
        using (var pixels = picture.Lock()) playing.ReadPicture(pixels.Address, pixels.RowBytes);
        InvalidateVisual();
    }

    public void Press(GeKeys key) => down.Add(key.ToString());
    public void Release(GeKeys key) => up.Add(key.ToString());

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (wayOut.Take(e) || game is { } playing && keys.Press(e, playing.Uses, Press)) e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (keys.Release(e, Release)) e.Handled = true;
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        wayOut.Entered(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        // What is still waiting to be sent would arrive after everything was let go.
        keys.ReleaseAll(_ => { });
        down.Clear();
        up.Clear();
        releaseAll = true;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        Point("press", e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Point("move", e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        Point("release", e);
    }

    private void Point(string type, PointerEventArgs e)
    {
        if (game == null) return;
        var at = e.GetPosition(this);
        if (type == "move" && pointer is [.., { Type: "move" }]) pointer.RemoveAt(pointer.Count - 1);
        pointer.Add(new PlayPointer(type, at.X * Density, at.Y * Density));
    }

    // Done when the last game's process is gone and its folder is deleted.
    public Task Ended { get; private set; } = Task.CompletedTask;

    public void Dispose()
    {
        game?.Dispose();
        if (game != null) Ended = game.Cleanup;
        game = null;
        Heat = null;
        keys.ReleaseAll(_ => { });
        down.Clear();
        up.Clear();
        pointer.Clear();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        if (game != null && picture != null) context.DrawImage(picture, new Rect(Bounds.Size));
        // Nobody would guess it, and it is needed only when the game takes the usual ways.
        if (!IsFocused || game is not { } playing || !playing.Uses(GeKeys.Tab) && !playing.Uses(GeKeys.Escape)) return;
        var hint = new FormattedText("Shift+Escape: back to the editor", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.White);
        var place = new Rect(6, Bounds.Height - hint.Height - 10, hint.Width + 10, hint.Height + 4);
        context.FillRectangle(new SolidColorBrush(Colors.Black, 0.65), place, 3);
        context.DrawText(hint, place.Position + new Point(5, 2));
    }
}
