using GameEngine.Core.Components;
using SkiaSharp;
using System.Diagnostics;
using GameEngine.Core.Effects;

namespace GameEngine.Core.Systems
{
    public class RenderSystem : ISystem, IDisposable
    {
        public readonly RenderOptions options;

        private double[] _fpsSamples = [];
        private int _fpsSampleIndex;
        private int _fpsSampleCount;
        private double _fpsSampleSum;
        private double _fps;
        private float effectTime;
        private CameraEffectState cameraEffect = new(default, 1);
        public void AdvanceEffects(double seconds, CameraEffectState state)
        {
            lock (_drawLock) { effectTime += (float)seconds; cameraEffect = state; }
        }

        public RenderSystem(RenderOptions options)
        {
            this.options = options;
            drawBright = DrawBrightBatches;
        }

        public double Fps => _fps;
        public RenderEffects? SetEffects(RenderEffects? effects)
        {
            lock (_drawLock)
            {
                var previous = options.Effects;
                options.Effects = effects;
                return previous;
            }
        }

        public void Update(EntityManager entityManager, double deltaSeconds)
        {
            if (deltaSeconds <= 0)
                return;

            if (options.DrawFps)
            {
                double currentFps = 1.0 / deltaSeconds;

                if (options.FpsSmoothingSamples <= 1)
                {
                    _fps = currentFps;
                    return;
                }

                // Lazily allocate or resize if the option changed
                if (_fpsSamples.Length != options.FpsSmoothingSamples)
                {
                    _fpsSamples = new double[options.FpsSmoothingSamples];
                    _fpsSampleIndex = 0;
                    _fpsSampleCount = 0;
                    _fpsSampleSum = 0;
                }

                _fpsSampleSum -= _fpsSamples[_fpsSampleIndex];
                _fpsSamples[_fpsSampleIndex] = currentFps;
                _fpsSampleSum += currentFps;

                _fpsSampleIndex = (_fpsSampleIndex + 1) % _fpsSamples.Length;
                if (_fpsSampleCount < _fpsSamples.Length)
                    _fpsSampleCount++;

                _fps = _fpsSampleSum / _fpsSampleCount;
            }
        }

        /// <summary>
        /// Thread-safe overload: renders from an immutable <see cref="RenderSnapshot"/>
        /// that was built on the engine thread. No EntityManager access occurs.
        /// The scene fills the whole canvas.
        /// </summary>
        public void DrawEntitiesToCanvas(SKCanvas canvas, RenderSnapshot snapshot) => Draw(canvas, snapshot, null);

        /// <summary>
        /// Renders into <paramref name="viewport"/>, the host control's full bounds in the
        /// canvas's local coordinates. Layout, resolution capping and post-processing are
        /// derived from those bounds and the canvas transform; the canvas clip, such as a
        /// compositor's damage rectangle, only limits which pixels are written.
        /// </summary>
        public void DrawEntitiesToCanvas(SKCanvas canvas, RenderSnapshot snapshot, SKRect viewport)
        {
            if (!float.IsFinite(viewport.Left) || !float.IsFinite(viewport.Top) || !float.IsFinite(viewport.Right) || !float.IsFinite(viewport.Bottom))
                throw new ArgumentOutOfRangeException(nameof(viewport));
            if (viewport.Width <= 0 || viewport.Height <= 0) return;
            Draw(canvas, snapshot, viewport);
        }

        private void Draw(SKCanvas canvas, RenderSnapshot snapshot, SKRect? viewport)
        {
            lock (_drawLock)
            {
                if (_disposed) return;
                var handler = options.DrawStats;
                if (handler is null)
                {
                    DrawFrame(canvas, snapshot, viewport, null, null);
                    return;
                }

                // A reentrant draw must preserve the outer callback's borrowed span.
                var stats = availableStats ?? new RenderStatsCollector();
                availableStats = stats.Next;
                try
                {
                    stats.Reset(options.Effects?.Layers.Length ?? 0);
                    DrawFrame(canvas, snapshot, viewport, stats, handler);
                }
                finally
                {
                    stats.Next = availableStats;
                    availableStats = stats;
                }
            }
        }

