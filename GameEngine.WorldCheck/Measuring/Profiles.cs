namespace GameEngine.WorldCheck.Measuring;

public readonly record struct Edges(double Left, double Right, double Sigma, int Stations)
{
    public double Width => Right + Left;
    public double Offset => (Right - Left) / 2;
}

public static class Profiles
{
    public const double Reach = 16;

    // Edge positions where a yes or no surface around the centre line ends, as medians over all stations.
    public static Edges? Surface(IReadOnlyList<Station> stations, Func<P2, bool?> paved, double step)
    {
        var lefts = new List<double>();
        var rights = new List<double>();
        foreach (var s in stations)
        {
            double? Side(double sign)
            {
                double last = 0;
                for (double o = step / 2; o < Reach; o += step)
                {
                    if (paved(s.Point + s.Direction.Right * (sign * o)) is not { } yes) return null;
                    if (yes) last = o + step / 2;
                    else if (o - last > 0.6) return last;
                }
                return null;
            }
            if (Side(-1) is { } l && Side(1) is { } r && l + r > 1) { lefts.Add(l); rights.Add(r); }
        }
        if (lefts.Count < Math.Max(3, stations.Count / 4)) return null;
        double error = Statistics.MedianError([.. lefts.Zip(rights, (l, r) => l + r)], step / 2);
        return new Edges(Statistics.Median(lefts), Statistics.Median(rights), error, lefts.Count);
    }

    // Finds the band around the centre line that differs most from its surroundings in a picture, using the middle value over all
    // stations so that cars, trees and driveways do not decide.
    public static Edges? Contrast(IReadOnlyList<Station> stations, Raster picture, double step = 0.25)
    {
        if (stations.Count < 6) return null;
        var all = Band(stations, picture, step);
        if (all is null) return null;
        var halves = new[] { 0, 1, 2 }.Select(k => Band([.. stations.Where((_, i) => i % 3 != k)], picture, step)).ToArray();
        if (halves.Any(h => h is null)) return null;
        double sigma = Math.Max(picture.Spacing * 0.4, Statistics.Quantile(halves.Select(h => Math.Abs(h!.Value.Width - all.Value.Width)), 1) * 1.4);
        return all.Value with { Sigma = sigma };
    }

    private static Edges? Band(IReadOnlyList<Station> stations, Raster picture, double step)
    {
        const double Half = 12;
        int n = (int)(2 * Half / step) + 1;
        var profile = new double[n];
        for (int i = 0; i < n; i++)
        {
            double o = -Half + i * step;
            profile[i] = Statistics.Median(stations.Select(s => picture.Sample(s.Point + s.Direction.Right * o)));
            if (!double.IsFinite(profile[i])) return null;
        }
        var sum = new double[n + 1];
        var square = new double[n + 1];
        for (int i = 0; i < n; i++) (sum[i + 1], square[i + 1]) = (sum[i] + profile[i], square[i] + profile[i] * profile[i]);
        double Cost(int a, int b) => a >= b ? 0 : square[b] - square[a] - (sum[b] - sum[a]) * (sum[b] - sum[a]) / (b - a);
        int mid = n / 2, flank = (int)(3 / step);
        double best = double.MaxValue, total = Cost(0, n);
        (int L, int R) at = (0, 0);
        for (int l = mid - (int)(9 / step); l <= mid - (int)(1.2 / step); l++)
            for (int r = mid + (int)(1.2 / step); r <= mid + (int)(9 / step); r++)
            {
                int lo = Math.Max(0, l - flank), hi = Math.Min(n, r + flank);
                double inside = (sum[r] - sum[l]) / (r - l), left = (sum[l] - sum[lo]) / Math.Max(1, l - lo), right = (sum[hi] - sum[r]) / Math.Max(1, hi - r);
                if (Math.Sign(inside - left) != Math.Sign(inside - right)) continue;
                double cost = (Cost(lo, l) + Cost(l, r) + Cost(r, hi)) / (hi - lo) - 0.25 * Math.Min(Math.Pow(inside - left, 2), Math.Pow(inside - right, 2));
                if (cost < best) (best, at) = (cost, (l, r));
            }
        if (at.R == 0 || total <= 0) return null;
        double contrast = Math.Abs((sum[at.R] - sum[at.L]) / (at.R - at.L) - (sum[Math.Min(n, at.R + flank)] - sum[at.R]) / Math.Max(1, Math.Min(n, at.R + flank) - at.R));
        double inner = Math.Sqrt(Cost(at.L, at.R) / (at.R - at.L));
        if (contrast < 2.5 * inner + 1e-9) return null;
        return new Edges((mid - at.L + 0.5) * step, (at.R - mid - 0.5) * step, step, stations.Count);
    }

