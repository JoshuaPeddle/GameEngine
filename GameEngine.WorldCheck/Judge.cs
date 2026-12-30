using System.Globalization;

namespace GameEngine.WorldCheck;

public static class Judge
{
    public const double Sure = 0.8;
    private const string Lonely = "One stretch alone suggests a large shift and no stretch beside it agrees, so this may be a yard or a path. Look at the picture.";

    public static List<Finding> Findings(Measurement m)
    {
        var found = new List<Finding>();
        var package = m.Of(Stage.Package);
        var capture = m.Of(Stage.Capture);
        // Several sources may disagree with each other. The package is only wrong about its source if it follows none of them.
        var source = package is null ? null : m.Readings.Where(r => r.Stage == Stage.Source).OrderBy(r => r.Direct).ThenBy(r => m.Confidence(package, r)).FirstOrDefault();
        // A height picture among the sources still saw the real place, so it can show that the map beside it is wrong.
        var independent = m.Readings.Where(r => r is { Stage: Stage.Evidence, Independent: true } || r is { Stage: Stage.Source, Direct: true } && source is { Direct: false }).ToArray();
        var dependent = m.Readings.Where(r => r is { Stage: Stage.Evidence, Independent: false }).ToArray();

        if (package is not null && capture is not null && m.Confidence(capture, package) is var drawn and > Sure)
        {
            // A game may already correct its data. Then the data is what is wrong, and that is reported below.
            var truth = m.Readings.FirstOrDefault(r => (r.Independent || r.Direct) && m.Confidence(capture, r) < 0.5 && m.Confidence(package, r) > Sure);
            const string reason = "The game draws something else than its own data says.";
            if (truth is null) found.Add(Make(m, capture, package, Cause.Drawing, reason, drawn, false));
        }

        if (package is null) return found;
        var origin = source ?? dependent.OrderBy(d => d.Sigma).FirstOrDefault();
        double processed = origin is null ? 0 : m.Confidence(package, origin);
        if (processed > Sure)
        {
            var agrees = independent.FirstOrDefault(i => m.Confidence(package, i) < 0.5 && m.Confidence(origin!, i) > 0.5);
            double confidence = agrees is null ? processed : processed * 0.4;
            if (origin!.Alone) found.Add(Make(m, package, origin, Cause.Unclear, Lonely, processed * 0.5, false));
            else if (agrees is not null) found.Add(Make(m, package, origin, Cause.Unclear, $"The package differs from {origin.Layer}, the data it was built from, but {agrees.Layer} agrees with the package.", processed * 0.5, false));
            else
                found.Add(Make(m, package, origin!, Cause.Processing, $"The package differs from {origin!.Layer}, the data it was built from." + (capture is not null && m.Confidence(capture, origin) < 0.5 ? " The drawing already corrects this." : ""), confidence, false));
        }

        if (independent.Length == 0) return found;
        var against = independent.Where(i => m.Confidence(package, i) > Sure).OrderBy(i => i.Sigma).ToArray();
        if (against.Length == 0) return found;
        var supporting = independent.Where(i => i.Layer != against[0].Layer && m.Confidence(package, i) < 0.5).ToArray();
        var best = against[0];
        // A height or picture layer saw the place itself; a map is somebody's reading of a picture.
        if (Outvoted(m, package, best)) return found;
        double sure = m.Confidence(package, best) * (supporting.Length == 0 ? 1 : 0.5) * (against.Length > 1 ? 1 : 0.95);
        bool dataAlreadyBlamed = processed > Sure && origin is not null && m.Confidence(origin, best) < 0.5;
        if (dataAlreadyBlamed) return found;
        if (best.Alone)
        {
            found.Add(Make(m, package, best, Cause.Unclear, Lonely, sure * 0.5, best.Independent));
            return found;
        }
        var (cause, why) = Blame(m, package, origin, best, against.Length, supporting.Length);
        if (sure > 0.45) found.Add(Make(m, package, best, cause, why, sure, best.Independent));
        return found;
    }

    private static bool Outvoted(Measurement m, Reading package, Reading best) => !best.Direct &&
        m.Readings.Any(r => r.Direct && r.Stage != Stage.Package && r.Layer != best.Layer && m.Confidence(package, r) < 0.5 && (m.Quantity == "presence" || r.Sigma < 1.3 * best.Sigma));

    public static bool Settled(Measurement m) => m.Of(Stage.Package) is { } package && m.Readings.Any(r => r is { Stage: Stage.Evidence, Independent: true } && m.Confidence(package, r) > Sure && Outvoted(m, package, r));