        private RenderStatsCollector? availableStats;

        private void DrawFrame(SKCanvas canvas, RenderSnapshot snapshot, SKRect? viewport,
            RenderStatsCollector? stats, RenderStatsHandler? handler)
        {
            long statsBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
            var measured = options.DrawMeasured;
            long began = measured is null ? 0 : Stopwatch.GetTimestamp();
            int saved = canvas.Save();
            try
            {
                var bounds = viewport ?? FullCanvas(canvas);
                if (viewport is not null) canvas.ClipRect(bounds);
                var device = DeviceSize(canvas, bounds);
                if (options.Effects?.PostProcess is { } postProcess)
                {
                    long compositeBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
                    int width = device.Width, height = device.Height;
                    if (postSurface is null || postSurface.Canvas.DeviceClipBounds.Width != width || postSurface.Canvas.DeviceClipBounds.Height != height || postSurface.Context?.Handle != canvas.Context?.Handle)
                    {
                        postSurface?.Dispose();
                        postSurface = canvas.Context is { } context ? SKSurface.Create(context, true, new SKImageInfo(width, height)) : SKSurface.Create(new SKImageInfo(width, height));
                        if (stats is not null && postSurface is not null) stats.SurfacesCreated++;
                    }
                    if (stats is not null) stats.CompositeTicks += Stopwatch.GetTimestamp() - compositeBegan;
                    DrawResolutionLimited(postSurface!.Canvas, snapshot, new SKRect(0, 0, width, height), device, stats);
                    compositeBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
                    DrawPostProcess(canvas, snapshot, bounds, postSurface, postProcess, width, height);
                    if (stats is not null) stats.CompositeTicks += Stopwatch.GetTimestamp() - compositeBegan;
                }
                else DrawResolutionLimited(canvas, snapshot, bounds, device, stats);
            }
            finally
            {
                canvas.RestoreToCount(saved);
                long statsEnded = stats is null ? 0 : Stopwatch.GetTimestamp();
                measured?.Invoke(new(Stopwatch.GetElapsedTime(began).TotalSeconds, canvas.Context is not null));
                if (stats is not null) stats.Report(handler!, statsEnded - statsBegan, canvas.Context is not null);
            }
        }

        private void DrawPostProcess(SKCanvas canvas, RenderSnapshot snapshot, SKRect bounds, SKSurface surface,
            RuntimeShader postProcess, int width, int height)
        {
            using var image = surface.Snapshot();
            using var content = image.ToShader();
            using var shader = postProcess.Create(new EffectFrame(effectTime, new SKSize(width, height), snapshot.ActiveCamera is { } cam ? new SKPoint((float)cam.Position.X, (float)cam.Position.Y) : default), content);
            canvas.Translate(bounds.Left, bounds.Top);
            canvas.Scale(bounds.Width / width, bounds.Height / height);
            if (shader is null) canvas.DrawImage(image, 0, 0, _animationSampling);
            else
            {
                using var paint = new SKPaint { Shader = shader };
                canvas.DrawRect(0, 0, width, height, paint);
            }
        }

        // Without explicit bounds the scene fills the canvas as it stands, which is the whole
        // target for a host that does not clip.
        private static SKRect FullCanvas(SKCanvas canvas)
        {
            var device = canvas.DeviceClipBounds;
            var rect = new SKRect(device.Left, device.Top, device.Right, device.Bottom);
            return canvas.TotalMatrix.TryInvert(out var inverse) ? inverse.MapRect(rect) : canvas.LocalClipBounds;
        }

        private static SKSizeI DeviceSize(SKCanvas canvas, SKRect bounds)
        {
            var mapped = canvas.TotalMatrix.MapRect(bounds);
            return new SKSizeI(Math.Max(1, (int)Math.Round(mapped.Width)), Math.Max(1, (int)Math.Round(mapped.Height)));
        }

