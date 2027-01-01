using GameEngine.Core.Effects;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace GameEngine.Core.Tests.Unit.Systems;

/// <summary>A window of another shape than the game leaves bars beside it.</summary>
public class BarsTests
{
    private static (SKColor Bar, SKColor Edge, SKColor Middle) Draw(int width, int height, RenderEffects? effects, int maxWidth = 0)
    {
        using var renderer = new RenderSystem(new RenderOptions { VirtualWidth = 160, VirtualHeight = 90, MaxRenderWidth = maxWidth, Effects = effects });
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        renderer.DrawEntitiesToCanvas(canvas, RenderSnapshot.Empty);
        // Just inside the game, next to the bar.
        bool isWide = width * 90 > height * 160;
        var edge = isWide ? bitmap.GetPixel((width - height * 160 / 90) / 2 + 3, height / 2) : bitmap.GetPixel(width / 2, (height - width * 90 / 160) / 2 + 3);
        return (bitmap.GetPixel(1, 1), edge, bitmap.GetPixel(width / 2, height / 2));
    }

    [TestCase(320, 320, 0), TestCase(640, 180, 0), TestCase(320, 320, 100), TestCase(640, 180, 100)]
    public void BarsAreBlackAroundAGameWithoutABackground(int width, int height, int maxWidth) =>
        Assert.That(Draw(width, height, null, maxWidth), Is.EqualTo((SKColors.Black, SKColors.White, SKColors.White)));

    [TestCase(320, 320), TestCase(640, 180)]
    public void BarsTakeTheColorOfTheGamesBackground(int width, int height)
    {
        using var background = new RuntimeShader("half4 main(float2 p) { return half4(1, 0, 0, 1); }", SKColors.Navy);
        using var effects = new RenderEffects { Background = background };
        Assert.That(Draw(width, height, effects), Is.EqualTo((SKColors.Navy, SKColors.Red, SKColors.Red)));
    }

    [Test]
    public void AWindowOfTheSameShapeHasNone() => Assert.That(Draw(320, 180, null).Bar, Is.EqualTo(SKColors.White));

    [Test]
    public void TheFrameCounterCanBeReadOnABar()
    {
        using var renderer = new RenderSystem(new RenderOptions { VirtualWidth = 160, VirtualHeight = 90, DrawFps = true });
        using var bitmap = new SKBitmap(320, 320);
        using var canvas = new SKCanvas(bitmap);
        renderer.DrawEntitiesToCanvas(canvas, RenderSnapshot.Empty);
        int white = 0;
        for (int x = 8; x < 60; x++)
            for (int y = 8; y < 40; y++)
                if (bitmap.GetPixel(x, y) == SKColors.White) white++;
        Assert.That(white, Is.GreaterThan(100));
    }
}