    private static (Cause, string) Blame(Measurement m, Reading package, Reading? origin, Reading best, int against, int supporting)
    {
        double dataYear = new[] { origin?.YearTo ?? double.NaN, package.YearTo }.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max(), evidenceYear = best.YearTo;
        if (m.Quantity is "position" or "offset" or "size" or "rotation" && origin is not null && origin.Accuracy < 0.7 * best.Accuracy && m.Confidence(package, origin) < 0.5 && Math.Abs(m.Difference(package, best)) < m.Tolerance + best.Sigma) return (Cause.Unclear, $"{best.Layer} disagrees, but {origin.Layer} is the more exact measurement and agrees with the game.");
        if (supporting > 0) return (Cause.Unclear, $"{best.Layer} disagrees with the package, but other independent evidence supports it.");
        bool mayChange = m.Quantity is "presence" or "size" or "width" or "surface" or "height";
        if (mayChange && double.IsFinite(dataYear) && double.IsFinite(evidenceYear))
        {
            if (evidenceYear < dataYear - 2 && against < 2)
                return (Cause.Change, $"The evidence is from {Year(best)}, older than the game's data: the place may have changed.");
            if (evidenceYear > dataYear + 2) return (Cause.Change, $"The evidence is from {Year(best)}, newer than the game's data: the place has probably changed since.");
        }
        return (Cause.Data, against > 1 ? $"{against} independent sources disagree with the game's data." : $"{best.Layer} disagrees with the game's data.");
    }

    private static string Year(Reading r) => r.YearTo - r.YearFrom > 1.01 ? $"{Math.Floor(r.YearFrom):0} to {Math.Floor(r.YearTo - 0.01):0}" : $"{Math.Floor(r.YearFrom):0}";

    private static Finding Make(Measurement m, Reading game, Reading real, Cause cause, string reason, double confidence, bool independent)
    {
        var s = m.Subject;
        confidence *= game.Trust * real.Trust;
        foreach (string how in new[] { game.How, real.How }) if (how.Length > 0) reason += " " + how;
        double error = m.Difference(game, real);
        string problem = Problem(m, game, real, error);
        double visible = m.Quantity switch
        {
            "presence" => s.Extent,
            _ when game.Text is not null => s.Extent * m.VisiblePerUnit,
            _ => Math.Min(Math.Abs(error) * m.VisiblePerUnit, Math.Max(s.Extent, 1) * 2)
        };
        double distance = double.IsFinite(s.RoadDistance) ? s.RoadDistance : 400;
        double angle = Math.Atan2(visible, Math.Max(distance, 7)) * 180 / Math.PI;
        double notice = angle * (1 + Math.Log10(1 + s.Along / 50)) * s.Traffic * s.Prominence * confidence;
        return new Finding
        {
            Theme = s.Theme, Quantity = m.Quantity, Subject = s.Id, Kind = s.Kind, Name = s.Name, Street = s.Street, X = Math.Round(s.Position.X, 1), Y = Math.Round(s.Position.Y, 1),
            Problem = problem, Error = Math.Round(error, 2), Unit = m.Unit, GameValue = Show(m, game), RealValue = Show(m, real), Evidence = real.Layer, Independent = independent,
            Cause = cause, Reason = reason, Confidence = Math.Round(confidence, 2), Notice = Math.Round(notice, 2), RoadDistance = Math.Round(distance, 1),
            What = Sentence(m, game, real, problem, error)
        };
    }

    private static string Problem(Measurement m, Reading game, Reading real, double error) => m.Quantity switch
    {
        "presence" => game.X > real.X ? "extra" : "missing",
        "position" or "offset" => "shifted",
        "ridge" or "rotation" => "rotated",
        "width" or "platform" => error > 0 ? "too wide" : "too narrow",
        "size" => error > 0 ? "too large" : "too small",
        "height" or "eave" or "roof_rise" or "level" => error > 0 ? "too high" : "too low",
        "cover" => error > 0 ? "too much" : "too little",
        "lined_up" => "lined up",
        "wires" => "really wires",
        "stray" => "stray centre line",
        "lot" => "vehicles as bushes",
        "roof_shape" => "wrong roof shape",
        "dark_joints" => "dark joints",
        _ => "wrong " + m.Quantity.Replace('_', ' ')
    };

    public static string Show(Measurement m, Reading r)
    {
        if (r.Text is not null) return r.Text;
        if (m.Quantity == "presence") return r.X > 0.5 ? "present" : "absent";
        if (m.Quantity == "position") return string.Create(CultureInfo.InvariantCulture, $"{r.X:+0.0;-0.0;0.0} east, {r.Y:+0.0;-0.0;0.0} north");
        double value = m.Period > 0 ? (r.X % m.Period + m.Period) % m.Period : r.X;
        return string.Create(CultureInfo.InvariantCulture, $"{value:0.0#} {m.Unit}");
    }