        private SKSurface? sceneSurface;
        private void DrawResolutionLimited(SKCanvas canvas, RenderSnapshot snapshot, SKRect bounds, SKSizeI device,
            RenderStatsCollector? stats)
        {
            int cap = options.MaxRenderWidth;
            if (cap == 0 || device.Width <= cap)
            {
                if (stats is not null)
                {
                    stats.SceneWidth = device.Width;
                    stats.SceneHeight = device.Height;
                }
                DrawSnapshot(canvas, snapshot, bounds, stats);
                return;
            }
            long compositeBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
            int height = Math.Max(1, (int)Math.Round((double)device.Height * cap / device.Width));
            if (sceneSurface is null || sceneSurface.Canvas.DeviceClipBounds.Width != cap || sceneSurface.Canvas.DeviceClipBounds.Height != height || sceneSurface.Context?.Handle != canvas.Context?.Handle)
            {
                sceneSurface?.Dispose();
                var info = new SKImageInfo(cap, height);
                sceneSurface = (canvas.Context is { } context ? SKSurface.Create(context, true, info) : SKSurface.Create(info))
                    ?? throw new InvalidOperationException("Cannot allocate scene surface.");
                if (stats is not null) stats.SurfacesCreated++;
            }
            if (stats is not null)
            {
                stats.SceneWidth = cap;
                stats.SceneHeight = height;
                stats.CompositeTicks += Stopwatch.GetTimestamp() - compositeBegan;
            }
            DrawSnapshot(sceneSurface.Canvas, snapshot, new SKRect(0, 0, cap, height), stats);
            compositeBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
            using (var image = sceneSurface.Snapshot()) canvas.DrawImage(image, bounds, _animationSampling);
            if (stats is not null) stats.CompositeTicks += Stopwatch.GetTimestamp() - compositeBegan;
        }

