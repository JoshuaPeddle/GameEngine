using GameEngine.Core.Components;
using GameEngine.Core.Effects;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace GameEngine.Core.Tests;

public class RenderStatsTests
{
    [TestCase(BloomQuality.Off)]
    [TestCase(BloomQuality.Low)]
    public void StatsDoNotChangePixels(BloomQuality quality)
    {
        using var paint = new SKPaint { Color = new SKColor(64, 192, 128) };
        using var background = new RuntimeShader("half4 main(float2 p) { return half4(.125, .25, .5, 1); }", SKColors.Navy);
        using var grade = new RuntimeShader("uniform shader content; half4 main(float2 p) { return content.eval(p).bgra; }", SKColors.Navy);
        using var effects = new RenderEffects
        {
            Background = background,
            BackgroundScale = .5f,
            CacheBackground = true,
            BackgroundLayers = [new((canvas, _) => canvas.DrawRect(4, 4, 4, 4, paint))],
            Layers = [new((canvas, _) => canvas.DrawRect(12, 8, 8, 8, paint), Bloom: true),
                new((canvas, _) => canvas.DrawRect(20, 16, 4, 4, paint))],
            Bloom = quality,
            PostProcess = grade
        };
        var options = new RenderOptions { VirtualWidth = 32, VirtualHeight = 24, MaxRenderWidth = 32, Effects = effects };
        using var renderer = new RenderSystem(options);
        byte[] Capture() => SceneCapture.Render(64, 48, 0, (canvas, _) => renderer.DrawEntitiesToCanvas(canvas, RenderSnapshot.Empty));

        var disabled = Capture();
        options.DrawStats = IgnoreStats;
        var enabledCached = Capture();
        effects.InvalidateBackground();
        var enabledUncached = Capture();
        Assert.That(enabledCached, Is.EqualTo(disabled));
        Assert.That(enabledUncached, Is.EqualTo(disabled));
    }