    private static string Sentence(Measurement m, Reading game, Reading real, string problem, double error)
    {
        string thing = m.Subject.Name.Length > 0 ? m.Subject.Name : m.Subject.Kind;
        string by = string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(error):0.0#} {m.Unit}");
        string stage = game.Stage == Stage.Capture ? "drawn" : "stored";
        return m.Quantity switch
        {
            "presence" => problem == "extra" ? $"{thing}: {stage} in the game, absent in {real.Layer}" : $"{thing}: in {real.Layer}, not {stage} in the game",
            _ when game.Text is not null => $"{thing}: {m.Quantity.Replace('_', ' ')} {stage} as {game.Text}, {real.Layer} shows {real.Text}",
            "platform" => string.Create(CultureInfo.InvariantCulture, $"{thing}: {stage} {Show(m, game)} wide, but {real.Layer} shows room for only {Show(m, real)}"),
            "position" or "offset" => $"{thing}: {stage} {by} away from {real.Layer}",
            "lined_up" => string.Create(CultureInfo.InvariantCulture, $"{game.X:0} {thing} stand on one straight line along the map grid where {real.X:0.#} would be usual"),
            "stray" => string.Create(CultureInfo.InvariantCulture, $"{thing}: the painted centre line strays {game.X:0.0} m from where the lanes meet"),
            "wires" => string.Create(CultureInfo.InvariantCulture, $"{game.X:0} trees stand where {real.Layer} shows an overhead wire"),
            "roof_shape" => string.Create(CultureInfo.InvariantCulture, $"{thing}: {stage} roof is off by {game.X:0.0} m over a quarter of its area or more, compared with {real.Layer}"),
            "lot" => string.Create(CultureInfo.InvariantCulture, $"parking lot: {game.X:0}% of it stored as bushes, where {real.Layer} shows objects the height of vehicles on flat ground"),
            "dark_joints" => string.Create(CultureInfo.InvariantCulture, $"{thing}: {game.X:0} dark stripes across the drawn road"),
            "ridge" or "rotation" => $"{thing}: {m.Quantity} turned by {by} against {real.Layer}",
            _ => $"{thing}: {m.Quantity.Replace('_', ' ')} {stage} {problem} by {by} ({Show(m, game)}, {real.Layer} {Show(m, real)})"
        };
    }

    public static List<Finding> Rank(IEnumerable<Finding> findings)
    {
        var ordered = findings.OrderByDescending(f => f.Notice).ThenBy(f => f.Subject, StringComparer.Ordinal).ThenBy(f => f.Quantity, StringComparer.Ordinal).ToList();
        for (int i = 0; i < ordered.Count; i++) ordered[i].Rank = i + 1;
        return ordered;
    }

    // The same mistake many times is one thing to fix, so it is reported once with its count.
    public static List<Pattern> Patterns(IReadOnlyList<Measurement> measurements, IReadOnlyList<Finding> findings, int least = 8, double share = 0.15)
    {
        var totals = measurements.GroupBy(m => (m.Subject.Theme, m.Quantity, m.Subject.Kind)).ToDictionary(g => g.Key, g => g.ToArray());
        var patterns = new List<Pattern>();
        foreach (var g in findings.GroupBy(f => (f.Theme, f.Quantity, f.Kind, f.Problem, f.Cause, f.Evidence)))
        {
            var k = g.Key;
            if (!totals.TryGetValue((k.Theme, k.Quantity, k.Kind), out var all)) continue;
            int measured = all.Count(m => m.Readings.Any(r => r.Layer == k.Evidence));
            int wrong = g.Select(f => f.Subject).Distinct().Count();
            if (wrong < least || wrong < share * measured && wrong < 50) continue;
            var errors = g.Select(f => f.Error).ToArray();
            string id = $"{k.Theme}.{k.Quantity}.{k.Kind}.{k.Problem}.{k.Cause}.{k.Evidence}".ToLowerInvariant().Replace(' ', '-');
            foreach (var f in g) f.Pattern = id;
            string size = g.First().Unit.Length == 0 || k.Quantity == "presence" ? "" : string.Create(CultureInfo.InvariantCulture, $", typically by {Math.Abs(Statistics.Median(errors)):0.0#} {g.First().Unit}");
            string words = k.Quantity is "presence" or "wires" or "stray" or "lined_up" or "dark_joints" or "lot" or "roof_shape" ? k.Problem : k.Problem.StartsWith("wrong", StringComparison.Ordinal) ? k.Problem : $"{k.Quantity.Replace('_', ' ')} {k.Problem}";
            patterns.Add(new Pattern
            {
                Id = id, Theme = k.Theme, Quantity = k.Quantity, Kind = k.Kind, Problem = k.Problem, Cause = k.Cause, Evidence = k.Evidence, Wrong = wrong, Measured = measured, Unit = g.First().Unit,
                TypicalError = Math.Round(Statistics.Median(errors), 2), SpreadLow = Math.Round(Statistics.Quantile(errors, 0.1), 2), SpreadHigh = Math.Round(Statistics.Quantile(errors, 0.9), 2),
                Notice = Math.Round(g.Sum(f => f.Notice), 1), What = $"{wrong} of {measured} {k.Kind} ({k.Theme}): {words}{size}, against {k.Evidence}"
            });
        }
        return [.. patterns.OrderByDescending(p => p.Notice)];
    }