        private readonly Action<SKCanvas> drawBright;
        private RenderSnapshot drawingSnapshot = RenderSnapshot.Empty;
        private void DrawBrightBatches(SKCanvas canvas)
        {
            int saved = canvas.Save();
            try
            {
                if (drawingSnapshot.ActiveCamera is { } camera)
                {
                    canvas.Translate(options.VirtualWidth / 2, options.VirtualHeight / 2);
                    canvas.Scale(camera.Zoom);
                    canvas.Translate(-(float)camera.Position.X, -(float)camera.Position.Y);
                }
                foreach (var batch in drawingSnapshot.AtlasBatches)
                    if (batch.Blend == SpriteBlend.Additive) DrawAtlasBatch(canvas, batch);
            }
            finally { canvas.RestoreToCount(saved); }
        }
        private void DrawSnapshot(SKCanvas canvas, RenderSnapshot snapshot, SKRect bounds, RenderStatsCollector? stats)
        {
            int saved = canvas.Save();
            try
            {
                var viewport = ViewportFor(new Vec2(bounds.Width, bounds.Height));

                // A window of another shape than the game leaves bars beside it. They take the game's
                // background color, or are black around the white a game without one is drawn on.
                var background = options.Effects?.Background?.Fallback;
                bool hasBars = viewport.OffsetX > 0.5 || viewport.OffsetY > 0.5;
                canvas.Clear(background ?? (hasBars ? SKColors.Black : SKColors.White));
                canvas.Translate(bounds.Left, bounds.Top);

                canvas.Save();
                canvas.Translate((float)viewport.OffsetX, (float)viewport.OffsetY);
                canvas.Scale((float)viewport.ScaleX, (float)viewport.ScaleY);
                canvas.ClipRect(new SKRect(0, 0, options.VirtualWidth, options.VirtualHeight));
                if (background is null && hasBars)
                    canvas.DrawColor(SKColors.White);
                var effectFrame = new EffectFrame(effectTime, new SKSize(options.VirtualWidth, options.VirtualHeight), snapshot.ActiveCamera is { } active ? new SKPoint((float)active.Position.X, (float)active.Position.Y) : default);
                if (options.Effects is { } backgroundEffects)
                {
                    long backgroundBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
                    backgroundEffects.DrawBackground(canvas, effectFrame, stats);
                    if (stats is not null) stats.BackgroundTicks = Stopwatch.GetTimestamp() - backgroundBegan;
                }
                canvas.Translate(options.VirtualWidth / 2 + cameraEffect.Offset.X, options.VirtualHeight / 2 + cameraEffect.Offset.Y);
                canvas.Scale(cameraEffect.Zoom);
                canvas.Translate(-options.VirtualWidth / 2, -options.VirtualHeight / 2);

                canvas.Save();
                var activeCamera = snapshot.ActiveCamera;
                if (activeCamera is { } camera)
                {
                    canvas.Translate(options.VirtualWidth / 2, options.VirtualHeight / 2);
                    canvas.Scale(camera.Zoom, camera.Zoom);
                    canvas.Translate(-((float)camera.Position.X), -((float)camera.Position.Y));
                }
                long entitiesBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
                DrawSnapshotEntries(canvas, snapshot, activeCamera, stats);
                if (stats is not null) stats.EntitiesTicks = Stopwatch.GetTimestamp() - entitiesBegan;

                canvas.Restore();
                drawingSnapshot = snapshot;
                var layerEffects = options.Effects;
                if (stats is not null) stats.SetLayerCount(layerEffects?.Layers.Length ?? 0);
                layerEffects?.DrawLayers(canvas, effectFrame, drawBright, stats);
                drawingSnapshot = RenderSnapshot.Empty;
                canvas.Restore();

                if (options.DrawFps)
                {
                    DrawFpsCounter(canvas, _fps);
                }
            }
            finally
            {
                canvas.RestoreToCount(saved);
                drawingSnapshot = RenderSnapshot.Empty;
                foreach (var image in _frameImages.Values) image.Dispose();
                _frameImages.Clear();
            }
        }

        /// <summary>
        /// Legacy overload that reads directly from EntityManager.
        /// ⚠️ Not thread-safe — only safe when the caller and the engine share a thread.
        /// Every runner has moved to the <see cref="RenderSnapshot"/> overload above;
        /// the only remaining caller is Runner.Avalonia.Old's SkiaCanvasControl.
        /// </summary>
        // ── Snapshot-based rendering ────────────────────────────────────────

