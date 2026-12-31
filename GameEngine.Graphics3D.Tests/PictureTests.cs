using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Effects;
using SkiaSharp;

namespace GameEngine.Graphics3D.Tests;

/// <summary>
/// Draws real pictures. CI sets GRAPHICS3D_TESTS=required, so that a missing driver fails there; elsewhere it skips.
/// GRAPHICS3D_TESTS=write replaces the reference pictures.
/// </summary>
public class PictureTests
{
    private static readonly string? Mode = Environment.GetEnvironmentVariable("GRAPHICS3D_TESTS");
    private Painter3D _painter = null!;

    [OneTimeSetUp]
    public async Task Start()
    {
        try { _painter = await Painter3D.StartAsync(); }
        catch (GraphicsUnavailableException missing) when (Mode != "required") { Assert.Ignore(missing.Message); }
        TestContext.Progress.WriteLine($"Drawing with {_painter.Device}");
    }

    [OneTimeTearDown]
    public void Stop() => _painter?.Dispose();

    [TestCase("garden"), TestCase("shelf"), TestCase("night")]
    public async Task DrawsWhatTheReferencePictureShows(string name)
    {
        var world = name switch { "garden" => Worlds.Garden(), "shelf" => Worlds.Shelf(), _ => Worlds.Night() };
        Compare(name, await _painter.DrawAsync(world, 480, 270));
    }

    private sealed class Yard : Scene3D
    {
        public override int VirtualWidth => 480;
        public override int VirtualHeight => 270;

        protected override void Build(World3D world)
        {
            var garden = Worlds.Garden();
            world.Things.AddRange(garden.Things);
            (world.Fog, world.Camera) = (garden.Fog, garden.Camera);
            Entities.CreateEntity("score").With(new CTransform(new Vec2(80, 30))).With(new CText("Keys 3", 28) { Color = SKColors.Black });
        }

        protected override void Step(World3D world, float seconds) { }
    }

    [Test]
    public void AnEngineCaptureShows2DOver3D()
    {
        using var engine = new Engine(audioEnabled: false);
        engine.ChangeScene(new Yard());
        Scene3D.PaintWith(engine, (world, canvas, size) =>
        {
            using var image = ToImage(_painter.DrawNow(world, world.Camera, (int)size.Width, (int)size.Height));
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        });
        using var captured = SKBitmap.Decode(SceneCapture.Render(engine, 480, 270, 1 / 60.0));
        var garden = Worlds.Garden();
        using var alone = SKBitmap.FromImage(ToImage(_painter.DrawNow(garden.Capture(), garden.Camera, 480, 270)));
        int Changed(int top, int bottom) => Enumerable.Range(top * 480, (bottom - top) * 480).Count(i => captured.GetPixel(i % 480, i / 480) != alone.GetPixel(i % 480, i / 480));
        Assert.Multiple(() =>
        {
            Assert.That(Changed(0, 60), Is.InRange(100, 5000), "the text at the top");
            Assert.That(Changed(60, 270), Is.Zero, "3D under it");
        });
    }

    [Test]
    public async Task DrawsAgainAfterTheGpuIsLost()
    {
        using var painter = await Painter3D.StartAsync();
        var before = await painter.DrawAsync(Worlds.Garden(), 160, 90);
        painter.LoseDevice();
        var after = await painter.DrawAsync(Worlds.Garden(), 160, 90);
        painter.LoseDevice();
        var world = Worlds.Garden();
        var again = painter.DrawNow(world.Capture(), world.Camera, 160, 90);
        Assert.Multiple(() =>
        {
            Assert.That(after.Pixels, Is.EqualTo(before.Pixels));
            Assert.That(again.Pixels, Is.EqualTo(before.Pixels));
        });
    }

    // A leak on the GPU's side shows only in the memory of the process. The driver's own pools grow for the first 50 devices.
    [Test, Platform("Linux", Reason = "macOS does not report this memory.")]
    public async Task ManyDevicesLeaveNothingBehind()
    {
        async Task Use(int times)
        {
            for (int i = 0; i < times; i++)
            {
                using var painter = await Painter3D.StartAsync();
                await painter.DrawAsync(Worlds.Garden(), 160, 90);
            }
        }
        static double Memory()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            return self.PrivateMemorySize64 / 1048576.0;
        }
        await Use(50);
        double before = Memory();
        await Use(50);
        double each = (Memory() - before) / 50;
        TestContext.Progress.WriteLine($"{each:0.000} MB for each device");
        Assert.That(each, Is.LessThan(.4));
    }

    private static SKImage ToImage(Picture3D picture) =>
        SKImage.FromPixelCopy(new SKImageInfo(picture.Width, picture.Height, SKColorType.Rgba8888, SKAlphaType.Opaque), picture.Pixels);

    // Different chips place edges and round colors a little differently, so a few pixels may differ and all of them slightly.
    private static void Compare(string name, Picture3D drawn)
    {
        string file = Path.Combine(TestContext.CurrentContext.TestDirectory, "pictures", $"{name}.png");
        using var image = ToImage(drawn);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        if (Mode == "write")
        {
            string source = Path.Combine(TestContext.CurrentContext.TestDirectory, "../../../pictures", $"{name}.png");
            File.WriteAllBytes(source, png.ToArray());
            Assert.Pass($"Wrote {Path.GetFullPath(source)}");
        }
        using var wanted = SKBitmap.Decode(file) ?? throw new FileNotFoundException($"There is no reference picture {file}.");
        Assert.That((wanted.Width, wanted.Height), Is.EqualTo((drawn.Width, drawn.Height)));
        int off = 0;
        long total = 0;
        for (int i = 0; i < drawn.Width * drawn.Height; i++)
        {
            var pixel = wanted.GetPixel(i % drawn.Width, i / drawn.Width);
            int difference = Math.Max(Math.Abs(pixel.Red - drawn.Pixels[i * 4]), Math.Max(Math.Abs(pixel.Green - drawn.Pixels[i * 4 + 1]), Math.Abs(pixel.Blue - drawn.Pixels[i * 4 + 2])));
            if (difference > 8) off++;
            total += difference;
        }
        double share = 100.0 * off / (drawn.Width * drawn.Height), mean = (double)total / (drawn.Width * drawn.Height);
        TestContext.Progress.WriteLine($"{name}: {share:0.00} % of pixels differ visibly, {mean:0.00} of 255 on average");
        if (share <= 1.5 && mean <= 1) return;
        string kept = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"{name}-drawn.png");
        File.WriteAllBytes(kept, png.ToArray());
        TestContext.AddTestAttachment(kept);
        Assert.Fail($"{name}: {share:0.00} % of pixels differ visibly (limit 1.5) and {mean:0.00} of 255 on average (limit 1). Drawn: {kept}");
    }
}
