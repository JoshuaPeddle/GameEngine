using SkiaSharp;

namespace GameEngine.WorldCheck.Measuring;

public sealed record PoseError(double East, double North, double Up, double Heading, double Pitch, double Roll, double Residual, double Before, bool Trusted);

// Lines a drawn view up with a photo from nearly the same place. The stated pose of a photo is never exact, so the view is moved
// first and only what still differs afterwards is held against the game.
public sealed class PhotoMatch
{
    public const int Width = 320;
    private readonly float[] _distance;
    private readonly (P2 P, double Z)[] _points;
    private readonly bool[] _hidden;

    // Masks cover what belongs to the camera's own car or window, as shapes in shares of the picture's width and height.
    public PhotoMatch(SKBitmap photo, ViewFrame view, Camera stated, IReadOnlyList<Polygon>? masks = null)
    {
        (Stated, View, Height) = (stated, view, stated.Height);
        _hidden = [.. Enumerable.Range(0, Width * Height).Select(i => masks?.Any(m => m.Contains(new P2((i % Width + 0.5) / Width, (i / Width + 0.5) / Height))) == true)];
        using var small = photo.Resize(new SKImageInfo(Width, Height, SKColorType.Rgba8888), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var pixels = small.Pixels;
        Skyline = FindSkyline(pixels, Width, Height);
        var edges = Edges(pixels);
        for (int i = 0; i < edges.Length; i++) edges[i] &= !_hidden[i];
        _distance = Distances(edges, Width, Height);
        _points = [.. Outline(view)];
        Pose = Align();
    }

    public Camera Stated { get; }
    public ViewFrame View { get; }
    public int Height { get; }
    public int[] Skyline { get; }
    public PoseError Pose { get; }
    public Camera Corrected => Moved(Pose.East, Pose.North, Pose.Up, Pose.Heading, Pose.Pitch, Pose.Roll);

    private Camera Moved(double e, double n, double u, double h, double p, double r) => Stated with { At = Stated.At + new P2(e, n), Z = Stated.Z + u, Heading = Stated.Heading + h, Pitch = Stated.Pitch + p, Roll = Stated.Roll + r };

    // Sky is what can be reached from the top of the picture without crossing an edge or a change of colour.
    public static int[] FindSkyline(SKColor[] pixels, int width, int height)
    {
        var line = new int[width];
        static double Light(SKColor c) => 0.3 * c.Red + 0.59 * c.Green + 0.11 * c.Blue;
        for (int x = 0; x < width; x++)
        {
            var start = pixels[x];
            (double r, double g, double b) = (start.Red, start.Green, start.Blue);
            int y = 0;
            bool sky = Light(start) > 90 && start.Blue >= start.Red - 25;
            for (; sky && y < height; y++)
            {
                var c = pixels[y * width + x];
                double off = Math.Abs(c.Red - r) + Math.Abs(c.Green - g) + Math.Abs(c.Blue - b);
                double step = y + 2 < height ? Math.Abs(Light(pixels[(y + 2) * width + x]) - Light(c)) : 0;
                if (off > 60 || step > 26) { y = Math.Min(height, off > 60 ? y : y + 1); break; }
                (r, g, b) = (r * 0.94 + c.Red * 0.06, g * 0.94 + c.Green * 0.06, b * 0.94 + c.Blue * 0.06);
            }
            line[x] = sky ? y : 0;
        }
        return line;
    }

    public static int[] SkylineOf(byte[] cls, int width, int height) => [.. Enumerable.Range(0, width).Select(x => { int y = 0; while (y < height && cls[y * width + x] == Classes.None) y++; return y; })];

    private bool[] Edges(SKColor[] p)
    {
        var strength = new double[p.Length];
        double L(int x, int y) => 0.3 * p[y * Width + x].Red + 0.59 * p[y * Width + x].Green + 0.11 * p[y * Width + x].Blue;
        for (int y = 1; y < Height - 1; y++)
            for (int x = 1; x < Width - 1; x++)
                strength[y * Width + x] = Math.Abs(L(x + 1, y) - L(x - 1, y)) + Math.Abs(L(x, y + 1) - L(x, y - 1));
        double limit = Math.Max(14, Statistics.Quantile(strength, 0.88));
        var edges = strength.Select(s => s > limit).ToArray();
        for (int x = 0; x < Width; x++) if (Skyline[x] > 0 && Skyline[x] < Height) edges[Skyline[x] * Width + x] = true;
        return edges;
    }

    private static float[] Distances(bool[] edges, int w, int h)
    {
        var d = edges.Select(e => e ? 0f : 1e6f).ToArray();
        void Pull(int i, int x, int y, int dx, int dy, float cost) { if (x + dx >= 0 && x + dx < w && y + dy >= 0 && y + dy < h) d[i] = Math.Min(d[i], d[i + dy * w + dx] + cost); }
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int i = y * w + x; Pull(i, x, y, -1, 0, 1); Pull(i, x, y, 0, -1, 1); Pull(i, x, y, -1, -1, 1.4f); Pull(i, x, y, 1, -1, 1.4f); }
        for (int y = h - 1; y >= 0; y--) for (int x = w - 1; x >= 0; x--) { int i = y * w + x; Pull(i, x, y, 1, 0, 1); Pull(i, x, y, 0, 1, 1); Pull(i, x, y, 1, 1, 1.4f); Pull(i, x, y, -1, 1, 1.4f); }
        return d;
    }