        private void DrawSnapshotEntries(SKCanvas canvas, RenderSnapshot snapshot,
            RenderSnapshot.CameraData? camera, RenderStatsCollector? stats)
        {
            ReadOnlySpan<RenderSnapshot.Entry> entries = snapshot.Entries;

            // Optional visibility culling when a camera is active
            bool cull = false;
            SKRect cameraBounds = default;
            if (camera is { } cam)
            {
                cull = true;
                float halfViewW = options.VirtualWidth / cam.Zoom / 2;
                float halfViewH = options.VirtualHeight / cam.Zoom / 2;

                // The camera position is the centre of the view, so the box extends half a
                // view height above it as well as below.
                cameraBounds = new SKRect(
                    (float)cam.Position.X - halfViewW,
                    (float)cam.Position.Y - halfViewH,
                    (float)cam.Position.X + halfViewW,
                    (float)cam.Position.Y + halfViewH);
                cameraBounds.Inflate(100, 100);
            }

            int batchIndex = 0;
            var batches = snapshot.AtlasBatches;
            for (int i = 0; i < entries.Length; i++)
            {
                ref readonly var entry = ref entries[i];
                while (batchIndex < batches.Length && batches[batchIndex].Layer < entry.Layer)
                    DrawAtlasBatch(canvas, batches[batchIndex++], stats);

                // Visibility culling, against everything the entry draws rather than against
                // its origin: a scaled or rotated sprite whose origin has left the view is
                // still on screen.
                if (cull && !cameraBounds.IntersectsWith(VisualBounds(entry)))
                    continue;

                bool drawn = false;
                // Draw animation
                if (options.DrawAnimations && entry.Animation is { ShouldDraw: true } anim)
                {
                    drawn = DrawSnapshotAnimation(canvas, entry, anim);
                    if (stats is not null && drawn) stats.AnimationDraws++;
                }

                // Draw text
                if (entry.Text is { ShouldDraw: true } text)
                {
                    _textFont.Size = text.Size;
                    canvas.DrawText(text.Text,
                        (float)entry.Transform.Position.X,
                        (float)entry.Transform.Position.Y,
                        text.TextAlign,
                        _textFont,
                        text.Paint);
                    if (stats is not null) stats.TextDraws++;
                    drawn = true;
                }

                // Draw bounding box (debug)
                if (options.DrawBoundingBoxes && entry.BoundingBox is { } bbox)
                {
                    var rect = new SKRect(
                        (float)entry.Transform.Position.X,
                        (float)entry.Transform.Position.Y,
                        (float)entry.Transform.Position.X + (float)bbox.Width,
                        (float)entry.Transform.Position.Y + (float)bbox.Height);
                    canvas.DrawRect(rect, _boundingBoxPaint);
                    drawn = true;
                }

                // Draw entity center (debug)
                if (options.DrawEntityCenters)
                {
                    var center = FindEntryCenter(entry);
                    canvas.DrawPoint((float)center.X, (float)center.Y, _debugPointPaint);
                    drawn = true;
                }
                if (stats is not null && drawn) stats.EntriesDrawn++;
            }
            while (batchIndex < batches.Length) DrawAtlasBatch(canvas, batches[batchIndex++], stats);
        }

        private void DrawAtlasBatch(SKCanvas canvas, RenderSnapshot.AtlasBatch batch, RenderStatsCollector? stats = null)
        {
            if (!options.DrawAnimations || batch.Count == 0 || batch.Texture.Handle == IntPtr.Zero) return;
            canvas.DrawAtlas(batch.Texture, batch.Sources, batch.Matrices, batch.Tints,
                SKBlendMode.Modulate, _animationSampling,
                batch.Blend == SpriteBlend.Additive ? _additivePaint : _animationPaint);
            if (stats is not null)
            {
                stats.AtlasBatches++;
                stats.AtlasSprites += batch.Count;
            }
        }

        private static readonly SKPaint _additivePaint = new() { BlendMode = SKBlendMode.Plus };

        private bool DrawSnapshotAnimation(SKCanvas canvas,
            in RenderSnapshot.Entry entry, in RenderSnapshot.AnimationData anim)
        {
            float frameWidth = anim.SourceRect.Width;
            float frameHeight = anim.SourceRect.Height;

            var scale = entry.Transform.Scale;
            if (scale.X == 0 || scale.Y == 0)
                return false;

            // A game can keep an animation after its assets were released. Skia does not check for
            // that and takes the process down, so the sprite is left out instead.
            if (anim.Texture.Handle == IntPtr.Zero)
                return false;

            Vec2 center = FindEntryCenter(entry);

            canvas.Save();
            canvas.Translate((float)center.X, (float)center.Y);
            canvas.RotateDegrees((float)entry.Transform.Rotation);
            canvas.Scale((float)scale.X, (float)scale.Y);

            SKRect destRect = new SKRect(
                -(frameWidth / 2),
                -(frameHeight / 2),
                (frameWidth / 2),
                (frameHeight / 2));

            var images = anim.Texture.IsImmutable ? _immutableImages : _frameImages;
            if (!images.TryGetValue(anim.Texture, out var image))
            {
                image = SKImage.FromBitmap(anim.Texture);
                images.Add(anim.Texture, image);
            }
            canvas.DrawImage(image, anim.SourceRect, destRect, _animationSampling, _animationPaint);
            canvas.Restore();
            return true;
        }

