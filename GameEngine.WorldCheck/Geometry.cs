namespace GameEngine.WorldCheck;

public readonly record struct P2(double X, double Y)
{
    public static P2 operator +(P2 a, P2 b) => new(a.X + b.X, a.Y + b.Y);
    public static P2 operator -(P2 a, P2 b) => new(a.X - b.X, a.Y - b.Y);
    public static P2 operator *(P2 a, double k) => new(a.X * k, a.Y * k);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public double Dot(P2 b) => X * b.X + Y * b.Y;
    public double Cross(P2 b) => X * b.Y - Y * b.X;
    public P2 Unit => Length is > 1e-12 and var l ? new P2(X / l, Y / l) : new P2(1, 0);
    public P2 Right => new(Y, -X);
    public double Bearing => (Math.Atan2(X, Y) * 180 / Math.PI + 360) % 360;
    public override string ToString() => FormattableString.Invariant($"({X}, {Y})");
    public static P2 FromBearing(double degrees) => new(Math.Sin(degrees * Math.PI / 180), Math.Cos(degrees * Math.PI / 180));
}

public readonly record struct Box(double X0, double Y0, double X1, double Y1)
{
    public static readonly Box Empty = new(double.MaxValue, double.MaxValue, double.MinValue, double.MinValue);
    public double Width => X1 - X0;
    public double Height => Y1 - Y0;
    public double Area => Math.Max(0, Width) * Math.Max(0, Height);
    public P2 Centre => new((X0 + X1) / 2, (Y0 + Y1) / 2);
    public Box Grow(double m) => new(X0 - m, Y0 - m, X1 + m, Y1 + m);
    public Box Include(P2 p) => new(Math.Min(X0, p.X), Math.Min(Y0, p.Y), Math.Max(X1, p.X), Math.Max(Y1, p.Y));
    public bool Contains(P2 p) => p.X >= X0 && p.X <= X1 && p.Y >= Y0 && p.Y <= Y1;
    public bool Overlaps(Box b) => X0 <= b.X1 && b.X0 <= X1 && Y0 <= b.Y1 && b.Y0 <= Y1;
    public static Box Of(IEnumerable<P2> points) => points.Aggregate(Empty, (b, p) => b.Include(p));
    public static Box Around(P2 c, double half) => new(c.X - half, c.Y - half, c.X + half, c.Y + half);
}

public sealed class Polygon
{
    public Polygon(IReadOnlyList<P2[]> rings)
    {
        Rings = rings;
        Bounds = Box.Of(rings.Count > 0 ? rings[0] : []);
        double area = 0, cx = 0, cy = 0;
        for (int k = 0; k < rings.Count; k++)
        {
            var (a, x, y) = Moments(rings[k]);
            double sign = (k == 0 ? 1 : -1) * Math.Sign(a);
            (area, cx, cy) = (area + sign * a, cx + sign * x, cy + sign * y);
        }
        Area = Math.Abs(area);
        Centroid = Math.Abs(area) > 1e-9 ? new P2(cx / area, cy / area) + Origin : Bounds.Centre;
    }

    public IReadOnlyList<P2[]> Rings { get; }
    public Box Bounds { get; }
    public double Area { get; }
    public P2 Centroid { get; }
    private P2 Origin => Rings[0][0];

    private (double Area, double X, double Y) Moments(P2[] ring)
    {
        double a = 0, x = 0, y = 0;
        for (int i = 0; i < ring.Length; i++)
        {
            P2 p = ring[i] - Origin, q = ring[(i + 1) % ring.Length] - Origin;
            double c = p.Cross(q);
            (a, x, y) = (a + c / 2, x + (p.X + q.X) * c / 6, y + (p.Y + q.Y) * c / 6);
        }
        return (a, x, y);
    }