    [TestCase(BloomQuality.Off, 5)]
    [TestCase(BloomQuality.Low, 8)]
    public void StatsReportStagesAndDrawCounts(BloomQuality quality, int coldSurfaces)
    {
        using var texture = new SKBitmap(4, 4);
        texture.Erase(SKColors.Coral);
        texture.SetImmutable();
        using var image = SKImage.FromBitmap(texture);
        using var animation = new Animation(texture, 1, 0);
        var entities = new EntityManager();
        entities.CreateEntity("camera").AddComponent(new CCamera { Position = new(16, 12) });
        var batch = entities.CreateSpriteBatch(image, 3, blend: SpriteBlend.Additive);
        for (int i = 0; i < 3; i++) batch.Add(new(new Vec2(4 + 4 * i, 8), new SKRect(0, 0, 4, 4)));
        var animated = entities.CreateEntity("animation");
        animated.AddComponent(new CTransform(new(8, 8)));
        animated.AddComponent(new CAnimation(animation));
        var zeroScale = entities.CreateEntity("zeroScale");
        zeroScale.AddComponent(new CTransform(new(8, 8)) { Scale = new(0, 1) });
        zeroScale.AddComponent(new CAnimation(animation));
        var text = new CText("stats", 8);
        using var textPaint = text.Paint;
        foreach (int x in new[] { 8, 16, 1000 })
        {
            var label = entities.CreateEntity("text");
            label.AddComponent(new CTransform(new(x, 16)));
            label.AddComponent(text);
        }
        entities.Update();
        var snapshot = new RenderSnapshot();
        entities.BuildRenderSnapshot(snapshot);

        using var background = new RuntimeShader("half4 main(float2 p) { return half4(0, 0, 0, 1); }", SKColors.Black);
        using var passThrough = new RuntimeShader("uniform shader content; half4 main(float2 p) { return content.eval(p); }", SKColors.Black);
        int customCalls = 0;
        using var effects = new RenderEffects
        {
            Background = background,
            BackgroundScale = .5f,
            CacheBackground = true,
            BackgroundLayers = [new((_, _) => customCalls++)],
            Layers = [new((_, _) => customCalls++, Bloom: true, Shader: passThrough), new((_, _) => customCalls++)],
            Bloom = quality,
            PostProcess = passThrough
        };
        using var surface = SKSurface.Create(new SKImageInfo(64, 48));
        var options = new RenderOptions { VirtualWidth = 32, VirtualHeight = 24, MaxRenderWidth = 32, Effects = effects, DrawBoundingBoxes = false };
        var frames = new List<(RenderFrameStats Stats, double[] Layers)>();
        var measurements = new List<DrawMeasurement>();
        options.DrawMeasured = measurements.Add;
        options.DrawStats = (in RenderFrameStats stats, ReadOnlySpan<double> seconds) => frames.Add((stats, seconds.ToArray()));
        using var renderer = new RenderSystem(options);
        renderer.DrawEntitiesToCanvas(surface.Canvas, snapshot);
        renderer.DrawEntitiesToCanvas(surface.Canvas, snapshot);

        Assert.That(measurements, Has.Count.EqualTo(2));
        Assert.That(frames, Has.Count.EqualTo(2));
        Assert.That(customCalls, Is.EqualTo(5));
        Assert.That(frames[0].Stats.BackgroundCacheHit, Is.False);
        Assert.That(frames[1].Stats.BackgroundCacheHit, Is.True);
        Assert.That(frames[0].Stats.SurfacesCreated, Is.EqualTo(coldSurfaces));
        Assert.That(frames[1].Stats.SurfacesCreated, Is.Zero);
        foreach (var (stats, layerSeconds) in frames)
        {
            double[] stages = [stats.BackgroundSeconds, stats.EntitiesSeconds, stats.LayersSeconds, stats.BloomSeconds, stats.CompositeSeconds];
            Assert.That(stages.Append(stats.TotalSeconds).All(IsFiniteTime), Is.True);
            Assert.That(stages.Sum(), Is.LessThanOrEqualTo(stats.TotalSeconds + 1e-9));
            Assert.That(stats.BloomSeconds, quality == BloomQuality.Off ? Is.Zero : Is.Positive);
            Assert.That(stats.BackgroundSeconds, Is.Positive);
            Assert.That(stats.EntitiesSeconds, Is.Positive);
            Assert.That(stats.CompositeSeconds, Is.Positive);
            Assert.That(layerSeconds, Has.Length.EqualTo(effects.Layers.Length));
            Assert.That(layerSeconds.All(IsFiniteTime), Is.True);
            Assert.That(layerSeconds.Sum(), Is.EqualTo(stats.LayersSeconds).Within(1e-9));
            Assert.That(stats.LayerCount, Is.EqualTo(2));
            Assert.That(stats.EntriesDrawn, Is.EqualTo(3));
            Assert.That(stats.AtlasBatches, Is.EqualTo(1));
            Assert.That(stats.AtlasSprites, Is.EqualTo(3));
            Assert.That(stats.AnimationDraws, Is.EqualTo(1));
            Assert.That(stats.TextDraws, Is.EqualTo(2));
            Assert.That(stats.Accelerated, Is.False);
            Assert.That((stats.SceneWidth, stats.SceneHeight), Is.EqualTo((32, 24)));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RetainedSceneDrawsAllocateNothingOver100Frames(bool enabled)
    {
        using var effect = new RuntimeShader("half4 main(float2 p) { return half4(.125, .25, .5, 1); }", SKColors.Navy);
        using var paint = new SKPaint { Color = SKColors.Coral };
        using var effects = new RenderEffects
        {
            Background = effect,
            CacheBackground = true,
            Layers = [new((canvas, _) => canvas.DrawRect(0, 0, 8, 8, paint))]
        };
        using var texture = new SKBitmap(4, 4);
        texture.Erase(SKColors.Orange);
        texture.SetImmutable();
        using var image = SKImage.FromBitmap(texture);
        var entities = new EntityManager();
        entities.CreateSpriteBatch(image, 1).Add(new(new Vec2(16, 16), new SKRect(0, 0, 4, 4)));
        entities.Update();
        var snapshot = new RenderSnapshot();
        entities.BuildRenderSnapshot(snapshot);
        using var surface = SKSurface.Create(new SKImageInfo(32, 32));
        using var renderer = new RenderSystem(new RenderOptions
        {
            VirtualWidth = 32, VirtualHeight = 32, Effects = effects, DrawStats = enabled ? IgnoreStats : null
        });
        var canvas = surface.Canvas;
        for (int i = 0; i < 1000; i++) renderer.DrawEntitiesToCanvas(canvas, snapshot);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) renderer.DrawEntitiesToCanvas(canvas, snapshot);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.That(allocated, Is.Zero);
    }

    [Test]
    public void LayerSamplesResetAndResizeWhenEffectsChange()
    {
        var fault = new InvalidOperationException("first layer");
        bool fail = false;
        using var effects = new RenderEffects
        {
            Layers = [new((_, _) => { if (fail) throw fault; }), new((_, _) => { })]
        };
        using var replacement = new RenderEffects { Layers = [new((_, _) => { })] };
        var samples = new List<double[]>();
        using var renderer = new RenderSystem(new RenderOptions
        {
            Effects = effects,
            DrawStats = (in RenderFrameStats _, ReadOnlySpan<double> seconds) => samples.Add(seconds.ToArray())
        });
        using var surface = SKSurface.Create(new SKImageInfo(32, 32));
        void Draw() => renderer.DrawEntitiesToCanvas(surface.Canvas, RenderSnapshot.Empty);
        Draw();
        fail = true;
        Assert.That(Assert.Throws<InvalidOperationException>(Draw), Is.SameAs(fault));
        renderer.SetEffects(replacement);
        Draw();
        renderer.SetEffects(null);
        Draw();

        Assert.That(samples[0], Has.Length.EqualTo(2));
        Assert.That(samples[1], Has.Length.EqualTo(2));
        Assert.That(samples[1][1], Is.Zero);
        Assert.That(samples[2], Has.Length.EqualTo(1));
        Assert.That(samples[3], Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ThrowingStatsHandlerMatchesDrawMeasured(bool useStats)
    {
        var fault = new InvalidOperationException("handler");
        using var surface = SKSurface.Create(new SKImageInfo(32, 24));
        var canvas = surface.Canvas;
        int saved = canvas.SaveCount;
        var options = new RenderOptions();
        int observedSaveCount = 0;
        void Fail()
        {
            observedSaveCount = canvas.SaveCount;
            throw fault;
        }
        if (useStats) options.DrawStats = (in RenderFrameStats _, ReadOnlySpan<double> _) => Fail();
        else options.DrawMeasured = _ => Fail();
        using var renderer = new RenderSystem(options);

        Assert.That(Assert.Throws<InvalidOperationException>(() => renderer.DrawEntitiesToCanvas(canvas, RenderSnapshot.Empty)), Is.SameAs(fault));
        Assert.That(observedSaveCount, Is.EqualTo(saved));
        Assert.That(canvas.SaveCount, Is.EqualTo(saved));
    }

    private static bool IsFiniteTime(double seconds) => double.IsFinite(seconds) && seconds >= 0;

    private static void IgnoreStats(in RenderFrameStats stats, ReadOnlySpan<double> seconds) { }
}