        private static Vec2 FindEntryCenter(in RenderSnapshot.Entry entry) =>
            SpriteGeometry.Center(entry.Transform.Position, BoxSizeOf(entry));

        private static Vec2? BoxSizeOf(in RenderSnapshot.Entry entry) =>
            entry.BoundingBox is { } box ? new Vec2(box.Width, box.Height) : null;

        // Everything the entry can put on the canvas, as one conservative world-space box.
        public static SKRect VisualBounds(in RenderSnapshot.Entry entry)
        {
            var position = entry.Transform.Position;
            var boxSize = BoxSizeOf(entry);
            SKRect? bounds = null;

            if (boxSize is { } size)
                bounds = SpriteGeometry.BoxBounds(position, size);

            if (entry.Animation is { ShouldDraw: true } animation)
            {
                bounds = SpriteGeometry.Union(bounds, SpriteGeometry.SpriteBounds(
                    SpriteGeometry.Center(position, boxSize),
                    new Vec2(animation.SourceRect.Width, animation.SourceRect.Height),
                    entry.Transform.Scale,
                    entry.Transform.Rotation));
            }

            if (entry.Text is { ShouldDraw: true } text)
            {
                // Text is drawn without measuring it, so the extent is bounded by the widest a
                // string of that length can be rather than by its actual advance.
                float halfWidth = text.Size * Math.Max(text.Text.Length, 1);
                bounds = SpriteGeometry.Union(bounds, new SKRect(
                    (float)position.X - halfWidth,
                    (float)position.Y - text.Size,
                    (float)position.X + halfWidth,
                    (float)position.Y + text.Size));
            }

            return bounds ?? new SKRect(
                (float)position.X, (float)position.Y, (float)position.X, (float)position.Y);
        }

        // The inverse of the camera transform applied in DrawEntitiesToCanvas, so a host that
        // converts a click to world coordinates cannot drift from where the frame was drawn.
        public bool TryScreenToWorld(
            Vec2 screenPoint, Vec2 realResolution, RenderSnapshot.CameraData? camera, out Vec2 worldPoint)
        {
            worldPoint = default;

            if (!ViewportFor(realResolution).TryToVirtual(screenPoint, out var virtualPoint))
                return false;

            virtualPoint = new Vec2((virtualPoint.X - options.VirtualWidth / 2 - cameraEffect.Offset.X) / cameraEffect.Zoom + options.VirtualWidth / 2,
                (virtualPoint.Y - options.VirtualHeight / 2 - cameraEffect.Offset.Y) / cameraEffect.Zoom + options.VirtualHeight / 2);

            if (camera is not { } active || active.Zoom == 0)
            {
                worldPoint = virtualPoint;
                return true;
            }

            worldPoint = new Vec2(
                (virtualPoint.X - options.VirtualWidth / 2) / active.Zoom + active.Position.X,
                (virtualPoint.Y - options.VirtualHeight / 2) / active.Zoom + active.Position.Y);
            return true;
        }

        // Entries are already in draw order, so the last one the point falls inside is the one
        // on top.
        public static int? PickTopmost(RenderSnapshot snapshot, Vec2 worldPoint)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            var entries = snapshot.Entries;
            for (int i = entries.Length - 1; i >= 0; i--)
            {
                if (Contains(entries[i], worldPoint))
                    return entries[i].EntityId;
            }

            return null;
        }

        private static bool Contains(in RenderSnapshot.Entry entry, Vec2 worldPoint)
        {
            var position = entry.Transform.Position;
            var boxSize = BoxSizeOf(entry);

            if (entry.Animation is { ShouldDraw: true } animation
                && SpriteGeometry.SpriteContains(
                    worldPoint,
                    SpriteGeometry.Center(position, boxSize),
                    new Vec2(animation.SourceRect.Width, animation.SourceRect.Height),
                    entry.Transform.Scale,
                    entry.Transform.Rotation))
                return true;

            return boxSize is { } size && SpriteGeometry.BoxContains(worldPoint, position, size);
        }

