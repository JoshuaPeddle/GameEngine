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
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;

namespace GameEngine.Editor.Controls
{
    public class EngineView : Control
    {
        private Engine? _gameEngine;
        private bool _started;
        private bool _isOnScreen;
        private LevelEditorViewModel? _vm;

        /// <summary>There is an engine behind the picture, and it was started.</summary>
        public bool IsRunningAScene => _gameEngine is { IsDisposed: false } && _started;

        // Coalesce pending invalidations
        private int _invalidationsPending = 0;

        public EngineView()
        {
            SizeChanged += OnSizeChanged;
            DataContextChanged += OnDataContextChanged;
            PointerPressed += OnPointerPressed;
        }

        // The preview engine is owned by this view, so leaving the tree ends it. Coming back
        // builds a fresh one.
        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _isOnScreen = true;
            if (_gameEngine == null)
                _vm?.OnCanvasOpened();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _isOnScreen = false;
            DisposeEngine();
            _vm?.OnCanvasClosed();
            base.OnDetachedFromVisualTree(e);
        }

        // A plain click selects what is under it; holding Shift places a new authored entity
        // there. Both go through the document, never through the live entities.
        private void OnPointerPressed(object? sender, global::Avalonia.Input.PointerPressedEventArgs e)
        {
            var position = e.GetPosition(this);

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
                    viewModel.Level.PlaceEntity(NextEntityTag(viewModel), world));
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

            var picked = RenderSystem.PickTopmost(snapshot, world);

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
                if (_isOnScreen)
                    _vm.OnCanvasOpened();
            }
        }

        private void OnScenesReloading() => DisposeEngine();

        private void DisposeEngine()
        {
            var engine = _gameEngine;
            _gameEngine = null;
            _started = false;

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
            else if (e.PropertyName == nameof(LevelEditorViewModel.Showing))
            {
                // A level that stands still has no frame rate worth telling.
                _gameEngine.RenderOptions.DrawFps = _vm.IsShowingGame;
            }
        }

        // The authored level, previewed through the same engine as a compiled scene. ChangeScene
        // is the engine-thread handoff, so an edit made on the UI thread never touches live
        // entities directly.
        private async void OnPreviewLevelRequested(Magic.LevelDocumentScene scene)
        {
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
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
            _gameEngine.RenderOptions.DrawBoundingBoxes = true;
            _gameEngine.RenderOptions.DrawFps = _vm!.IsShowingGame;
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
                engine.ChangeScene(sceneInstance);
                InvalidateVisual();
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
            var highlighted = _vm?.Level.HighlightedIds ?? [];
            context.Custom(new CustomDrawOp(new Rect(0, 0, Bounds.Width, Bounds.Height), _gameEngine,
                highlighted.Count == 0 ? null : _vm, highlighted));
        }

        class CustomDrawOp : ICustomDrawOperation
        {
            public Rect Bounds { get; set; }
            private readonly Engine? _engine;
            private readonly LevelEditorViewModel? _level;
            private readonly System.Collections.Generic.IReadOnlyList<Guid> _highlighted;

            public CustomDrawOp(Rect bounds, Engine? engine, LevelEditorViewModel? level,
                System.Collections.Generic.IReadOnlyList<Guid> highlighted)
            {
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
                renderSystem.DrawEntitiesToCanvas(canvas, snapshot,
                    new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height));
                DrawHighlights(canvas, renderSystem, snapshot);
                _engine.ReleaseRenderSnapshot();

                // Resume updates after first visible frame of a new scene
                _engine.NotifyFirstPresent();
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
                if (snapshot.ActiveCamera is { } camera)
                {
                    canvas.Translate(options.VirtualWidth / 2, options.VirtualHeight / 2);
                    canvas.Scale(camera.Zoom);
                    canvas.Translate(-(float)camera.Position.X, -(float)camera.Position.Y);
                }

                line.StrokeWidth = 3 / (float)viewport.ScaleX;
                foreach (var entry in snapshot.Entries)
                {
                    if (_level.DocumentIdOf(entry.EntityId) is not { } id || !System.Linq.Enumerable.Contains(_highlighted, id))
                        continue;

                    var bounds = RenderSystem.VisualBounds(entry);
                    bounds.Inflate(4, 4);
                    canvas.DrawRoundRect(bounds, 4, 4, glow);
                    canvas.DrawRoundRect(bounds, 4, 4, line);
                }

                canvas.Restore();
            }
        }
    }
}
