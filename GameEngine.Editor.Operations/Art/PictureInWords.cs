using SkiaSharp;

namespace GameEngine.Editor.Operations.Art;

/// <summary>What a picture shows, for a caller that is not shown it: how much of it is painted, where, and in which colours.</summary>
public sealed record PictureInWords(string Size, int PaintedPercent, string? PaintedArea, IReadOnlyList<string> MainColours)
{
    private const int Samples = 128;
    private const int MostColours = 4;

    public static PictureInWords? Of(byte[] file)
    {
        using var picture = SKBitmap.Decode(file);
        if (picture == null)
            return null;

        // A grid of samples says as much as every pixel here, and costs the same for any size.
        var (across, down) = (Math.Max(1, picture.Width / Samples), Math.Max(1, picture.Height / Samples));
        var (looked, painted, left, top, right, bottom) = (0, 0, int.MaxValue, int.MaxValue, 0, 0);
        var colours = new Dictionary<int, (int Count, SKColor First)>();

        for (var y = 0; y < picture.Height; y += down)
        {
            for (var x = 0; x < picture.Width; x += across)
            {
                looked++;
                var colour = picture.GetPixel(x, y);
                if (colour.Alpha < 16)
                    continue;

                painted++;
                (left, top) = (Math.Min(left, x), Math.Min(top, y));
                (right, bottom) = (Math.Max(right, Math.Min(picture.Width, x + across)), Math.Max(bottom, Math.Min(picture.Height, y + down)));

                // Shades that nobody would tell apart count as one.
                var kind = colour.Red >> 4 << 8 | colour.Green >> 4 << 4 | colour.Blue >> 4;
                colours[kind] = colours.TryGetValue(kind, out var known) ? (known.Count + 1, known.First) : (1, colour);
            }
        }

        return new PictureInWords(
            $"{picture.Width}x{picture.Height}",
            (int)Math.Round(100.0 * painted / looked),
            painted == 0 ? null : $"x {left} to {right}, y {top} to {bottom}",
            [.. colours.Values.OrderByDescending(colour => colour.Count).Take(MostColours)
                .Select(colour => $"#{colour.First.Red:x2}{colour.First.Green:x2}{colour.First.Blue:x2} {Math.Round(100.0 * colour.Count / Math.Max(1, painted))}%")]);
    }
}