    public bool Contains(P2 p)
    {
        if (!Bounds.Contains(p)) return false;
        bool inside = false;
        for (int k = 0; k < Rings.Count; k++)
        {
            var ring = Rings[k];
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                if (ring[i].Y > p.Y != ring[j].Y > p.Y && p.X < (ring[j].X - ring[i].X) * (p.Y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X)
                    inside = !inside;
        }
        return inside;
    }

    public (P2 Point, double Distance) NearestEdge(P2 p)
    {
        var best = (Point: p, Distance: double.MaxValue);
        foreach (var ring in Rings)
            for (int i = 0; i < ring.Length; i++)
            {
                var q = Lines.Nearest(p, ring[i], ring[(i + 1) % ring.Length]);
                double d = (q - p).Length;
                if (d < best.Distance) best = (q, d);
            }
        return best;
    }

    public List<P2> SampleEdge(double step)
    {
        var points = new List<P2>();
        foreach (var ring in Rings)
            for (int i = 0; i < ring.Length; i++)
            {
                P2 a = ring[i], b = ring[(i + 1) % ring.Length];
                int n = Math.Max(1, (int)Math.Round((b - a).Length / step));
                for (int k = 0; k < n; k++) points.Add(a + (b - a) * ((k + 0.5) / n));
            }
        return points;
    }

    public Polygon Transform(Func<P2, P2> f) => new([.. Rings.Select(r => r.Select(f).ToArray())]);

    public OrientedRect MinimumRect()
    {
        var hull = Hull(Rings[0]);
        OrientedRect best = default;
        double bestArea = double.MaxValue;
        for (int i = 0; i < hull.Count; i++)
        {
            var u = (hull[(i + 1) % hull.Count] - hull[i]).Unit;
            double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue;
            foreach (var p in hull)
            {
                double a = p.Dot(u), b = p.Dot(u.Right);
                (u0, u1, v0, v1) = (Math.Min(u0, a), Math.Max(u1, a), Math.Min(v0, b), Math.Max(v1, b));
            }
            double area = (u1 - u0) * (v1 - v0);
            if (area >= bestArea) continue;
            bestArea = area;
            var centre = u * ((u0 + u1) / 2) + u.Right * ((v0 + v1) / 2);
            best = u1 - u0 >= v1 - v0 ? new(centre, u, u1 - u0, v1 - v0) : new(centre, u.Right, v1 - v0, u1 - u0);
        }
        return best;
    }

    private static List<P2> Hull(P2[] points)
    {
        var sorted = points.Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        if (sorted.Count < 3) return sorted;
        List<P2> Half(IEnumerable<P2> source)
        {
            var h = new List<P2>();
            foreach (var p in source)
            {
                while (h.Count > 1 && (h[^1] - h[^2]).Cross(p - h[^1]) <= 0) h.RemoveAt(h.Count - 1);
                h.Add(p);
            }
            h.RemoveAt(h.Count - 1);
            return h;
        }
        return [.. Half(sorted), .. Half(Enumerable.Reverse(sorted))];
    }
}

public readonly record struct OrientedRect(P2 Centre, P2 Axis, double Length, double Width);

public readonly record struct Station(P2 Point, P2 Direction, double Along);

public static class Lines
{
    public static P2 Nearest(P2 p, P2 a, P2 b)
    {
        var d = b - a;
        double l = d.Dot(d);
        return l < 1e-12 ? a : a + d * Math.Clamp((p - a).Dot(d) / l, 0, 1);
    }

    public static double Length(IReadOnlyList<P2> line)
    {
        double sum = 0;
        for (int i = 1; i < line.Count; i++) sum += (line[i] - line[i - 1]).Length;
        return sum;
    }

    public static List<Station> Stations(IReadOnlyList<P2> line, double step, double skipEnds = 0)
    {
        double length = Length(line), usable = length - 2 * skipEnds;
        var result = new List<Station>();
        if (usable <= 0) return result;
        int count = Math.Max(1, (int)(usable / step));
        double gap = usable / count, next = skipEnds + gap / 2, along = 0;
        for (int i = 1; i < line.Count && result.Count < count; i++)
        {
            var d = line[i] - line[i - 1];
            double l = d.Length;
            while (l > 1e-9 && next <= along + l && result.Count < count)
            {
                result.Add(new Station(line[i - 1] + d * ((next - along) / l), d.Unit, next));
                next += gap;
            }
            along += l;
        }
        return result;
    }

    public static double AngleBetween(double a, double b, double period)
    {
        double d = Math.Abs(a - b) % period;
        return Math.Min(d, period - d);
    }
}

public sealed class SpatialIndex
{
    private readonly Dictionary<(int, int), List<int>> _cells = [];
    private readonly Box[] _boxes;
    private readonly double _cell;
    // A box over very many cells is kept apart and always looked at, or one absurd width would fill the memory.
    private readonly List<int> _large = [];
    private const double Many = 4096;

    public SpatialIndex(IEnumerable<Box> boxes, double cell = 40)
    {
        (_boxes, _cell) = ([.. boxes], cell);
        for (int i = 0; i < _boxes.Length; i++)
            if (Count(_boxes[i]) > Many) _large.Add(i);
            else foreach (var key in Cells(_boxes[i])) (_cells.TryGetValue(key, out var list) ? list : _cells[key] = []).Add(i);
    }

    private double Count(Box b) => b.X1 < b.X0 || b.Y1 < b.Y0 ? 0 : (b.Width / _cell + 1) * (b.Height / _cell + 1);

    private IEnumerable<(int, int)> Cells(Box b)
    {
        for (int y = (int)Math.Floor(b.Y0 / _cell); y <= (int)Math.Floor(b.Y1 / _cell); y++)
            for (int x = (int)Math.Floor(b.X0 / _cell); x <= (int)Math.Floor(b.X1 / _cell); x++)
                yield return (x, y);
    }