    // Finds the road bed in a height picture: the widest crowned or tilted band that is smooth to two centimetres and ends in a
    // break on both sides. If the ground rises at both edges they are kerbs or gutters, and the band is the paved width itself;
    // if it falls away it includes gravel shoulders, and the pavement can only be narrower.
    public static RoadBed? Bed(IReadOnlyList<Station> stations, Raster ground)
    {
        if (stations.Count < 8 || Band(stations, ground) is not { } all) return null;
        var parts = new[] { stations.Take(stations.Count / 2).ToArray(), stations.Skip(stations.Count / 2).ToArray() }.Select(h => Band(h, ground)).ToArray();
        if (parts.Any(p => p is null)) return null;
        double centre = parts.Max(p => Math.Abs(p!.Value.Edges.Offset - all.Edges.Offset)), width = parts.Max(p => Math.Abs(p!.Value.Edges.Width - all.Edges.Width));
        return centre > 1.2 || width > 2 ? null : new RoadBed(all.Edges with { Sigma = Math.Sqrt(1 + width * width / 2) }, all.Kerbed && parts.All(p => p!.Value.Kerbed), Math.Sqrt(0.16 + centre * centre / 2));
    }

    private static (Edges Edges, bool Kerbed)? Band(IReadOnlyList<Station> stations, Raster ground)
    {
        const double Step = 0.5, Half = 17;
        int n = (int)(2 * Half / Step) + 1;
        double O(int i) => -Half + i * Step;
        var lines = stations.Select(s => Enumerable.Range(0, n).Select(i => ground.Sample(s.Point + s.Direction.Right * O(i))).ToArray()).Where(z => z.All(double.IsFinite)).ToArray();
        if (lines.Length < 4) return null;
        foreach (var z in lines) { double level = z[(n / 2 - 6)..(n / 2 + 7)].Average(); for (int i = 0; i < n; i++) z[i] -= level; }
        var profile = Enumerable.Range(0, n).Select(i => Statistics.Median(lines.Select(z => z[i]))).ToArray();

        // How far the middle profile can be trusted. The noise is read within each line, from how much a sample differs from those a metre
        // to both sides, because differences between lines are mostly the street itself changing along its way.
        double noise = 1.2533 / Math.Sqrt(lines.Length) * Statistics.Median(lines.Select(z => 1.4826 * Statistics.Median(Enumerable.Range(2, n - 4).Select(i => Math.Abs(z[i - 2] - 2 * z[i] + z[i + 2]) / 2.449))));
        if (noise > 0.012) return null;
        double rough = Math.Max(0.015, 1.5 * noise), sharp = Math.Max(0.05, 4 * noise);
        double best = double.MaxValue;
        (int L, int R, double[] K, double Peak) at = default;
        for (int l = 2; l < n - 12; l++)
            for (int r = l + (int)(4.5 / Step); r < Math.Min(n - 2, l + (int)(20 / Step)); r++)
            {
                double middle = (O(l) + O(r)) / 2;
                if (Math.Abs(middle) > 7 || O(l) > -0.5 || O(r) < 0.5) continue;
                for (double shift = -2; shift <= 2; shift++)
                {
                    double peak = middle + shift;
                    if (Crowned(profile, l, r, peak, Step, Half) is not { } k || k.C > 0.004 || k.C < -0.06 || Math.Abs(k.B) > 0.06) continue;
                    double cost = rough * rough * (n - (r - l + 1)) + Math.Abs(shift) * 1e-5;
                    for (int i = l; i <= r && cost < best; i++) cost += Math.Pow(profile[i] - k.A - k.B * O(i) - k.C * Math.Abs(O(i) - peak), 2);
                    if (cost < best) (best, at) = (cost, (l, r, [k.A, k.B, k.C], peak));
                }
            }
        if (at.K is null) return null;
        double Beyond(int i) => i < 0 || i >= n ? 0 : profile[i] - at.K[0] - at.K[1] * O(i) - at.K[2] * Math.Abs(O(i) - at.Peak);
        double left = Beyond(at.L - 3), right = Beyond(at.R + 3);
        if (Math.Abs(left) < sharp || Math.Abs(right) < sharp) return null;
        if (left < 0 || right < 0) return (new Edges(-O(at.L) + Step / 2, O(at.R) + Step / 2, 0.5, lines.Length), false);
        // With kerbs the pavement ends in the gutter, the lowest point near each edge; the lawn behind it often carries on the slope.
        int l0 = at.L, r0 = at.R;
        double Tilted(int i) => profile[i] - at.K[1] * O(i);
        for (int i = Math.Max(0, at.L - 1); i <= at.L + 6; i++) if (Tilted(i) < Tilted(l0)) l0 = i;
        for (int i = Math.Min(n - 1, at.R + 1); i >= at.R - 6; i--) if (Tilted(i) < Tilted(r0)) r0 = i;
// Averaging over a square metre moves the lowest point inwards but leaves the steepest rise, the kerb itself, in place.
        double Kerb(int gutter, int way)
        {
            double Rise(int i) => i + way < 0 || i + way >= n ? double.MinValue : profile[i + way] - profile[i];
            int at = gutter;
            for (int k = 0; k < 3 && Rise(at + way) > Rise(at); k++) at += way;
            return Math.Abs(O(at) + way * Step / 2);
        }
        if (l0 < 1 || r0 > n - 2) return null;
        double kl = Kerb(l0, -1), kr = Kerb(r0, 1);
        return kl + kr < 4.5 ? null : (new Edges(kl, kr, 0.5, lines.Length), true);
    }

