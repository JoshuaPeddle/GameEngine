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
            if (options.PixelArt)
            {
                DrawPixelArt(canvas, snapshot, bounds, device, stats);
                return;
            }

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

        // The scene at its own resolution, one pixel for one, and then made larger. By whole steps
        // first, so that every pixel keeps its edges, and only what is left is smoothed: at 2.67 times
        // the size some columns would otherwise be three wide and others two.
        private void DrawPixelArt(SKCanvas canvas, RenderSnapshot snapshot, SKRect bounds, SKSizeI device, RenderStatsCollector? stats)
        {
            long compositeBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
            int width = Math.Max(1, (int)options.VirtualWidth), height = Math.Max(1, (int)options.VirtualHeight);
            EnsureSurface(ref sceneSurface, canvas, width, height, stats);
            if (stats is not null)
            {
                stats.SceneWidth = width;
                stats.SceneHeight = height;
                stats.CompositeTicks += Stopwatch.GetTimestamp() - compositeBegan;
            }

            DrawSnapshot(sceneSurface!.Canvas, snapshot, new SKRect(0, 0, width, height), stats);

            compositeBegan = stats is null ? 0 : Stopwatch.GetTimestamp();
            var viewport = ViewportFor(new Vec2(bounds.Width, bounds.Height));
            canvas.Clear(options.Effects?.Background?.Fallback ?? SKColors.Black);
            var target = SKRect.Create(bounds.Left + (float)viewport.OffsetX, bounds.Top + (float)viewport.OffsetY, (float)(width * viewport.ScaleX), (float)(height * viewport.ScaleY));
            double times = viewport.ScaleX * device.Width / bounds.Width;
            int whole = Math.Clamp((int)Math.Ceiling(times - .001), 1, 8);
            using var picture = sceneSurface.Snapshot();
            if (Math.Abs(times - whole) < .01)
                canvas.DrawImage(picture, target, NearestSampling);
            else
            {
                EnsureSurface(ref largeSurface, canvas, width * whole, height * whole, stats);
                largeSurface!.Canvas.DrawImage(picture, SKRect.Create(width * whole, height * whole), NearestSampling);
                using var large = largeSurface.Snapshot();
                canvas.DrawImage(large, target, _animationSampling);
            }
            if (stats is not null) stats.CompositeTicks += Stopwatch.GetTimestamp() - compositeBegan;
        }

        private SKSurface? largeSurface;
        private SKSurface? lightSurface;

        private static void EnsureSurface(ref SKSurface? surface, SKCanvas canvas, int width, int height, RenderStatsCollector? stats)
        {
            if (surface is not null && surface.Canvas.DeviceClipBounds.Width == width && surface.Canvas.DeviceClipBounds.Height == height && surface.Context?.Handle == canvas.Context?.Handle)
                return;
            surface?.Dispose();
            var info = new SKImageInfo(width, height);
            surface = (canvas.Context is { } context ? SKSurface.Create(context, true, info) : SKSurface.Create(info))
                ?? throw new InvalidOperationException("Cannot allocate a surface to draw on.");
            if (stats is not null) stats.SurfacesCreated++;
        }

        // A soft white spot, tinted and sized for every light.
        private static readonly Lazy<SKImage> Spot = new(() =>
        {
            const int size = 128;
            var bitmap = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            var pixels = new SKColor[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    double dx = (x + .5 - size / 2.0) / (size / 2.0), dy = (y + .5 - size / 2.0) / (size / 2.0), near = Math.Max(0, 1 - dx * dx - dy * dy);
                    pixels[y * size + x] = SKColors.White.WithAlpha((byte)Math.Round(255 * near * near));
                }
            bitmap.Pixels = pixels;
            bitmap.SetImmutable();
            return SKImage.FromBitmap(bitmap);
        });

        private static readonly SKSamplingOptions SoftSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

        // Both passes work on the screen, after the camera: where no light falls it stays dark, and every
        // light also adds some of its own color, or a flame would look no brighter than the stone beside it.
        private void DrawLight(SKCanvas canvas, RenderSnapshot snapshot, RenderStatsCollector? stats)
        {
            double darkness = Math.Clamp(options.Darkness, 0, 1);
            var lights = snapshot.Lights;
            if (darkness <= 0 && lights.Count == 0) return;
            float width = options.VirtualWidth, height = options.VirtualHeight;
            BuildShadows(snapshot);

            if (darkness > 0)
            {
                // Light is soft, so half the resolution is enough, except where every pixel shows.
                float detail = options.PixelArt ? 1 : .5f;
                EnsureSurface(ref lightSurface, canvas, Math.Max(1, (int)(width * detail)), Math.Max(1, (int)(height * detail)), stats);
                var dark = lightSurface!.Canvas;
                dark.Clear(PixelCanvas.Mix(SKColors.White, options.DarknessColor.WithAlpha(255), darkness));
                dark.Save();
                dark.Scale(detail);
                for (int i = 0; i < lights.Count; i++) DrawSpot(dark, lights[i], ShadowsOf(i), snapshot.ActiveCamera, 1, 1);
                dark.Restore();
                using var image = lightSurface.Snapshot();
                canvas.DrawImage(image, SKRect.Create(width, height), SoftSampling, _multiplyPaint);
            }

            for (int i = 0; i < lights.Count; i++) DrawSpot(canvas, lights[i], ShadowsOf(i), snapshot.ActiveCamera, .7f, .3f);
            ForgetShadows();
        }

        private void DrawSpot(SKCanvas canvas, in RenderSnapshot.LightData light, ReadOnlySpan<SKPath> shadows, RenderSnapshot.CameraData? camera, float reach, float strength)
        {
            var place = OnCanvas((float)light.Position.X, (float)light.Position.Y, camera);
            float x = place.X, y = place.Y, radius = light.Radius * reach * (camera?.Zoom ?? 1) * cameraEffect.Zoom;
            if (light.Flicker > 0)
            {
                float time = effectTime + light.EntityId * 1.37f;
                float waver = .5f + .3f * MathF.Sin(time * 11.3f) + .2f * MathF.Sin(time * 23.7f + 1);
                strength *= 1 - light.Flicker * waver;
                radius *= 1 - light.Flicker * .25f * waver;
            }

            if (x + radius < 0 || y + radius < 0 || x - radius > options.VirtualWidth || y - radius > options.VirtualHeight) return;
            var spot = SKRect.Create(x - radius, y - radius, radius * 2, radius * 2);
            _lightPaint.ColorFilter = TintFor(light.Color);
            strength = Math.Clamp(strength * light.Strength, 0, 1);
            if (shadows.IsEmpty)
            {
                _lightPaint.Color = SKColors.White.WithAlpha((byte)Math.Round(255 * strength));
                canvas.DrawImage(Spot.Value, spot, SoftSampling, _lightPaint);
                return;
            }

            // A flame is not a point, so shadows blur with distance: it is drawn in parts, each seen from another side of it.
            int given = 0;
            for (int i = 0; i < shadows.Length; i++)
            {
                int upToHere = (int)Math.Round(255 * strength * (i + 1) / shadows.Length);
                _lightPaint.Color = SKColors.White.WithAlpha((byte)(upToHere - given));
                given = upToHere;
                canvas.Save();
                // The parts already soften the edges, and smoothing each of them as well costs three times as much.
                canvas.ClipPath(shadows[i], SKClipOperation.Difference, antialias: false);
                canvas.DrawImage(Spot.Value, spot, SoftSampling, _lightPaint);
                canvas.Restore();
            }
        }

        private const int FlameParts = 5;
        private readonly List<(int EntityId, SKRect Box)> _blockers = [];
        private readonly List<SKRect> _near = [];
        private readonly List<SKPath> _shadows = [];
        private readonly List<int> _shadowsBefore = [];

        private ReadOnlySpan<SKPath> ShadowsOf(int light) => _shadows.Count == 0 ? default
            : System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_shadows)[_shadowsBefore[light].._shadowsBefore[light + 1]];

        private void ForgetShadows()
        {
            foreach (var shadow in _shadows) shadow.Dispose();
            _shadows.Clear();
        }

        // Once for both passes, because in a browser this is most of the work.
        private void BuildShadows(RenderSnapshot snapshot)
        {
            ForgetShadows();
            _blockers.Clear();
            _shadowsBefore.Clear();
            var lights = snapshot.Lights;
            bool isNeeded = false;
            for (int i = 0; i < lights.Count; i++) isNeeded |= lights[i].CastsShadows;
            if (!isNeeded) return;
            foreach (ref readonly var entry in snapshot.Entries)
                if (entry.BoundingBox is { BlockVision: true } box && !entry.Transform.OnScreen)
                    _blockers.Add((entry.EntityId, SpriteGeometry.BoxBounds(entry.Transform.Position, new Vec2(box.Width, box.Height))));

            for (int i = 0; i < lights.Count; i++)
            {
                _shadowsBefore.Add(_shadows.Count);
                if (!lights[i].CastsShadows) continue;
                var place = OnCanvas((float)lights[i].Position.X, (float)lights[i].Position.Y, snapshot.ActiveCamera);
                float radius = lights[i].Radius * (snapshot.ActiveCamera?.Zoom ?? 1) * cameraEffect.Zoom;
                if (place.X + radius < 0 || place.Y + radius < 0 || place.X - radius > options.VirtualWidth || place.Y - radius > options.VirtualHeight) continue;
                float flame = GatherBlockers(lights[i].EntityId, place, radius, snapshot.ActiveCamera);
                if (_near.Count == 0) continue;
                for (int part = 0; part < FlameParts; part++)
                {
                    var (sin, cos) = MathF.SinCos(MathF.Tau * part / FlameParts + .3f);
                    _shadows.Add(ShadowsFrom(new SKPoint(place.X + cos * flame, place.Y + sin * flame), radius));
                }
            }

            _shadowsBefore.Add(_shadows.Count);
        }

        // Finds the boxes this light can reach, where they are drawn, and says how large its flame may be: never so large
        // that a part of it is inside a wall or past it.
        private float GatherBlockers(int lightId, SKPoint center, float radius, RenderSnapshot.CameraData? camera)
        {
            _near.Clear();
            float flame = Math.Max(1, radius * .04f);
            foreach (var (id, box) in _blockers)
            {
                if (id == lightId) continue;
                SKPoint start = OnCanvas(box.Left, box.Top, camera), end = OnCanvas(box.Right, box.Bottom, camera);
                float across = Math.Max(Math.Max(start.X - center.X, center.X - end.X), 0), down = Math.Max(Math.Max(start.Y - center.Y, center.Y - end.Y), 0);
                float away = MathF.Sqrt(across * across + down * down);
                // A lamp that hangs on a wall is in its box, and shines all the same.
                if (away > radius || away <= 0) continue;
                flame = Math.Min(flame, away * .8f);
                _near.Add(new SKRect(start.X, start.Y, end.X, end.Y));
            }

            return flame;
        }

        // What lies behind every box, seen from the light. A box itself stays lit, or walls would vanish: its shadow starts
        // at the sides that face away. All go around the same way, so that where two meet it stays dark.
        private SKPath ShadowsFrom(SKPoint light, float radius)
        {
            using var shadows = new SKPathBuilder();
            Span<SKPoint> corners = stackalloc SKPoint[4], shape = stackalloc SKPoint[7];
            Span<bool> isAway = stackalloc bool[4];
            foreach (var box in _near)
            {
                corners[0] = new(box.Left, box.Top);
                corners[1] = new(box.Right, box.Top);
                corners[2] = new(box.Right, box.Bottom);
                corners[3] = new(box.Left, box.Bottom);
                isAway[0] = light.Y >= box.Top;
                isAway[1] = light.X <= box.Right;
                isAway[2] = light.Y <= box.Bottom;
                isAway[3] = light.X >= box.Left;
                int first = 0;
                while (first < 4 && !(isAway[first] && !isAway[(first + 3) % 4])) first++;
                if (first == 4) continue;
                int sides = 1;
                while (isAway[(first + sides) % 4]) sides++;

                // Out from where the light grazes the box, around past its end, and back along the far sides.
                SKPoint from = corners[first], to = corners[(first + sides) % 4], start = Toward(from), end = Toward(to);
                SKPoint halfway = new(start.X + end.X, start.Y + end.Y);
                float length = Math.Max(halfway.Length, .001f), far = radius * 2 + SKPoint.Distance(light, from) + SKPoint.Distance(light, to);
                shape[0] = from;
                shape[1] = new(light.X + start.X * far, light.Y + start.Y * far);
                // Keeps a wide shadow, of a wall close by, from being cut short.
                shape[2] = new(light.X + halfway.X / length * far, light.Y + halfway.Y / length * far);
                shape[3] = new(light.X + end.X * far, light.Y + end.Y * far);
                for (int side = sides; side > 0; side--) shape[3 + sides - side + 1] = corners[(first + side) % 4];
                shadows.AddPoly(shape[..(4 + sides)], true);
            }

            return shadows.Detach();

            SKPoint Toward(SKPoint point)
            {
                float x = point.X - light.X, y = point.Y - light.Y, away = MathF.Max(MathF.Sqrt(x * x + y * y), .001f);
                return new SKPoint(x / away, y / away);
            }
        }

        // Where a place in the world is drawn, camera, zoom and shaking included.
        private SKPoint OnCanvas(float x, float y, RenderSnapshot.CameraData? camera)
        {
            float halfWidth = options.VirtualWidth / 2, halfHeight = options.VirtualHeight / 2;
            if (camera is { } view)
            {
                x = (x - Whole((float)view.Position.X)) * view.Zoom + halfWidth;
                y = (y - Whole((float)view.Position.Y)) * view.Zoom + halfHeight;
            }

            return new SKPoint((x - halfWidth) * cameraEffect.Zoom + halfWidth + cameraEffect.Offset.X,
                (y - halfHeight) * cameraEffect.Zoom + halfHeight + cameraEffect.Offset.Y);
        }

        private SKColorFilter TintFor(SKColor color) => FilterFor(_tints, color.WithAlpha(255), SKBlendMode.Modulate);

        private readonly Dictionary<SKColor, SKColorFilter> _tints = [];
        private readonly SKPaint _lightPaint = new() { BlendMode = SKBlendMode.Plus };
        private static readonly SKPaint _multiplyPaint = new() { BlendMode = SKBlendMode.Modulate };
        private static readonly SKSamplingOptions NearestSampling = new(SKFilterMode.Nearest, SKMipmapMode.None);
        private SKSamplingOptions Sampling => options.PixelArt ? NearestSampling : _animationSampling;

        // Between two pixels a picture of pixels shimmers while it moves.
        private float Whole(float value) => options.PixelArt ? MathF.Round(value) : value;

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
                int still = canvas.Save();
                canvas.Translate(options.VirtualWidth / 2 + cameraEffect.Offset.X, options.VirtualHeight / 2 + cameraEffect.Offset.Y);
                canvas.Scale(cameraEffect.Zoom);
                canvas.Translate(-options.VirtualWidth / 2, -options.VirtualHeight / 2);

                canvas.Save();
                var activeCamera = snapshot.ActiveCamera;
                if (activeCamera is { } camera)
                {
                    canvas.Translate(options.VirtualWidth / 2, options.VirtualHeight / 2);
                    canvas.Scale(camera.Zoom, camera.Zoom);
                    canvas.Translate(-Whole((float)camera.Position.X), -Whole((float)camera.Position.Y));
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
                canvas.RestoreToCount(still);
                DrawLight(canvas, snapshot, stats);
                if (snapshot.HasOnScreen) DrawSnapshotEntries(canvas, snapshot, null, stats, onScreen: true);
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
                ForgetUnseenImages();
            }
        }

        // A picture that is painted anew and again leaves one behind each time, and nobody says when that is over.
        private void ForgetUnseenImages()
        {
            const int often = 60;
            if (++_draws % often != 0) return;
            foreach (var (texture, kept) in _immutableImages)
                if (kept.Seen < _draws - often)
                {
                    kept.Image.Dispose();
                    _immutableImages.Remove(texture);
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
            RenderSnapshot.CameraData? camera, RenderStatsCollector? stats, bool onScreen = false)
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
            var batches = onScreen ? [] : snapshot.AtlasBatches;
            for (int i = 0; i < entries.Length; i++)
            {
                ref readonly var entry = ref entries[i];
                if (entry.Transform.OnScreen != onScreen) continue;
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
                    DrawSnapshotText(canvas, entry, text);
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
                SKBlendMode.Modulate, Sampling,
                batch.Blend == SpriteBlend.Additive ? _additivePaint : _animationPaint);
            if (stats is not null)
            {
                stats.AtlasBatches++;
                stats.AtlasSprites += batch.Count;
            }
        }

        private static readonly SKPaint _additivePaint = new() { BlendMode = SKBlendMode.Plus };

        private void DrawSnapshotText(SKCanvas canvas, in RenderSnapshot.Entry entry, in RenderSnapshot.TextData text)
        {
            bool isPixelFont = text.IsPixelFont ?? options.PixelArt;
            float x = (float)entry.Transform.Position.X, y = (float)entry.Transform.Position.Y;
            if (text.Shadow is { } shadow)
            {
                _shadowPaint.Color = shadow;
                _shadowPaint.IsAntialias = !isPixelFont;
                float by = isPixelFont ? PixelFont.ScaleFor(text.Size) : MathF.Max(1, text.Size / 12);
                DrawLetters(canvas, text, isPixelFont, x + by, y + by, _shadowPaint);
            }

            DrawLetters(canvas, text, isPixelFont, x, y, text.Paint);
        }

        private void DrawLetters(SKCanvas canvas, in RenderSnapshot.TextData text, bool isPixelFont, float x, float y, SKPaint paint)
        {
            if (isPixelFont)
            {
                // Smoothed edges would put half pixels around every letter.
                _pixelPaint.Color = paint.Color;
                PixelFont.Draw(canvas, text.Text, x, y, text.Size, text.TextAlign, _pixelPaint);
                return;
            }

            _textFont.Size = text.Size;
            canvas.DrawText(text.Text, x, y, text.TextAlign, _textFont, paint);
        }

        private readonly SKPaint _shadowPaint = new();
        private readonly SKPaint _pixelPaint = new() { IsAntialias = false };
        private readonly SKPaint _changedPaint = new() { IsAntialias = true };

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

            Vec2 center = FindEntryCenter(entry) + anim.Offset;
            if (options.PixelArt && entry.Transform.Rotation == 0)
            {
                double halfWidth = frameWidth * Math.Abs(scale.X) / 2, halfHeight = frameHeight * Math.Abs(scale.Y) / 2;
                center = new Vec2(Math.Round(center.X - halfWidth) + halfWidth, Math.Round(center.Y - halfHeight) + halfHeight);
            }

            canvas.Save();
            canvas.Translate((float)center.X, (float)center.Y);
            canvas.RotateDegrees((float)entry.Transform.Rotation);
            canvas.Scale((float)scale.X * (anim.FlipX ? -1 : 1), (float)scale.Y * (anim.FlipY ? -1 : 1));

            SKRect destRect = new SKRect(
                -(frameWidth / 2),
                -(frameHeight / 2),
                (frameWidth / 2),
                (frameHeight / 2));

            var image = ImageOf(anim.Texture);
            var paint = _animationPaint;
            if (anim.Flash is not null || anim.Opacity < 1)
            {
                paint = _changedPaint;
                paint.Color = SKColors.White.WithAlpha((byte)Math.Round(255 * anim.Opacity));
                paint.ColorFilter = anim.Flash is { } flash ? FlashFor(flash) : null;
            }
            canvas.DrawImage(image, anim.SourceRect, destRect, Sampling, paint);
            canvas.Restore();
            return true;
        }

        private SKImage ImageOf(SKBitmap texture)
        {
            if (!texture.IsImmutable)
            {
                if (!_frameImages.TryGetValue(texture, out var copy)) _frameImages.Add(texture, copy = SKImage.FromBitmap(texture));
                return copy;
            }

            if (!_immutableImages.TryGetValue(texture, out var kept)) _immutableImages.Add(texture, kept = new KeptImage(SKImage.FromBitmap(texture)));
            kept.Seen = _draws;
            return kept.Image;
        }

        private sealed class KeptImage(SKImage image)
        {
            public SKImage Image { get; } = image;
            public long Seen { get; set; }
        }

        private long _draws;
        private readonly Dictionary<SKColor, SKColorFilter> _flashes = [];
        private SKColorFilter FlashFor(SKColor color) => FilterFor(_flashes, color, SKBlendMode.SrcIn);

        // A game may fade a color through every shade there is, so old filters have to go at some point.
        private static SKColorFilter FilterFor(Dictionary<SKColor, SKColorFilter> made, SKColor color, SKBlendMode mode)
        {
            if (made.TryGetValue(color, out var filter)) return filter;
            if (made.Count >= 1024)
            {
                foreach (var old in made.Values) old.Dispose();
                made.Clear();
            }

            return made[color] = SKColorFilter.CreateBlendMode(color, mode);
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
                    SpriteGeometry.Center(position, boxSize) + animation.Offset,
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
        public static int? PickTopmost(RenderSnapshot snapshot, Vec2 worldPoint) => Pick(snapshot, worldPoint, onScreen: false);

        /// <summary>The same, with what stands on the screen first, because it is drawn over everything.</summary>
        /// <param name="screenPoint">The place without any camera, in virtual pixels.</param>
        public static int? PickTopmost(RenderSnapshot snapshot, Vec2 worldPoint, Vec2 screenPoint) =>
            Pick(snapshot, screenPoint, onScreen: true) ?? Pick(snapshot, worldPoint, onScreen: false);

        private static int? Pick(RenderSnapshot snapshot, Vec2 point, bool onScreen)
        {
            ArgumentNullException.ThrowIfNull(snapshot);

            var entries = snapshot.Entries;
            for (int i = entries.Length - 1; i >= 0; i--)
            {
                if (entries[i].Transform.OnScreen == onScreen && Contains(entries[i], point))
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
                    SpriteGeometry.Center(position, boxSize) + animation.Offset,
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
                foreach (var kept in _immutableImages.Values) kept.Image.Dispose();
                _immutableImages.Clear();
                _textFont.Dispose();
                sceneSurface?.Dispose();
                postSurface?.Dispose();
                largeSurface?.Dispose();
                lightSurface?.Dispose();
                foreach (var filter in _tints.Values.Concat(_flashes.Values)) filter.Dispose();
                foreach (var paint in new[] { _lightPaint, _shadowPaint, _pixelPaint, _changedPaint }) paint.Dispose();
            }
            GC.SuppressFinalize(this);
        }

        private SKSurface? postSurface;
        private readonly object _drawLock = new();
        private bool _disposed;
        private readonly Dictionary<SKBitmap, KeptImage> _immutableImages = [];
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

        /// <summary>
        /// Draws the scene at its own size, one pixel for one, and then makes it larger with hard edges. Give the scene a
        /// small VirtualWidth and VirtualHeight, such as 480 by 270. Text is drawn in pixel letters, and everything
        /// lands on whole pixels. It stays as it is when the scene changes, so every scene sets it.
        /// </summary>
        public bool PixelArt { get; set; }

        /// <summary>
        /// How dark it is where no CLight reaches: 0 is as painted, 1 is DarknessColor alone. It stays as it is when the
        /// scene changes, so every scene sets it.
        /// </summary>
        public double Darkness { get; set; }

        /// <summary>The color of the dark. A deep blue looks like night, black like a cellar.</summary>
        public SKColor DarknessColor { get; set; } = new(0x10, 0x12, 0x28);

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
