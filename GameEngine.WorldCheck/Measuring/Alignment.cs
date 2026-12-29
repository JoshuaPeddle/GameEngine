namespace GameEngine.WorldCheck.Measuring;

public readonly record struct Fit(P2 Shift, double Rotation, double Residual);

public static class Alignment
{
    // Moves the outline of one shape onto another. Edges that have no counterpart, such as an extension, lose their weight, so a
    // larger building is not mistaken for a shifted one.
    public static Fit Match(Polygon from, Polygon to)
    {
        var points = from.SampleEdge(0.5);
        if (points.Count > 400) points = [.. points.Where((_, i) => i % (points.Count / 400 + 1) == 0)];
        var pivot = from.Centroid;
        Fit best = default;
        double bestCost = double.MaxValue;
        var offset = to.Centroid - pivot;
        foreach (var start in new[] { default, offset })
        {
            double angle = 0;
            var shift = start;
            double cost = double.MaxValue, residual = 0;
            for (int pass = 0; pass < 30; pass++)
            {
                double scale = Math.Max(0.3, 2.0 * Math.Pow(0.8, pass));
                var rows = new List<double[]>(points.Count * 2);
                var values = new List<double>(points.Count * 2);
                var weights = new List<double>(points.Count * 2);
                double sin = Math.Sin(angle), cos = Math.Cos(angle);
                cost = 0;
                var distances = new List<double>(points.Count);
                foreach (var p in points)
                {
                    var r = p - pivot;
                    var turned = new P2(r.X * cos - r.Y * sin, r.X * sin + r.Y * cos);
                    var q = pivot + turned + shift;
                    var (near, d) = to.NearestEdge(q);
                    double w = 1 / (1 + d * d / (scale * scale));
                    cost += d * d / (0.25 + d * d);
                    distances.Add(d);
                    rows.Add([1, 0, -turned.Y]); values.Add(near.X - q.X); weights.Add(w);
                    rows.Add([0, 1, turned.X]); values.Add(near.Y - q.Y); weights.Add(w);
                }
                residual = Statistics.Median(distances);
                if (Statistics.LeastSquares(rows, values, weights) is not { } step) break;
                shift += new P2(step[0], step[1]);
                angle += step[2];
                if (pass > 12 && Math.Abs(step[0]) + Math.Abs(step[1]) < 0.002) break;
            }
            if (cost >= bestCost) continue;
            bestCost = cost;
            best = new Fit(shift, -angle * 180 / Math.PI, residual);
        }
        return best;
    }

    // Slides a footprint over a height picture until it covers what stands up best. Heights count up to the usual roof height, so
    // that a wall blurred over two samples still has its middle in the right place.
    public static (P2 Shift, double Sigma)? Slide(Polygon footprint, Func<P2, double> aboveGround, double height, double reach = 5)
    {
        var inner = Points(footprint, footprint.Bounds, true);
        var outer = Points(footprint, footprint.Bounds.Grow(2.5), false);
        if (inner.Count < 8 || outer.Count < 8) return null;
        double Contrast(P2 d)
        {
            double a = 0, b = 0;
            int n = 0, m = 0;
            foreach (var p in inner) if (aboveGround(p + d) is var z && double.IsFinite(z)) { a += Math.Clamp(z / height, 0, 1); n++; }
            foreach (var p in outer) if (aboveGround(p + d) is var z && double.IsFinite(z)) { b += Math.Clamp(z / height, 0, 1); m++; }
            return n < 5 || m < 5 ? double.MinValue : a / n - b / m;
        }
        P2 at = default;
        double top = Contrast(at);
        foreach (double step in new[] { 1.0, 0.25 })
        {
            var centre = at;
            double span = step >= 1 ? reach : 1;
            for (double y = -span; y <= span; y += step)
                for (double x = -span; x <= span; x += step)
                    if (centre + new P2(x, y) is var d && Contrast(d) is var c && c > top + 1e-9) (top, at) = (c, d);
        }
        if (top < 0.45 || Math.Abs(at.X) >= reach || Math.Abs(at.Y) >= reach) return null;
        double drop = Statistics.Median([top - Contrast(at + new P2(1, 0)), top - Contrast(at + new P2(-1, 0)), top - Contrast(at + new P2(0, 1)), top - Contrast(at + new P2(0, -1))]);
        return drop < 0.04 ? null : (at, Math.Clamp(0.05 / drop, 0.3, 2));
    }

    private static List<P2> Points(Polygon shape, Box box, bool inside)
    {
        double step = Math.Max(0.5, Math.Sqrt(box.Area / 700));
        var points = new List<P2>();
        for (double y = box.Y0 + step / 2; y < box.Y1; y += step)
            for (double x = box.X0 + step / 2; x < box.X1; x += step)
                if (new P2(x, y) is var p && shape.Contains(p) == inside && (inside || shape.NearestEdge(p).Distance is > 0.4 and < 2.5)) points.Add(p);
        return points;
    }
}
