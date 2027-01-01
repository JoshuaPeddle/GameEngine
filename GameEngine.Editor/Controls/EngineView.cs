using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using GameEngine.Core;
using GameEngine.Core.Systems;
using GameEngine.Editor.ViewModels;
using SkiaSharp;
using static GameEngine.Core.Pointer;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GameEngine.Editor.Controls
{
    public class EngineView : Control
    {
        private Engine? _gameEngine;
        private bool _started;
        private bool _hasRunGame;
        private bool _isOnScreen;
        private LevelEditorViewModel? _vm;
        private Window? _window;

        private readonly DispatcherTimer _counting = new() { Interval = TimeSpan.FromSeconds(1) };
        private int _drawn;

        /// <summary>There is an engine behind the picture, and it was started.</summary>
        public bool IsRunningAScene => _gameEngine is { IsDisposed: false } && _started;

        // Coalesce pending invalidations
        private int _invalidationsPending = 0;

        public EngineView()
        {
            Focusable = true;
            FocusAdorner = null;
            SizeChanged += OnSizeChanged;
            DataContextChanged += OnDataContextChanged;
            PointerPressed += OnPointerPressed;
            PointerMoved += (_, e) => SendPointer(e, (input, at) => input.PointerMoved(new PointerMoveEvent(at, e.Pointer.Id, e.Pointer.Captured == this)));
            PointerReleased += (_, e) => SendPointer(e, (input, at) => input.PointerReleased(new PointerReleaseEvent(at, e.Pointer.Id, true)));
            LostFocus += (_, _) => ReleaseKeys();
            _counting.Tick += (_, _) =>
            {
                if (_vm != null)
                    _vm.FramesPerSecond = Interlocked.Exchange(ref _drawn, 0);
            };
        }

        // The preview engine is owned by this view. A game ends when nobody can see it any more. A
        // level that stands still waits, so that it is there at once when somebody comes back.
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _isOnScreen = true;
            if (_window == null && TopLevel.GetTopLevel(this) is Window window)
            {
                _window = window;
                _window.Closed += (_, _) => DisposeEngine();
            }

            _counting.Start();
            _vm?.OnCanvasOpened();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _isOnScreen = false;
            _counting.Stop();
            if (_vm is { IsShowingLevel: true, IsEngineRunning: false } && _window != null)
                _gameEngine?.SetRunning(false);
            else
                DisposeEngine();
            _vm?.OnCanvasClosed();
            base.OnDetachedFromVisualTree(e);
        }

        private static readonly Dictionary<global::Avalonia.Input.Key, GeKeys> KeyMap = Enum.GetValues<GeKeys>()
            .Where(key => Enum.TryParse<global::Avalonia.Input.Key>(key.ToString(), out _))
            .ToDictionary(key => Enum.Parse<global::Avalonia.Input.Key>(key.ToString()));

        private readonly HashSet<GeKeys> _held = new();

        // The running game gets the keyboard and the mouse, as it would in its own window. A level
        // that is being written does not.
        private InputSystem? GameInput => _vm?.IsShowingGame == true ? _gameEngine?.Systems.TryGet<InputSystem>() : null;

        private void SendPointer(global::Avalonia.Input.PointerEventArgs e, Action<InputSystem, Vec2> send)
        {
            var at = e.GetPosition(this);
            if (GameInput is { } input)
                send(input, new Vec2(at.X, at.Y));
        }

        protected override void OnKeyDown(global::Avalonia.Input.KeyEventArgs e)
        {
            // With a modifier it is a shortcut of the editor.
            if (e.KeyModifiers == global::Avalonia.Input.KeyModifiers.None && GameInput is { } input && KeyMap.TryGetValue(e.Key, out var key))
            {
                _held.Add(key);
                input.KeyDown(key);
                e.Handled = true;
            }

            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(global::Avalonia.Input.KeyEventArgs e)
        {
            if (KeyMap.TryGetValue(e.Key, out var key) && _held.Remove(key))
            {
                GameInput?.KeyUp(key);
                e.Handled = true;
            }

            base.OnKeyUp(e);
        }

        private void ReleaseKeys()
        {
            foreach (var key in _held)
                GameInput?.KeyUp(key);
            _held.Clear();
        }

        // A plain click selects what is under it; holding Shift places a new authored entity
        // there. Both go through the document, never through the live entities.
        private void OnPointerPressed(object? sender, global::Avalonia.Input.PointerPressedEventArgs e)
        {
            var position = e.GetPosition(this);
            Focus();
            SendPointer(e, (input, at) => input.PointerPressed(new PointerPressEvent(at, e.Pointer.Id)));

            if (e.KeyModifiers.HasFlag(global::Avalonia.Input.KeyModifiers.Shift))
                PlaceEntityAt(position);
            else
                SelectEntityAt(position);
        }

        private void PlaceEntityAt(Point screenPosition)
        {
            var engine = _gameEngine;
            var viewModel = _vm;
            if (engine == null || viewModel == null)
                return;

            if (!viewModel.IsShowingLevel)
            {
                viewModel.Status.Message = "Go back to the level to put something in it.";
                return;
            }

            var screenPoint = new Vec2(screenPosition.X, screenPosition.Y);

            engine.Post(e =>
            {
                if (!TryScreenToWorld(e, screenPoint, out var world))
                    return;

                Dispatcher.UIThread.Post(() =>
                    viewModel.Level.PlaceEntity(NextEntityTag(viewModel), new Vec2(Math.Round(world.X), Math.Round(world.Y))));
            });
        }

        private static string NextEntityTag(LevelEditorViewModel viewModel)
        {
            var index = 1;
            while (viewModel.Level.LevelEntities.Any(entity => entity.Tag == "entity" + index))
                index++;

            return "entity" + index;
        }

        private static bool TryScreenToWorld(Engine engine, Vec2 screenPoint, out Vec2 world)
        {
            world = default;

            var renderSystem = engine.Systems.TryGet<RenderSystem>();
            if (renderSystem == null)
                return false;

            var snapshot = new RenderSnapshot();
            engine.EntityManager.BuildRenderSnapshot(snapshot);

            return renderSystem.TryScreenToWorld(
                screenPoint, engine.InputManager.RealResolution, snapshot.ActiveCamera, out world);
        }

        private void SelectEntityAt(Point screenPosition)
        {
            var engine = _gameEngine;
            var viewModel = _vm;
            if (engine == null || viewModel == null)
                return;

            var screenPoint = new Vec2(screenPosition.X, screenPosition.Y);

            // Entities are owned by the engine thread. Pick there and hand back an immutable
            // snapshot rather than reading live components from the UI thread.
            engine.Post(e =>
            {
                var snapshot = PickEntity(e, screenPoint);
                if (snapshot == null)
                    return;

                Dispatcher.UIThread.Post(() => viewModel.EntitySelectedCommand.Execute(snapshot).Subscribe());
            });
        }

        // Picking runs against the same snapshot geometry and the same camera transform the
        // renderer uses, so an entity is selected where it was drawn — camera position and
        // zoom, sprite centring, rotation, scale and layer order included.
        private static EntitySnapshot? PickEntity(Engine engine, Vec2 screenPoint)
        {
            var renderSystem = engine.Systems.TryGet<RenderSystem>();
            if (renderSystem == null)
                return null;

            var snapshot = new RenderSnapshot();
            engine.EntityManager.BuildRenderSnapshot(snapshot);

            if (!renderSystem.TryScreenToWorld(
                    screenPoint, engine.InputManager.RealResolution, snapshot.ActiveCamera, out var world))
                return null;

            var picked = renderSystem.TryScreenToWorld(screenPoint, engine.InputManager.RealResolution, null, out var place)
                ? RenderSystem.PickTopmost(snapshot, world, place)
                : RenderSystem.PickTopmost(snapshot, world);

            return picked.HasValue && engine.EntityManager.TryGetEntity(picked.Value, out var entity)
                ? entity.Capture()
                : null;
        }

        private void OnDataContextChanged(object? sender, EventArgs e)
        {
            if (_vm != null)
            {
                _vm.SceneSelected -= OnSceneSelected;
                _vm.ScenesReloading -= OnScenesReloading;
                _vm.PreviewLevelRequested -= OnPreviewLevelRequested;
                _vm.PropertyChanged -= VmOnPropertyChanged;
                _vm.Level.HighlightsChanged -= QueueInvalidate;
                _vm.Level.PropertyChanged -= LevelOnPropertyChanged;
            }

            DisposeEngine();

            _vm = DataContext as LevelEditorViewModel;

            if (_vm != null)
            {
                _vm.SceneSelected += OnSceneSelected;
                _vm.ScenesReloading += OnScenesReloading;
                _vm.PreviewLevelRequested += OnPreviewLevelRequested;
                _vm.PropertyChanged += VmOnPropertyChanged;
                _vm.Level.HighlightsChanged += QueueInvalidate;
                _vm.Level.PropertyChanged += LevelOnPropertyChanged;
                if (_isOnScreen)
                    _vm.OnCanvasOpened();
            }
        }

        // Building lets go of the game's code. A level holds none of it and stays on show.
        private void OnScenesReloading()
        {
            if (_vm?.IsShowingLevel != true)
                DisposeEngine();
        }

        private void LevelOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LevelDocumentViewModel.SelectedLevelEntity))
                QueueInvalidate();
        }

        private void DisposeEngine()
        {
            var engine = _gameEngine;
            _gameEngine = null;
            _started = false;
            _hasRunGame = false;

            if (engine == null)
                return;

            engine.InvalidateAction = null;
            engine.FaultAction = null;
            engine.Stop();
            engine.Dispose();
        }

        private void VmOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_gameEngine == null || _vm == null) return;
            if (e.PropertyName == nameof(LevelEditorViewModel.IsEngineRunning))
            {
                _gameEngine.SetRunning(_vm.IsEngineRunning);
            }
            else if (e.PropertyName is nameof(LevelEditorViewModel.ShowsBoxes))
            {
                _gameEngine.RenderOptions.DrawBoundingBoxes = _vm.ShowsBoxes;
                QueueInvalidate();
            }
        }

        // The authored level, previewed through the same engine as a compiled scene. ChangeScene
        // is the engine-thread handoff, so an edit made on the UI thread never touches live
        // entities directly.
        private Magic.LevelDocumentScene? _wantedPreview;

        private async void OnPreviewLevelRequested(Magic.LevelDocumentScene scene)
        {
            // The picture there is stays until the next one can be drawn in one go.
            _wantedPreview = scene;
            if (!scene.IsPrepared)
                await Task.Run(scene.Prepare);

            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (_wantedPreview != scene || _vm?.IsShowingLevel != true)
                    return;

                // An engine that has run the game may hold on to its code, and the next build has
                // to be able to put that away.
                if (_hasRunGame)
                    DisposeEngine();

                var engine = EnsurePreviewEngine();
                if (engine == null)
                    return;

                engine.ChangeScene(scene);
                InvalidateVisual();

                if (!_started)
                {
                    _started = true;
                    await engine.Start();
                }
            });
        }

        private Engine? EnsurePreviewEngine()
        {
            if (_gameEngine != null)
                return _gameEngine;

            // What is asked for while nobody can see it is shown when the canvas opens.
            if (!_isOnScreen)
                return null;

            var projectPath = _vm?.AssetEditorViewModel?.ProjectEditor?.ProjectFolderPath;
            if (string.IsNullOrWhiteSpace(projectPath))
                return null;

            var assetSource = CreateProjectAssetSource(projectPath);

            _gameEngine = OperatingSystem.IsAndroid() || OperatingSystem.IsBrowser()
                ? new Engine(QueueInvalidate, audioEnabled: false, assetSource)
                : new Engine(QueueInvalidate, assetSource: assetSource);

            _gameEngine.FaultAction = ReportFault;
            _gameEngine.RenderOptions.DrawBoundingBoxes = _vm!.ShowsBoxes;
            _gameEngine.RenderOptions.DrawFps = false;
            _gameEngine.TargetFrameRate = 120;
            _gameEngine.SetRunning(_vm!.IsEngineRunning);
            _gameEngine.SizeChanged((int)Bounds.Width, (int)Bounds.Height);

            return _gameEngine;
        }

        private async void OnSceneSelected(Type sceneType)
        {
            if (_vm == null) return;
            if (string.IsNullOrWhiteSpace(_vm.AssetEditorViewModel.ProjectEditor.ProjectFolderPath))
                return;

            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var engine = EnsurePreviewEngine();
                if (engine == null)
                    return;

                var sceneInstance = (Scene)Activator.CreateInstance(sceneType)!;
                _hasRunGame = true;
                engine.ChangeScene(sceneInstance);
                InvalidateVisual();
                Focus();
                if (!_started)
                {
                    _started = true;
                    await engine.Start();
                }
            });
        }

        // Raised on the engine thread as the fault is recorded. The preview keeps its last
        // frame and stops simulating, so selecting another scene replaces it.
        private void ReportFault(EngineFault fault)
        {
            var viewModel = _vm;
            if (viewModel == null)
                return;

            Dispatcher.UIThread.Post(() => viewModel.ReportFault(fault.ToString()));
        }

        private void QueueInvalidate()
        {
            if (Interlocked.Exchange(ref _invalidationsPending, 1) == 0)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _invalidationsPending = 0;
                    InvalidateVisual();
                }, DispatcherPriority.Render);
            }
        }

        internal static IAssetSource CreateProjectAssetSource(string projectCsprojPath)
        {
            var projectDir = Path.GetDirectoryName(projectCsprojPath)!;

            return new FileAssetSource(projectDir) { ConfinedToBase = true };
        }

        private void OnSizeChanged(object? sender, EventArgs args)
        {
            _gameEngine?.SizeChanged((int)Bounds.Width, (int)Bounds.Height);
        }

        public override void Render(DrawingContext context)
        {
            var level = _vm is { IsShowingLevel: true } ? _vm : null;
            context.Custom(new CustomDrawOp(this, new Rect(0, 0, Bounds.Width, Bounds.Height), _gameEngine,
                level, level?.Level.HighlightedIds ?? [], level?.Level.SelectedLevelEntity?.DocumentId));
        }

        class CustomDrawOp : ICustomDrawOperation
        {
            public Rect Bounds { get; set; }
            private readonly Engine? _engine;
            private readonly LevelEditorViewModel? _level;
            private readonly IReadOnlyList<Guid> _highlighted;
            private readonly Guid? _selected;
            private readonly EngineView _view;

            public CustomDrawOp(EngineView view, Rect bounds, Engine? engine, LevelEditorViewModel? level,
                IReadOnlyList<Guid> highlighted, Guid? selected)
            {
                _view = view;
                _selected = selected;
                Bounds = bounds;
                _engine = engine;
                _level = level;
                _highlighted = highlighted;
            }

            public void Dispose() { }
            public bool Equals(ICustomDrawOperation? other) => false;
            public bool HitTest(Point p) => Bounds.Contains(p);

            public void Render(ImmediateDrawingContext context)
            {
                if (_engine == null || _engine.IsDisposed) return;
                var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (leaseFeature == null) return;

                var renderSystem = _engine.Systems.TryGet<RenderSystem>();
                if (renderSystem == null) return;

                using var lease = leaseFeature.Lease();
                var canvas = lease.SkCanvas;

                var snapshot = _engine.GetRenderSnapshot();
                // Until there is a scene to draw, what is behind the canvas is better than white.
                if (!ReferenceEquals(snapshot, RenderSnapshot.Empty))
                {
                    renderSystem.DrawEntitiesToCanvas(canvas, snapshot,
                        new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height));
                    CoverSides(canvas, renderSystem);
                    DrawHighlights(canvas, renderSystem, snapshot);
                    Interlocked.Increment(ref _view._drawn);
                }

                _engine.ReleaseRenderSnapshot();

                // Resume updates after first visible frame of a new scene
                _engine.NotifyFirstPresent();
            }

            // What lies beside the game's own picture belongs to the editor, and looks like it.
            private void CoverSides(SKCanvas canvas, RenderSystem renderSystem)
            {
                var viewport = renderSystem.ViewportFor(new Vec2(Bounds.Width, Bounds.Height));
                var (width, height) = ((float)Bounds.Width, (float)Bounds.Height);
                var picture = SKRect.Create((float)viewport.OffsetX, (float)viewport.OffsetY,
                    (float)(renderSystem.options.VirtualWidth * viewport.ScaleX), (float)(renderSystem.options.VirtualHeight * viewport.ScaleY));
                using var ground = new SKPaint { Color = new SKColor(0x14, 0x16, 0x1B) };
                canvas.DrawRect(new SKRect(0, 0, picture.Left, height), ground);
                canvas.DrawRect(new SKRect(picture.Right, 0, width, height), ground);
                canvas.DrawRect(new SKRect(0, 0, width, picture.Top), ground);
                canvas.DrawRect(new SKRect(0, picture.Bottom, width, height), ground);
            }

            // Drawn over the finished frame, through the same viewport and camera, so the scene
            // itself never contains anything the game would not.
            private void DrawHighlights(SKCanvas canvas, RenderSystem renderSystem, RenderSnapshot snapshot)
            {
                if (_level == null)
                    return;

                var options = renderSystem.options;
                var viewport = renderSystem.ViewportFor(new Vec2(Bounds.Width, Bounds.Height));
                using var line = new SKPaint { Color = new SKColor(0xC9, 0x8A, 0x2B), Style = SKPaintStyle.Stroke, IsAntialias = true };
                using var glow = new SKPaint { Color = new SKColor(0xC9, 0x8A, 0x2B, 0x60) };

                canvas.Save();
                canvas.Translate((float)viewport.OffsetX, (float)viewport.OffsetY);
                canvas.Scale((float)viewport.ScaleX, (float)viewport.ScaleY);
                canvas.Save();
                if (snapshot.ActiveCamera is { } camera)
                {
                    canvas.Translate(options.VirtualWidth / 2, options.VirtualHeight / 2);
                    canvas.Scale(camera.Zoom);
                    canvas.Translate(-(float)camera.Position.X, -(float)camera.Position.Y);
                }

                line.StrokeWidth = 3 / (float)viewport.ScaleX;
                using var chosen = new SKPaint { Color = new SKColor(0x7F, 0xB2, 0xFF), Style = SKPaintStyle.Stroke, IsAntialias = true, StrokeWidth = 2 / (float)viewport.ScaleX };
                Mark(onScreen: false);
                canvas.Restore();
                Mark(onScreen: true);
                canvas.Restore();

                void Mark(bool onScreen)
                {
                    foreach (var entry in snapshot.Entries)
                    {
                        if (entry.Transform.OnScreen != onScreen || _level.DocumentIdOf(entry.EntityId) is not { } id)
                            continue;

                        if (id == _selected)
                        {
                            var around = RenderSystem.VisualBounds(entry);
                            around.Inflate(chosen.StrokeWidth, chosen.StrokeWidth);
                            canvas.DrawRect(around, chosen);
                        }

                        if (_highlighted.Count == 0 || !_highlighted.Contains(id))
                            continue;

                        var bounds = RenderSystem.VisualBounds(entry);
                        bounds.Inflate(4, 4);
                        canvas.DrawRoundRect(bounds, 4, 4, glow);
                        canvas.DrawRoundRect(bounds, 4, 4, line);
                    }
                }
            }
        }
    }
}