    // One constant shift can explain hundreds of wrong places. If moving everything by the same amount helps, that is the thing to fix.
    public static List<CommonShift> Shifts(IReadOnlyList<Measurement> measurements)
    {
        var result = new List<CommonShift>();
        var rows = measurements.Where(m => m.Quantity is "offset" or "position" && m.Of(Stage.Package) is not null)
            .SelectMany(m => m.Readings.Where(r => r.Stage != Stage.Package).Select(r => (M: m, R: r, P: m.Of(Stage.Package)!))).ToArray();
        foreach (var g in rows.GroupBy(r => (r.M.Subject.Theme, r.R.Layer)).SelectMany(g => g.GroupBy(r => r.M.Subject.Kind).Select(k => (Kind: k.Key, Rows: k.ToArray())).Append((Kind: "all", Rows: g.ToArray()))))
        {
            if (g.Rows.Length < 30) continue;
            var a = new List<double[]>();
            var b = new List<double>();
            foreach (var (m, r, p) in g.Rows)
            {
                if (m.Quantity == "offset") { a.Add([m.Across.X, m.Across.Y]); b.Add(r.X - p.X); }
                else { a.Add([1, 0]); b.Add(r.X - p.X); a.Add([0, 1]); b.Add(r.Y - p.Y); }
            }
            var w = Enumerable.Repeat(1.0, b.Count).ToArray();
            double[]? k = null;
            for (int pass = 0; pass < 20; pass++)
            {
                k = Statistics.LeastSquares(a, b, w);
                if (k is null) break;
                for (int i = 0; i < w.Length; i++) w[i] = 1 / (1 + Math.Pow((b[i] - a[i][0] * k[0] - a[i][1] * k[1]) / 0.7, 2));
            }
            if (k is null) continue;
            var shift = new P2(k[0], k[1]);
            // Roads that all run the same way cannot tell how far they are shifted along themselves.
            double xx = a.Average(v => v[0] * v[0]), yy = a.Average(v => v[1] * v[1]), xy = a.Average(v => v[0] * v[1]);
            if ((xx + yy) / 2 - Math.Sqrt(Math.Pow((xx - yy) / 2, 2) + xy * xy) < 0.12) continue;
            double Error((Measurement M, Reading R, Reading P) r, P2 s) => r.M.Quantity == "offset" ? Math.Abs(r.R.X - r.P.X - s.Dot(r.M.Across)) : (new P2(r.R.X - r.P.X, r.R.Y - r.P.Y) - s).Length;
            double tolerance = g.Rows[0].M.Tolerance, now = (double)g.Rows.Count(r => Error(r, default) <= tolerance) / g.Rows.Length, after = (double)g.Rows.Count(r => Error(r, shift) <= tolerance) / g.Rows.Length;
            if (shift.Length < 0.7 || after < now + 0.1) continue;
            string theme = g.Rows[0].M.Subject.Theme, layer = g.Rows[0].R.Layer;
            result.Add(new CommonShift
            {
                Theme = theme, Kind = g.Kind, Evidence = layer, Independent = g.Rows[0].R.Independent, East = Math.Round(shift.X, 2), North = Math.Round(shift.Y, 2), Samples = g.Rows.Length, Tolerance = tolerance, WithinNow = Math.Round(now, 2), WithinAfter = Math.Round(after, 2),
                What = string.Create(CultureInfo.InvariantCulture, $"Moving {(g.Kind == "all" ? "all " : g.Kind + " ")}{theme} by {Math.Abs(shift.X):0.0} m {(shift.X > 0 ? "east" : "west")} and {Math.Abs(shift.Y):0.0} m {(shift.Y > 0 ? "north" : "south")} would bring {after * 100:0}% within {tolerance} m of {layer}, {now * 100:0}% are now ({g.Rows.Length} places)")
            });
        }
        return result;
    }

