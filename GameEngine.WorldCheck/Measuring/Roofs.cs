namespace GameEngine.WorldCheck.Measuring;

public sealed record RoofShape(string Shape, double Top, double Rise, double Ridge, double Sigma, double Gain, int Points, double Residual = 0);

public static class Roofs
{
    // Fits simple roof shapes to heights inside a footprint. Low roofs are kept apart from flat ones by how much of the height
    // variation a shape explains, not by the size of the variation, because a fixed limit calls every gentle gable flat.
    public static RoofShape? Fit(Polygon footprint, Func<P2, double> height, double spacing, double inset = 0.9)
    {
        var rect = footprint.MinimumRect();
        if (rect.Width < 3) return null;
        double step = Math.Max(spacing, Math.Sqrt(footprint.Area / 600));
        var points = new List<(double U, double V, double Edge, double Z)>();
        for (double u = -rect.Length / 2 + step / 2; u < rect.Length / 2; u += step)
            for (double v = -rect.Width / 2 + step / 2; v < rect.Width / 2; v += step)
            {
                var p = rect.Centre + rect.Axis * u + rect.Axis.Right * v;
                if (!footprint.Contains(p)) continue;
                double edge = footprint.NearestEdge(p).Distance;
                if (edge >= inset && height(p) is var z && double.IsFinite(z)) points.Add((u, v, edge, z));
            }
        if (points.Count < 12) return null;
        double middle = Statistics.Median(points.Select(p => p.Z)), spread = Math.Max(0.4, Statistics.Spread([.. points.Select(p => p.Z)]));
        points.RemoveAll(p => Math.Abs(p.Z - middle) > 4 * spread);
        if (points.Count < 12) return null;

        double halfV = rect.Width / 2, halfU = rect.Length / 2;
        // Ridges are often not in the middle, because an outline includes a porch or a lower wing on one side.
        var shapes = new List<(string Shape, double Ridge, double Off, Func<(double U, double V, double Edge, double Z), double[]> Row)>
        {
            ("flat", 0, 0, _ => [1]), ("shed", 0, 0, p => [1, p.V, p.U]), ("hip", 0, 0, p => [1, Math.Min(halfV - Math.Abs(p.V), halfU - Math.Abs(p.U))]), ("hip", 0, 0, p => [1, p.Edge])
        };
        foreach (double off in new[] { 0, -0.15, 0.15, -0.3, 0.3, -0.45, 0.45 })
        {
            shapes.Add(("gable", 0, off, p => [1, Math.Abs(p.V - off * halfV), p.V]));
            shapes.Add(("gable", 90, off, p => [1, Math.Abs(p.U - off * halfU), p.U]));
        }
        var fits = shapes.Select(s => (s.Shape, s.Ridge, s.Off, Result: Robust(points, s.Row))).ToArray();
        double flat = Math.Max(fits[0].Result.Error, 0.02);
        var best = fits.Skip(1).Where(f => f.Result.K is { } k && Plausible(f.Shape, k)).OrderBy(f => f.Result.Error * (f.Shape == "shed" ? 1.1 : f.Shape == "hip" ? 1.03 : 1 + 0.08 * Math.Abs(f.Off))).FirstOrDefault();
        double ridge = rect.Axis.Bearing;
        var heights = points.Select(p => p.Z).ToArray();
        double noise = fits.Min(f => Math.Max(f.Result.Error, 0.02));
        if (best.Shape is null) return new RoofShape("flat", Statistics.Median(heights), 0, ridge % 180, Math.Max(0.05, noise), 0, points.Count, noise);

        double gain = 1 - best.Result.Error * best.Result.Error / (flat * flat);
        var c = best.Result.K!;
        double rise = best.Shape switch
        {
            "gable" => -c[1] * (best.Ridge == 0 ? halfV : halfU) * (1 + Math.Abs(best.Off)),
            "shed" => Math.Abs(c[1]) * rect.Width + Math.Abs(c[2]) * rect.Length,
            _ => c[1] * Math.Min(halfV, points.Max(p => p.Edge) + 0.3)
        };
        // The points stop short of the walls, so the full rise is larger than what they show, but not by more than that strip explains.
        rise = Math.Min(rise, 1.25 * (Statistics.Quantile(heights, 0.98) - Statistics.Quantile(heights, 0.02)) * halfV / Math.Max(1, halfV - inset));
        double sigma = best.Result.Error * 3 / Math.Sqrt(points.Count) + 0.05;
        if (best.Result.Error > 0.12 + 0.12 * rect.Width / 8 + 0.1 * rise || rise > 0.62 * rect.Width) return new RoofShape("unclear", Statistics.Quantile(heights, 0.9), 0, ridge % 180, Math.Max(0.3, best.Result.Error), gain, points.Count, best.Result.Error);
        if (gain < 0.45 || rise < 0.25) return new RoofShape(gain > 0.3 && rise > 0.25 ? "unclear" : "flat", Statistics.Median(heights), Math.Max(0, gain < 0.3 ? 0 : rise), ridge % 180, Math.Max(0.05, noise), gain, points.Count, best.Result.Error);
        double top = best.Shape is "gable" ? c[0] + c[2] * best.Off * (best.Ridge == 0 ? halfV : halfU) : best.Shape == "hip" ? c[0] + c[1] * Math.Min(halfV, points.Max(p => p.Edge) + 0.3) : Statistics.Quantile(heights, 0.98);
        return new RoofShape(best.Shape, top, rise, (ridge + best.Ridge) % 180, sigma, gain, points.Count, best.Result.Error);
    }

    private static bool Plausible(string shape, double[] k) => shape switch
    {
        "gable" => k[1] is < -0.04 and > -1.6 && Math.Abs(k[2]) < 0.35 * Math.Abs(k[1]),
        "hip" => k[1] is > 0.04 and < 1.6,
        _ => Math.Sqrt(k[1] * k[1] + k[2] * k[2]) is > 0.03 and < 1
    };

    private static (double[]? K, double Error) Robust(List<(double U, double V, double Edge, double Z)> points, Func<(double U, double V, double Edge, double Z), double[]> row)
    {
        var rows = points.Select(row).ToArray();
        var values = points.Select(p => p.Z).ToArray();
        var weights = Enumerable.Repeat(1.0, values.Length).ToArray();
        var residuals = new double[rows.Length];
        double[]? k = null;
        double error = double.MaxValue;
        for (int pass = 0; pass < 4; pass++)
        {
            k = Statistics.LeastSquares(rows, values, weights);
            if (k is null) return (null, double.MaxValue);
            for (int i = 0; i < rows.Length; i++)
            {
                double fitted = 0;
                for (int j = 0; j < k.Length; j++) fitted += rows[i][j] * k[j];
                residuals[i] = values[i] - fitted;
            }
            double s = Math.Max(0.03, Statistics.Spread(residuals)), sum = 0;
            foreach (double r in residuals)
            {
                double cut = Math.Min(Math.Abs(r), 3 * s);
                sum += cut * cut;
            }
            error = Math.Sqrt(sum / residuals.Length);
            for (int i = 0; i < weights.Length; i++) weights[i] = Math.Abs(residuals[i]) < 3 * s ? 1 : 0.01;
        }
        return (k, error);
    }
}
