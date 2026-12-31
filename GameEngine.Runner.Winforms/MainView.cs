using GameEngine.Core;
using GameEngine.Core.Systems;
using GameEngine.Demo;
using SkiaSharp.Views.Desktop;
using System.ComponentModel;
using static GameEngine.Core.Pointer;

namespace GameEngine
{
    public partial class MainView : Form
    {
        private readonly Engine _gameEngine;
        private Point? _pointerStartPosition;
        private long _nextSyntheticSource;
        private const double SwipeThreshold = 20.0;
        private const int SyntheticKeyHoldMs = 100;

        // Coalesce pending invalidations
        private int _invalidationsPending = 0;

        // TryGet rather than Get: the container is empty between the engine's disposal and the
        // last queued control event that still refers to it.
        private InputSystem? Input => _gameEngine.Systems.TryGet<InputSystem>();

        public MainView()
        {
            InitializeComponent();
            skglControl1.PaintSurface += OnPaintSurface;

            _gameEngine = new Engine(() =>
            {
                if (!skglControl1.IsHandleCreated) return;

                if (Interlocked.Exchange(ref _invalidationsPending, 1) == 0)
                {
                    skglControl1.BeginInvoke(new Action(() =>
                    {
                        _invalidationsPending = 0;
                        skglControl1.Invalidate();
                    }));
                }
            });

            skglControl1.SizeChanged += OnSizeChanged;
            this.Load += OnSizeChanged;
            skglControl1.MouseDown += OnPointerPressed;
            skglControl1.MouseMove += OnPointerMoved;
            skglControl1.MouseUp += OnPointerReleased;

            // Without this the form keeps Tab and the arrows for moving the focus.
            skglControl1.PreviewKeyDown += (_, args) => args.IsInputKey |= KeyMap.TryGetValue(args.KeyCode, out GeKeys key) && _gameEngine.InputManager.IsMapped(key);
            skglControl1.KeyDown += KeyPressed;
            skglControl1.KeyUp += KeyReleased;


            _gameEngine.ChangeScene(new SceneMenu());
            _gameEngine.TargetFrameRate = 1000;

            _gameEngine.Start(); // Dont await this, it will block the UI thread

            FormClosed += (_, _) =>
            {
                _gameEngine.InvalidateAction = null;
                _gameEngine.Stop();
                _gameEngine.Dispose();
            };
        }

        private async Task ReleaseKeyAfterTapAsync(GeKeys key, long sourceId)
        {
            await Task.Delay(SyntheticKeyHoldMs);
            Input?.KeyUp(key, sourceId);
        }

        private void OnSizeChanged(object? sender, EventArgs args)
        {
            _gameEngine.SizeChanged(skglControl1.Width, skglControl1.Height);
        }

        private void OnPointerPressed(object? sender, MouseEventArgs e)
        {
            var point = e.Location;
            _pointerStartPosition = point;
            Input?.PointerPressed(new PointerPressEvent(new Vec2(point.X, point.Y)));
        }
        private void OnPointerMoved(object? sender, MouseEventArgs e)
        {
            var point = e.Location;
            Input?.PointerMoved(new PointerMoveEvent(new Vec2(point.X, point.Y)));
        }

        private void OnPointerReleased(object? sender, MouseEventArgs e)
        {
            if (_pointerStartPosition.HasValue)
            {
                var endPosition = e.Location;
                Input?.PointerReleased(new PointerReleaseEvent(new Vec2(endPosition.X, endPosition.Y)));

                var startPosition = _pointerStartPosition.Value;

                var key = SwipeGesture.Classify(
                    new Vec2(startPosition.X, startPosition.Y),
                    new Vec2(endPosition.X, endPosition.Y),
                    SwipeThreshold);

                if (_gameEngine.InputManager.ReleaseGesturesEnabled)
                {
                    long sourceId = ++_nextSyntheticSource;
                    Input?.KeyDown(key, sourceId);
                    _ = ReleaseKeyAfterTapAsync(key, sourceId);
                }

                _pointerStartPosition = null;
            }
        }

        void KeyPressed(object? sender, KeyEventArgs args)
        {
            if (KeyMap.TryGetValue(args.KeyCode, out GeKeys value))
                Input?.KeyDown(value, SourceOf(args.KeyCode));
        }

        void KeyReleased(object? sender, KeyEventArgs args)
        {
            if (KeyMap.TryGetValue(args.KeyCode, out GeKeys value))
                Input?.KeyUp(value, SourceOf(args.KeyCode));
        }

        // The 1 above the letters and the one of the number pad are one key for the game, held
        // until both are up. Swipes count upwards from 1, so keys count downwards.
        private static long SourceOf(Keys key) => -(long)key;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Dictionary<Keys, GeKeys> KeyMap { get; private set; } = BuildKeyMap();

        private static Dictionary<Keys, GeKeys> BuildKeyMap()
        {
            var map = new Dictionary<Keys, GeKeys>();

            foreach (var engineKey in Enum.GetValues<GeKeys>())
                foreach (var winFormsKey in HostKeysFor(engineKey))
                    map[winFormsKey] = engineKey;

            return map;
        }

        // Keys.Shift and Keys.Control exist too, but they are modifiers and never a KeyCode.
        private static Keys[] HostKeysFor(GeKeys key) => key switch
        {
            GeKeys.Shift => [Keys.ShiftKey],
            GeKeys.Ctrl => [Keys.ControlKey],
            GeKeys.Backspace => [Keys.Back],
            >= GeKeys.D0 and <= GeKeys.D9 => [Keys.D0 + (key - GeKeys.D0), Keys.NumPad0 + (key - GeKeys.D0)],
            _ => [Enum.Parse<Keys>(key.ToString())]
        };

        private void OnPaintSurface(object? sender, SKPaintGLSurfaceEventArgs e)
        {
            var renderSystem = _gameEngine.Systems.TryGet<RenderSystem>();
            if (renderSystem == null)
                return;

            var canvas = e.Surface.Canvas;
            renderSystem.DrawEntitiesToCanvas(canvas, _gameEngine.GetRenderSnapshot());
            _gameEngine.ReleaseRenderSnapshot();

            // Resume updates after first visible frame of a new scene
            _gameEngine.NotifyFirstPresent();
        }
    }
}