    private static IEnumerable<(P2, double)> Outline(ViewFrame v)
    {
        var c = v.Camera;
        for (int y = 1; y < c.Height - 1; y++)
            for (int x = 1; x < c.Width - 1; x++)
            {
                int i = y * c.Width + x;
                if (v.Class[i] is not (Classes.Building or Classes.Tree or Classes.Road or Classes.Pole) || !float.IsFinite(v.Depth[i])) continue;
                bool edge = false;
                foreach (int o in new[] { -1, 1, -c.Width, c.Width })
                    edge |= v.Class[i + o] == Classes.None || v.Class[i] != Classes.Tree && v.Class[i + o] != v.Class[i] && !(v.Depth[i + o] < v.Depth[i]) || v.Depth[i + o] > v.Depth[i] * 1.3f + 2;
                if (!edge) continue;
                var ray = c.Ray(x + 0.5, y + 0.5);
                yield return (c.At + new P2(ray.X, ray.Y) * v.Depth[i], c.Z + ray.Z * v.Depth[i]);
            }
    }

    private double Cost(Camera c)
    {
        double sum = 0;
        int n = 0;
        foreach (var (p, z) in _points)
        {
            var (x, y, depth) = c.Project(p, z);
            if (depth < 0.5 || x >= 0 && y >= 0 && x < Width && y < Height && _hidden[(int)y * Width + (int)x]) continue;
            n++;
            sum += x < 0 || y < 0 || x >= Width || y >= Height ? 4 : Math.Min(6, _distance[(int)y * Width + (int)x]);
        }
        return n < 60 ? 99 : sum / n;
    }

    private PoseError Align()
    {
        double before = Cost(Stated);
        double[] best = new double[6];
        double top = Penalised(best);
        double Penalised(double[] k) => Cost(Moved(k[0], k[1], k[2], k[3], k[4], k[5])) + 0.01 * (k[0] * k[0] + k[1] * k[1]) / 4 + 0.02 * k[2] * k[2] + 0.004 * k[3] * k[3] + 0.01 * k[4] * k[4] + 0.02 * k[5] * k[5];
        for (double h = -12; h <= 12; h += 1)
            for (double p = -4; p <= 4; p += 1)
                if (Penalised([0, 0, 0, h, p, 0]) is var t && t < top) (top, best) = (t, [0, 0, 0, h, p, 0]);
        double[] step = [3, 3, 0.8, 1, 1, 1];
        for (int round = 0; round < 60 && step[3] > 0.02; round++)
        {
            bool moved = false;
            for (int i = 0; i < 6; i++)
                foreach (int sign in new[] { -1, 1 })
                {
                    var k = (double[])best.Clone();
                    k[i] += sign * step[i];
                    if (Penalised(k) is var t && t < top - 1e-6) (top, best, moved) = (t, k, true);
                }
            if (!moved) for (int i = 0; i < 6; i++) step[i] /= 2;
        }
        double residual = Cost(Moved(best[0], best[1], best[2], best[3], best[4], best[5]));
        double wrong = new[] { -25.0, 25, -40, 40 }.Select(h => Cost(Moved(best[0], best[1], best[2], best[3] + h * Stated.Hfov / 65, best[4], best[5]))).Where(k => k < 90).DefaultIfEmpty(0).Average();
        return new PoseError(best[0], best[1], best[2], best[3], best[4], best[5], residual, before, _points.Length > 150 && residual < 2.2 && residual < 0.75 * wrong);
    }
}