        private static void DrawFpsCounter(SKCanvas canvas, double fps)
        {
            string fpsText = $"FPS: {fps:0.0}";
            float margin = 10;
            // It may stand on a black bar.
            canvas.DrawText(fpsText, margin, margin + _fpsFont.Size, SKTextAlign.Left, _fpsFont, _fpsEdgePaint);
            canvas.DrawText(
                fpsText,
                margin,
                margin + _fpsFont.Size,
                SKTextAlign.Left,
                _fpsFont,
                _fpsPaint);

        }

        public ViewportTransform ViewportFor(Vec2 realResolution) =>
            ViewportTransform.Create(
                realResolution,
                new Vec2(options.VirtualWidth, options.VirtualHeight),
                options.ScalingStrategy);

        public void SetVirtualDimensions(float width, float height)
        {
            options.VirtualWidth = width;
            options.VirtualHeight = height;
        }

        internal void DisposeBetweenDraws(List<Assets> unused)
        {
            lock (_drawLock)
            {
                foreach (var assets in unused)
                    assets.Dispose();
            }
        }

        public void Dispose()
        {
            lock (_drawLock)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (var image in _immutableImages.Values) image.Dispose();
                _immutableImages.Clear();
                _textFont.Dispose();
                sceneSurface?.Dispose();
                postSurface?.Dispose();
            }
            GC.SuppressFinalize(this);
        }

        private SKSurface? postSurface;
        private readonly object _drawLock = new();
        private bool _disposed;
        private readonly Dictionary<SKBitmap, SKImage> _immutableImages = [];
        private readonly Dictionary<SKBitmap, SKImage> _frameImages = [];

        private readonly SKFont _textFont = new(SKTypeface.Default, 24);

        private readonly static SKSamplingOptions _animationSampling =
            new(SKFilterMode.Linear, SKMipmapMode.None);

        private readonly static SKPaint _animationPaint = new SKPaint
        {
            IsAntialias = true
        };

        private readonly static SKPaint _boundingBoxPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2,
            IsAntialias = true
        };

        private readonly static SKPaint _debugPointPaint = new SKPaint
        {
            Color = SKColors.Red,
            StrokeWidth = 1
        };

        private readonly static SKPaint _fpsPaint = new SKPaint
        {
            Color = SKColors.Black,
            IsAntialias = true
        };

        private readonly static SKPaint _fpsEdgePaint = new SKPaint
        {
            Color = SKColors.White,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 4,
            StrokeJoin = SKStrokeJoin.Round,
            IsAntialias = true
        };

        private readonly static SKFont _fpsFont = new(SKTypeface.Default, 24);
    }

    public readonly record struct DrawMeasurement(double CpuSeconds, bool Accelerated);

    public class RenderOptions
    {
        private int maxRenderWidth;
        public int MaxRenderWidth
        {
            get => maxRenderWidth;
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                maxRenderWidth = value;
            }
        }
        public Action<DrawMeasurement>? DrawMeasured { get; set; }
        public RenderStatsHandler? DrawStats { get; set; }
        public RenderEffects? Effects { get; set; }
        public static RenderOptions Default => new();
        public float VirtualWidth { get; set; } = 1600;
        public float VirtualHeight { get; set; } = 1600;
        public bool DrawBoundingBoxes { get; set; } = true;
        public bool DrawAnimations { get; set; } = true;
        public bool DrawEntityCenters { get; set; } = false;
        public bool DrawFps { get; set; } = false;
        public SKColor BoundingBoxColor { get; set; } = SKColor.Parse("#FF0000");
        public int FpsSmoothingSamples { get; set; } = 1;
        public ScalingStrategy ScalingStrategy { get; set; } = ScalingStrategy.Letterbox;
    }

    public enum ScalingStrategy
    {
        Letterbox,
        Stretch,
        Crop
    }
}