    // Least squares for level, tilt and crown over one stretch of the profile.
    private static (double A, double B, double C)? Crowned(double[] z, int l, int r, double peak, double step, double half)
    {
        double n = 0, x = 0, y = 0, xx = 0, xy = 0, yy = 0, v = 0, xv = 0, yv = 0;
        for (int i = l; i <= r; i++)
        {
            double o = i * step - half, c = Math.Abs(o - peak), h = z[i];
            (n, x, y, xx, xy, yy, v, xv, yv) = (n + 1, x + o, y + c, xx + o * o, xy + o * c, yy + c * c, v + h, xv + o * h, yv + c * h);
        }
        (double mx, double my, double mv) = (x / n, y / n, v / n);
        (xx, xy, yy, xv, yv) = (xx - n * mx * mx, xy - n * mx * my, yy - n * my * my, xv - n * mx * mv, yv - n * my * mv);
        double d = xx * yy - xy * xy;
        if (Math.Abs(d) < 1e-9) return null;
        double b = (xv * yy - yv * xy) / d, k = (yv * xx - xv * xy) / d;
        return (mv - b * mx - k * my, b, k);
    }
}

// Aside is how far beside the stored line it had to be looked for, 0 if the line itself lies on it.
public readonly record struct RoadBed(Edges Edges, bool Kerbed, double CentreSigma, double Aside = 0);