    public IEnumerable<int> Query(Box box)
    {
        if (Count(box) > Many)
        {
            for (int i = 0; i < _boxes.Length; i++) if (_boxes[i].Overlaps(box)) yield return i;
            yield break;
        }
        foreach (int i in _large) if (_boxes[i].Overlaps(box)) yield return i;
        int x0 = (int)Math.Floor(box.X0 / _cell), x1 = (int)Math.Floor(box.X1 / _cell), y0 = (int)Math.Floor(box.Y0 / _cell), y1 = (int)Math.Floor(box.Y1 / _cell);
        // Within one cell nothing can be met twice, and that is nearly every question.
        var seen = x0 == x1 && y0 == y1 ? null : new HashSet<int>();
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                if (_cells.TryGetValue((x, y), out var list))
                    foreach (int i in list)
                        if (_boxes[i].Overlaps(box) && seen?.Add(i) != false) yield return i;
    }
}

public sealed class Mask(P2 northWest, double step, int width, int height)
{
    public readonly bool[] Cells = new bool[width * height];
    public int Width => width;
    public int Height => height;
    public double Step => step;
    public P2 At(int col, int row) => new(northWest.X + (col + 0.5) * step, northWest.Y - (row + 0.5) * step);
    public double Area => Cells.Count(c => c) * step * step;

    public static Mask Over(Box box, double step) =>
        new(new P2(box.X0, box.Y1), step, Math.Max(1, (int)Math.Ceiling(box.Width / step)), Math.Max(1, (int)Math.Ceiling(box.Height / step)));

    public Mask Like() => new(northWest, step, width, height);

    public Mask Fill(Polygon polygon)
    {
        Span<double> cuts = stackalloc double[256];
        for (int row = 0; row < height; row++)
        {
            double y = northWest.Y - (row + 0.5) * step;
            if (y < polygon.Bounds.Y0 || y > polygon.Bounds.Y1) continue;
            int n = 0;
            foreach (var ring in polygon.Rings)
                for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
                    if (ring[i].Y > y != ring[j].Y > y && n < cuts.Length)
                        cuts[n++] = (ring[j].X - ring[i].X) * (y - ring[i].Y) / (ring[j].Y - ring[i].Y) + ring[i].X;
            cuts[..n].Sort();
            for (int k = 0; k + 1 < n; k += 2)
            {
                int from = Math.Max(0, (int)Math.Ceiling((cuts[k] - northWest.X) / step - 0.5)), to = Math.Min(width - 1, (int)Math.Floor((cuts[k + 1] - northWest.X) / step - 0.5));
                for (int col = from; col <= to; col++) Cells[row * width + col] = true;
            }
        }
        return this;
    }

    public static double Overlap(Polygon a, Polygon b, double step = 0.25)
    {
        var box = new Box(Math.Max(a.Bounds.X0, b.Bounds.X0), Math.Max(a.Bounds.Y0, b.Bounds.Y0), Math.Min(a.Bounds.X1, b.Bounds.X1), Math.Min(a.Bounds.Y1, b.Bounds.Y1));
        if (box.Width <= 0 || box.Height <= 0) return 0;
        step = Math.Max(step, Math.Sqrt(box.Area / 40000));
        var ma = Over(box, step).Fill(a);
        var mb = Over(box, step).Fill(b);
        int n = 0;
        for (int i = 0; i < ma.Cells.Length; i++) if (ma.Cells[i] && mb.Cells[i]) n++;
        return n * step * step;
    }

    public List<List<int>> Blobs()
    {
        var seen = new bool[Cells.Length];
        var blobs = new List<List<int>>();
        var stack = new Stack<int>();
        for (int s = 0; s < Cells.Length; s++)
        {
            if (!Cells[s] || seen[s]) continue;
            var blob = new List<int>();
            seen[s] = true;
            stack.Push(s);
            while (stack.TryPop(out int i))
            {
                blob.Add(i);
                int c = i % width, r = i / width;
                void Visit(int col, int row)
                {
                    if (col < 0 || row < 0 || col >= width || row >= height) return;
                    int k = row * width + col;
                    if (!Cells[k] || seen[k]) return;
                    seen[k] = true;
                    stack.Push(k);
                }
                Visit(c - 1, r); Visit(c + 1, r); Visit(c, r - 1); Visit(c, r + 1);
            }
            blobs.Add(blob);
        }
        return blobs;
    }

    public Mask Erode(int radius) => Morph(radius, true);
    public Mask Dilate(int radius) => Morph(radius, false);

    private Mask Morph(int radius, bool all)
    {
        Mask Pass(Mask source, bool rows)
        {
            var result = Like();
            for (int r = 0; r < height; r++)
                for (int c = 0; c < width; c++)
                {
                    bool value = all;
                    for (int k = -radius; k <= radius && value == all; k++)
                    {
                        int col = rows ? c + k : c, row = rows ? r : r + k;
                        bool cell = col >= 0 && row >= 0 && col < width && row < height && source.Cells[row * width + col];
                        if (cell != all) value = !all;
                    }
                    result.Cells[r * width + c] = value;
                }
            return result;
        }
        return radius <= 0 ? this : Pass(Pass(this, true), false);
    }
}
