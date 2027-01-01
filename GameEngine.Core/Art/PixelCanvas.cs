using SkiaSharp;

namespace GameEngine.Core;

/// <summary>
/// Paints a picture pixel by pixel, for scenery that is easier to describe in code than to draw: a wall of
/// stones that all differ, a sky, a floor with cracks. Paint it once, in Initialize, and give it to an entity
/// with ToAnimation. What moves belongs on entities of its own, so that the engine moves, sorts and lights it.
/// </summary>
public sealed class PixelCanvas
{
    private readonly SKColor[] pixels;

    public PixelCanvas(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        pixels = new SKColor[width * height];
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>One pixel. Outside the picture there is nothing to read, and writing there does nothing.</summary>
    public SKColor this[int x, int y]
    {
        get => (uint)x < Width && (uint)y < Height ? pixels[y * Width + x] : SKColors.Transparent;
        set
        {
            if ((uint)x < Width && (uint)y < Height) pixels[y * Width + x] = Over(pixels[y * Width + x], value);
        }
    }

    public void Clear(SKColor color) => Array.Fill(pixels, color);

    public void Rect(int x, int y, int width, int height, SKColor color)
    {
        for (int row = Math.Max(0, y); row < Math.Min(Height, y + height); row++)
            for (int column = Math.Max(0, x); column < Math.Min(Width, x + width); column++)
                this[column, row] = color;
    }

    /// <summary>A filled oval around a middle.</summary>
    public void Oval(int x, int y, int radiusX, int radiusY, SKColor color)
    {
        for (int row = -radiusY; row <= radiusY; row++)
        {
            double part = row / (radiusY + .3);
            int half = (int)(radiusX * Math.Sqrt(Math.Max(0, 1 - part * part)) + .3);
            Rect(x - half, y + row, 2 * half + 1, 1, color);
        }
    }

    public void Line(int x0, int y0, int x1, int y1, SKColor color)
    {
        int steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
        for (int i = 0; i <= steps; i++)
            this[steps == 0 ? x0 : (int)Math.Round(x0 + (x1 - x0) * (double)i / steps), steps == 0 ? y0 : (int)Math.Round(y0 + (y1 - y0) * (double)i / steps)] = color;
    }

    /// <summary>Rows of characters, one a pixel, with a color for each. A space, a dot and what has no color stay clear.</summary>
    public void Rows(IReadOnlyList<string> rows, IReadOnlyDictionary<char, SKColor> palette, int x, int y, bool flipX = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(palette);
        for (int row = 0; row < rows.Count; row++)
            for (int column = 0; column < rows[row].Length; column++)
                if (palette.TryGetValue(rows[row][column], out var color))
                    this[x + (flipX ? rows[row].Length - 1 - column : column), y + row] = color;
    }

    /// <summary>Pixel letters from their top left, seven pixels high for each scale.</summary>
    public void Text(string text, int x, int y, SKColor color, int scale = 1) =>
        PixelFont.Each(text, (column, row) => Rect(x + column * scale, y + row * scale, scale, scale, color));

    /// <summary>Light added to what is there, strongest in the middle.</summary>
    public void Glow(int x, int y, int radius, SKColor color, double strength = .5)
    {
        for (int row = Math.Max(0, y - radius); row <= Math.Min(Height - 1, y + radius); row++)
            for (int column = Math.Max(0, x - radius); column <= Math.Min(Width - 1, x + radius); column++)
            {
                double near = 1 - ((column - x) * (column - x) + (row - y) * (row - y)) / (double)(radius * radius);
                if (near <= 0) continue;
                near *= near * strength;
                var old = pixels[row * Width + column];
                pixels[row * Width + column] = new SKColor(Add(old.Red, color.Red * near), Add(old.Green, color.Green * near), Add(old.Blue, color.Blue * near), Math.Max(old.Alpha, Add(0, 255 * near)));
            }
    }

    /// <summary>Darkens towards the edges, which makes a room feel enclosed.</summary>
    public void ShadeEdges(int depth, double strength = .7)
    {
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int inside = Math.Min(Math.Min(x, Width - 1 - x), Math.Min(y, Height - 1 - y));
                if (inside < depth) pixels[y * Width + x] = Shade(pixels[y * Width + x], -strength * (depth - inside) / depth);
            }
    }

    /// <summary>The picture for an entity: new CAnimation(canvas.ToAnimation()). Frames lie side by side.</summary>
    public Animation ToAnimation(int frames = 1, float frameDelayMs = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        if (Width % frames != 0) throw new ArgumentException($"{Width} pixels do not divide into {frames} frames.", nameof(frames));
        var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Unpremul)) { Pixels = pixels };
        // Nothing paints on it any more, so the renderer can keep it on the graphics chip.
        bitmap.SetImmutable();
        return new Animation(bitmap, frames, frameDelayMs);
    }

    /// <summary>From one color to another: 0 is the first, 1 the second.</summary>
    public static SKColor Mix(SKColor from, SKColor to, double part)
    {
        part = Math.Clamp(part, 0, 1);
        return new SKColor(Between(from.Red, to.Red, part), Between(from.Green, to.Green, part), Between(from.Blue, to.Blue, part), Between(from.Alpha, to.Alpha, part));
    }

    /// <summary>Darker below 0, lighter above, up to black at -1 and white at 1.</summary>
    public static SKColor Shade(SKColor color, double by) =>
        Mix(color, (by < 0 ? SKColors.Black : SKColors.White).WithAlpha(color.Alpha), Math.Abs(by));

    private static SKColor Over(SKColor below, SKColor above)
    {
        if (above.Alpha == 255 || below.Alpha == 0) return above;
        if (above.Alpha == 0) return below;
        double top = above.Alpha / 255.0, bottom = below.Alpha / 255.0 * (1 - top), all = top + bottom;
        byte Part(byte upper, byte lower) => (byte)Math.Round((upper * top + lower * bottom) / all);
        return new SKColor(Part(above.Red, below.Red), Part(above.Green, below.Green), Part(above.Blue, below.Blue), (byte)Math.Round(all * 255));
    }

    private static byte Add(byte value, double more) => (byte)Math.Min(255, value + more);
    private static byte Between(byte from, byte to, double part) => (byte)Math.Round(from + (to - from) * part);
}
