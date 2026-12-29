using GameEngine.WorldCheck.Measuring;

namespace GameEngine.WorldCheck.Checks;

// Every map has its own small constant offset. It is measured over the whole layer first, so that it is not reported as
// thousands of wrong places.
public static class Registration
{
    public static void Estimate(CheckContext c)
    {
        var package = c.Package.First("buildings");
        foreach (var layer in c.Others("buildings").Where(l => l.Features.Count > 0 && package is not null))
        {
            var random = new Random(c.Options.Seed);
            var shifts = package!.Features.Where(f => f.Polygon is not null && c.Area.Contains(f.Centre)).OrderBy(_ => random.Next()).Take(1500)
                .AsParallel().AsOrdered().Select(f => Single(f, package, layer)).OfType<P2>().Take(500).ToArray();
            Apply(c, layer, shifts.Length < 12 ? null : new P2(Statistics.Median(shifts.Select(s => s.X)), Statistics.Median(shifts.Select(s => s.Y))), shifts.Length);
        }
        foreach (var layer in c.Others("roads").Where(l => l.Features.Count > 0))
        {
            var net = new RoadNet(layer);
            var rows = new List<double[]>();
            var values = new List<double>();
            foreach (var s in c.Net.Roads.Where(r => r.Driven).SelectMany(r => Lines.Stations(r.Line, 60, 15)).Where(s => c.Area.Contains(s.Point)).Take(4000))
                if (net.Nearest(s.Point, 10, along: s.Direction, maxAngle: 10) is { } hit)
                {
                    var n = s.Direction.Right;
                    rows.Add([n.X, n.Y]);
                    values.Add((hit.Point - s.Point).Dot(n));
                }
            double[]? k = null;
            var weights = Enumerable.Repeat(1.0, values.Count).ToArray();
            for (int pass = 0; pass < 8 && values.Count >= 30; pass++)
            {
                k = Statistics.LeastSquares(rows, values, weights);
                if (k is null) break;
                for (int i = 0; i < weights.Length; i++) weights[i] = 1 / (1 + Math.Pow((values[i] - rows[i][0] * k[0] - rows[i][1] * k[1]) / 0.5, 2));
            }
            Apply(c, layer, k is null ? null : new P2(k[0], k[1]), values.Count);
        }
    }

    private static P2? Single(Feature f, Layer package, Layer layer)
    {
        var near = layer.Index.Query(f.Bounds.Grow(4)).Select(i => layer.Features[i]).Where(o => o.Polygon is not null).ToArray();
        if (near.Length != 1 || package.Index.Query(near[0].Bounds.Grow(4)).Count() != 1 || Math.Abs(Math.Log(near[0].Polygon!.Area / f.Polygon!.Area)) > 0.2) return null;
        var fit = Alignment.Match(f.Polygon, near[0].Polygon!);
        return fit.Residual < 0.6 && fit.Shift.Length < 6 ? fit.Shift : null;
    }

    private static void Apply(CheckContext c, Layer layer, P2? shift, int samples)
    {
        if (shift is not { } s || s.Length < 0.1) return;
        bool plausible = s.Length <= Math.Max(2 * layer.Accuracy, 0.5);
        c.Notes.Add(FormattableString.Invariant($"{layer.Id} as a whole lies {s.X:+0.00;-0.00} m east and {s.Y:+0.00;-0.00} m north of the package ({samples} samples). ") +
                    (plausible ? "That is within its stated accuracy, so it was taken out before comparing." : "That is more than its stated accuracy allows, so it was left in and shows up as an error."));
        if (plausible) c.Registration[layer.Id] = s;
    }
}
