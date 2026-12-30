using GameEngine.WorldCheck.Measuring;

namespace GameEngine.WorldCheck.Checks;

// Every map has its own small constant offset. It is measured over the whole layer, so that it is not reported as thousands of wrong
// places. It is only taken out of maps the game did not get its positions from, it stays visible in the scores, and when maps
// that do not depend on each other show the same offset, the report says that the game itself may be the one that is off.
public static class Registration
{
    public static void Estimate(CheckContext c)
    {
        var package = c.Package.First("buildings");
        foreach (var layer in c.Others("buildings").Where(l => l.Features.Count > 0 && package is not null && c.Independent(l, "position")))
        {
            var random = new Random(c.Options.Seed);
            var shifts = package!.Features.Where(f => f.Polygon is not null && c.Area.Contains(f.Centre)).OrderBy(_ => random.Next()).Take(1500)
                .AsParallel().AsOrdered().Select(f => Single(f, package, layer)).OfType<P2>().Take(500).ToArray();
            if (shifts.Length >= 12) Apply(c, layer, new P2(Statistics.Median(shifts.Select(s => s.X)), Statistics.Median(shifts.Select(s => s.Y))), shifts.Length);
        }
        foreach (var layer in c.Others("roads").Where(l => l.Features.Count > 0 && c.Independent(l, "position")))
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
            if (k is not null) Apply(c, layer, new P2(k[0], k[1]), values.Count);
        }
        // Roofs are looked up in height pictures. If those lie a little beside the game, every lookup has to follow, or walls read as slopes.
        foreach (var layer in c.Others("surface_height").Where(l => l.Raster?.Spacing <= 1.5 && package is not null))
        {
            var random = new Random(c.Options.Seed);
            var shifts = package!.Features.Where(f => f.Polygon is { Area: > 60 } && c.Area.Contains(f.Centre) && layer.Covers(f.Centre)).OrderBy(_ => random.Next()).Take(600)
                .AsParallel().AsOrdered().Select(f => Alignment.Slide(f.Polygon!, p => layer.Raster!.Sample(p) - c.Ground(f.Centre), Math.Max(2, f.Number("height", 5)))?.Shift).OfType<P2>().ToArray();
            if (shifts.Length < 20) continue;
            var shift = new P2(Statistics.Median(shifts.Select(s => s.X)), Statistics.Median(shifts.Select(s => s.Y)));
            if (shift.Length < 0.4) continue;
            c.RasterShift[layer.Id] = shift;
            c.Notes.Add(FormattableString.Invariant($"Buildings stand {shift.X:+0.00;-0.00} m east and {shift.Y:+0.00;-0.00} m north of the package in {layer.Id} ({shifts.Length} samples). Roofs were looked up there; the shift itself stays in the position scores."));
            if (c.Independent(layer, "position")) c.WholeShifts.Add((layer.Id, layer.Family, shift, shifts.Length));
        }
    }

    private static P2? Single(Feature f, Layer package, Layer layer)
    {
        var near = layer.Index.Query(f.Bounds.Grow(4)).Select(i => layer.Features[i]).Where(o => o.Polygon is not null).ToArray();
        if (near.Length != 1 || package.Index.Query(near[0].Bounds.Grow(4)).Count() != 1 || Math.Abs(Math.Log(near[0].Polygon!.Area / f.Polygon!.Area)) > 0.2) return null;
        var fit = Alignment.Match(f.Polygon, near[0].Polygon!);
        return fit.Residual < 0.6 && fit.Shift.Length < 6 ? fit.Shift : null;
    }

    private static void Apply(CheckContext c, Layer layer, P2 s, int samples)
    {
        if (s.Length < 0.1) return;
        c.WholeShifts.Add((layer.Id, layer.Family, s, samples));
        bool plausible = s.Length <= Math.Max(2 * layer.Accuracy, 0.5);
        c.Notes.Add(FormattableString.Invariant($"{layer.Id} as a whole lies {s.X:+0.00;-0.00} m east and {s.Y:+0.00;-0.00} m north of the package ({samples} samples). ") +
                    (plausible ? "That is within twice its stated accuracy, so single places are judged without it. The scores still contain it." : "That is more than its stated accuracy allows, so it was left in and shows up as an error."));
        if (plausible) c.Registration[layer.Id] = s;
    }

    // One finding for the whole map, when at least two maps of different origin put it in the same other place.
    public static Finding? WholeMap(CheckContext c)
    {
        var maps = c.WholeShifts.Where(s => s.Shift.Length >= 0.7).ToArray();
        foreach (var first in maps)
        {
            var same = maps.Where(m => (m.Shift - first.Shift).Length < 0.8).ToArray();
            if (same.Select(m => m.Family).Distinct().Count() < 2) continue;
            var by = new P2(Statistics.Median(same.Select(m => m.Shift.X)), Statistics.Median(same.Select(m => m.Shift.Y)));
            string names = string.Join(" and ", same.Select(m => m.Layer));
            return new Finding
            {
                Theme = "map", Quantity = "position", Subject = "map", Kind = "whole map", X = Math.Round(c.Area.Centre.X), Y = Math.Round(c.Area.Centre.Y), Problem = "shifted", Error = Math.Round(by.Length, 2), Independent = true, Cause = Cause.Data, Confidence = 0.9,
                Evidence = string.Join(", ", same.Select(m => m.Layer)), Notice = 0.1, GameValue = "0", RealValue = FormattableString.Invariant($"{by.X:+0.0;-0.0;0.0} east, {by.Y:+0.0;-0.0;0.0} north"),
                What = FormattableString.Invariant($"the whole game lies {by.Length:0.0} m away from {names} ({by.X:+0.0;-0.0;0.0} m east, {by.Y:+0.0;-0.0;0.0} m north), which come from different origins"),
                Reason = "Either the game's map is shifted, or its data and this evidence use different datums, such as NAD83 and WGS84. It does not show while driving, but it matters for lining up photos and new data."
            };
        }
        return null;
    }
}
