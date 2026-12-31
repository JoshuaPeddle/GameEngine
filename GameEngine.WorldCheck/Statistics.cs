namespace GameEngine.WorldCheck;

public static class Statistics
{
    public static double Quantile(IEnumerable<double> values, double q)
    {
        var s = values.ToArray();
        int n = 0;
        foreach (double v in s) if (double.IsFinite(v)) s[n++] = v;
        if (n == 0) return double.NaN;
        Array.Sort(s, 0, n);
        double i = q * (n - 1);
        int k = (int)i;
        return k + 1 < n ? s[k] + (s[k + 1] - s[k]) * (i - k) : s[n - 1];
    }

    public static double Median(IEnumerable<double> values) => Quantile(values, 0.5);

    public static double Spread(IReadOnlyCollection<double> values)
    {
        double m = Median(values);
        return 1.4826 * Median(values.Select(v => Math.Abs(v - m)));
    }

    public static double MedianError(IReadOnlyCollection<double> values, double floor = 0)
    {
        int n = Math.Max(1, values.Count(double.IsFinite));
        return 1.2533 * Math.Max(n > 2 ? Spread(values) : 0, floor) / Math.Sqrt(n);
    }

    public static double NormalCdf(double z)
    {
        double t = 1 / (1 + 0.2316419 * Math.Abs(z));
        double tail = 0.3989422804 * Math.Exp(-z * z / 2) * t * (0.319381530 + t * (-0.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
        return z >= 0 ? 1 - tail : tail;
    }

    public static (double Low, double High) Wilson(double share, double n)
    {
        if (n <= 0) return (0, 1);
        const double Z = 1.96;
        double d = 1 + Z * Z / n, c = (share + Z * Z / (2 * n)) / d, h = Z / d * Math.Sqrt(Math.Max(0, share * (1 - share) / n + Z * Z / (4 * n * n)));
        return (Math.Max(0, c - h), Math.Min(1, c + h));
    }

    public static (double Low, double High) MedianInterval(IReadOnlyCollection<double> values)
    {
        var s = values.Where(double.IsFinite).Order().ToArray();
        if (s.Length == 0) return (double.NaN, double.NaN);
        double h = 0.98 * Math.Sqrt(s.Length);
        return (s[Math.Max(0, (int)Math.Floor(s.Length / 2.0 - h))], s[Math.Min(s.Length - 1, (int)Math.Ceiling(s.Length / 2.0 + h))]);
    }

    public static double[]? Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        for (int i = 0; i < n; i++)
        {
            int p = i;
            for (int r = i + 1; r < n; r++) if (Math.Abs(a[r, i]) > Math.Abs(a[p, i])) p = r;
            if (Math.Abs(a[p, i]) < 1e-12) return null;
            for (int c = 0; c < n; c++) (a[i, c], a[p, c]) = (a[p, c], a[i, c]);
            (b[i], b[p]) = (b[p], b[i]);
            for (int r = 0; r < n; r++)
            {
                if (r == i) continue;
                double f = a[r, i] / a[i, i];
                for (int c = i; c < n; c++) a[r, c] -= f * a[i, c];
                b[r] -= f * b[i];
            }
        }
        for (int i = 0; i < n; i++) b[i] /= a[i, i];
        return b;
    }

    public static double[]? LeastSquares(IReadOnlyList<double[]> rows, IReadOnlyList<double> values, IReadOnlyList<double>? weights = null)
    {
        if (rows.Count == 0) return null;
        int n = rows[0].Length;
        var a = new double[n, n];
        var b = new double[n];
        for (int k = 0; k < rows.Count; k++)
        {
            double w = weights?[k] ?? 1, value = values[k];
            var row = rows[k];
            for (int i = 0; i < n; i++)
            {
                double part = w * row[i];
                b[i] += part * value;
                for (int j = 0; j < n; j++) a[i, j] += part * row[j];
            }
        }
        return Solve(a, b);
    }
}