    public static List<Score> Scores(IReadOnlyList<Measurement> measurements, IReadOnlyDictionary<string, Layer> layers, Func<Layer, string, double> coverage, IReadOnlyDictionary<string, P2>? shifts = null)
    {
        var scores = new List<Score>();
        foreach (var g in measurements.GroupBy(m => (m.Subject.Theme, m.Quantity)).OrderBy(g => g.Key.Theme, StringComparer.Ordinal).ThenBy(g => g.Key.Quantity, StringComparer.Ordinal))
        {
            var pairs = new Dictionary<(Stage, Stage, string, bool), List<(Measurement M, Reading A, Reading B)>>();
            void Pair(Measurement m, Reading? a, Reading b)
            {
                if (a is null) return;
                var key = (a.Stage, b.Stage, b.Layer, b.Independent);
                (pairs.TryGetValue(key, out var list) ? list : pairs[key] = []).Add((m, a, b));
            }
            foreach (var m in g)
            {
                var (package, capture) = (m.Of(Stage.Package), m.Of(Stage.Capture));
                foreach (var r in m.Readings.Where(r => r.Stage is Stage.Source or Stage.Evidence))
                {
                    Pair(m, package, r);
                    if (r.Independent || r.Direct) Pair(m, capture, r);
                }
                if (package is not null) Pair(m, capture, package);
            }
            foreach (var ((from, to, layer, independent), list) in pairs.OrderBy(p => p.Key.Item1).ThenBy(p => p.Key.Item2).ThenBy(p => p.Key.Item3, StringComparer.Ordinal))
            {
                // Tiles are drawn more often from rare kinds of street, so each counts for as much of the town as it stands for.
                double Weigh(Measurement m) => m.Weight * (from == Stage.Capture ? m.SampleWeight : 1);
                double weight = list.Sum(l => Weigh(l.M)), squares = list.Sum(l => Weigh(l.M) * Weigh(l.M)), effective = weight * weight / Math.Max(squares, 1e-12);
                // Scores show the difference as it is. A constant offset is only left out when single places are judged.
                var differences = list.Select(l => l.M.Difference(l.A, l.B.Raw)).ToArray();
                bool moved = list.Any(l => l.B.Removed != default);
                double within = list.Zip(differences).Where(p => Math.Abs(p.Second) <= p.First.M.Tolerance).Sum(p => Weigh(p.First.M)) / weight;
                var (low, high) = Statistics.Wilson(within, effective);
                var (biasLow, biasHigh) = Statistics.MedianInterval(differences);
                layers.TryGetValue(layer, out var info);
                var removed = shifts?.GetValueOrDefault(layer) ?? default;
                scores.Add(new Score
                {
                    Theme = g.Key.Theme, Quantity = g.Key.Quantity, Compared = from.ToString().ToLowerInvariant(), Against = layer, Independent = independent,
                    Proves = to == Stage.Package ? "drawing" : independent ? "realism" : "processing", Samples = list.Count, EffectiveSamples = Math.Round(effective, 1), Tolerance = list[0].M.Tolerance, Unit = list[0].M.Unit,
                    Within = Math.Round(within, 3), WithinLow = Math.Round(low, 3), WithinHigh = Math.Round(high, 3), RemovedEast = moved ? Math.Round(removed.X, 2) : 0, RemovedNorth = moved ? Math.Round(removed.Y, 2) : 0,
                    WithinAfterRemoval = moved ? Math.Round(list.Where(l => Math.Abs(l.M.Difference(l.A, l.B)) <= l.M.Tolerance).Sum(l => Weigh(l.M)) / weight, 3) : null, Bias = Math.Round(Statistics.Median(differences), 3), BiasLow = Math.Round(biasLow, 3), BiasHigh = Math.Round(biasHigh, 3),
                    P90 = Math.Round(Statistics.Quantile(differences.Select(Math.Abs), 0.9), 3), MeasuringError = Math.Round(Statistics.Median(list.Select(l => Math.Sqrt(l.A.Sigma * l.A.Sigma + l.B.Sigma * l.B.Sigma))), 3),
                    Coverage = info is null ? 1 : Math.Round(coverage(info, g.Key.Theme), 3), Date = info?.Info.Date ?? ""
                });
            }
        }
        return scores;
    }
}
