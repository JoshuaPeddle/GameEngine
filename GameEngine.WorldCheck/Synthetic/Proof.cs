using GameEngine.WorldCheck.Checks;
using GameEngine.WorldCheck.Measuring;
using SkiaSharp;

namespace GameEngine.WorldCheck.Synthetic;

public sealed class ProofLine
{
    public string Error { get; init; } = "";
    public string Expected { get; init; } = "";
    public int Planted { get; init; }
    public int Found { get; init; }
    public double Rate { get; init; }
    public double RateLow { get; init; }
    public double RateHigh { get; init; }
    public int RightCause { get; init; }
    public double PlantedSize { get; init; }
    public double MeasuredSize { get; init; }
    public double SizeError { get; init; }
    public string Unit { get; init; } = "";
}

public sealed class FalseAlarms
{
    public string Quantity { get; init; } = "";
    public int Measured { get; init; }
    public int Alarms { get; init; }
    public double PerThousand { get; init; }
    public string? Example { get; init; }
}

public sealed class ShiftDetection
{
    public double Metres { get; init; }
    public int Planted { get; init; }
    public int Found { get; init; }
    public double Rate { get; init; }
    public double RateLow { get; init; }
    public double RateHigh { get; init; }
    public double MeasuredMetres { get; init; }
    public double RightSize { get; init; }
    public int Certain { get; init; }
}

public sealed class ProofReport
{
    public int Towns { get; init; }
    public int Seed { get; init; }
    public ProofLine[] Lines { get; init; } = [];
    public ShiftDetection[] RoadShifts { get; init; } = [];
    public FalseAlarms[] FalseAlarms { get; init; } = [];
    public string[] Notes { get; init; } = [];
}

public static class Proof
{
    private sealed record Plant(string Error, string Theme, string Quantity, Cause Cause, P2 At, string Subject, double Size, string Unit)
    {
        public bool Covers(string subject) => Subject.EndsWith('/') ? subject.StartsWith(Subject, StringComparison.Ordinal) || subject.StartsWith(Subject[..^1] + "#", StringComparison.Ordinal) : subject == Subject;
    }

    private sealed class Tally
    {
        public readonly List<(Plant P, Finding? F)> Found = [];
        public readonly Dictionary<string, int> Measured = [];
        public readonly Dictionary<string, List<string>> Alarms = [];

        public void Add(Tally other)
        {
            Found.AddRange(other.Found);
            foreach (var (key, count) in other.Measured) Measured[key] = Measured.GetValueOrDefault(key) + count;
            foreach (var (key, alarms) in other.Alarms) (Alarms.TryGetValue(key, out var list) ? list : Alarms[key] = []).AddRange(alarms);
        }
    }

    public static ProofReport Run(int seed = 1, int towns = 4)
    {
        // Side by side, each with a tally of its own, and joined in this order. Three at a time, because each holds pictures of a whole town.
        var parts = Enumerable.Range(0, towns + 1).Select(_ => new Tally()).ToArray();
        string[] notes = [];
        ShiftDetection[] shifts = [];
        LayerSet.Together(() =>
        {
            Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 3 },
                [() => notes = Views(seed, parts[towns]), () => shifts = Shifts(seed, Math.Max(1, towns / 2)), .. Enumerable.Range(0, towns).Select(t => (Action)(() => Town(seed * 100 + t, parts[t])))]);
            return true;
        });
        var tally = new Tally();
        foreach (var part in parts) tally.Add(part);
        return new ProofReport
        {
            Towns = towns, Seed = seed, Notes = notes, RoadShifts = shifts,
            Lines = [.. tally.Found.GroupBy(f => f.P.Error).Select(g =>
            {
                var hits = g.Where(h => h.F is not null).ToArray();
                double rate = (double)hits.Length / g.Count();
                var (low, high) = Statistics.Wilson(rate, g.Count());
                return new ProofLine
                {
                    Error = g.Key, Expected = g.First().P.Cause.ToString().ToLowerInvariant(), Planted = g.Count(), Found = hits.Length, Rate = Math.Round(rate, 3), RateLow = Math.Round(low, 3), RateHigh = Math.Round(high, 3),
                    RightCause = hits.Count(h => h.F!.Cause == h.P.Cause), Unit = g.First().P.Unit, PlantedSize = Math.Round(Statistics.Median(g.Select(h => Math.Abs(h.P.Size))), 2),
                    MeasuredSize = Math.Round(Statistics.Median(hits.Select(h => Math.Abs(h.F!.Error))), 2), SizeError = Math.Round(Statistics.Quantile(hits.Select(h => Math.Abs(Math.Abs(h.F!.Error) - Math.Abs(h.P.Size))), 0.9), 2)
                };
            })],
            FalseAlarms = [.. tally.Measured.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => new FalseAlarms
            {
                Quantity = m.Key, Measured = m.Value, Alarms = tally.Alarms.GetValueOrDefault(m.Key)?.Count ?? 0, PerThousand = Math.Round(1000.0 * (tally.Alarms.GetValueOrDefault(m.Key)?.Count ?? 0) / m.Value, 1),
                Example = tally.Alarms.GetValueOrDefault(m.Key)?.First()
            })]
        };
    }

    // The same streets, mapped further and further off, checked against lidar only. Below the tolerance of 1.5 m nothing should be found.
    private static ShiftDetection[] Shifts(int seed, int towns)
    {
        double[] distances = [1, 2, 3, 5, 7, 9, 12, 14, 17];
        var results = distances.Select(_ => (Planted: 0, Sizes: new List<double>(), Certain: 0)).ToArray();
        for (int t = 0; t < towns; t++)
        {
            var truth = SyntheticWorld.Create(seed * 100 + 50 + t);
            var (ground, surface) = truth.Lidar(seed + t);
            var random = new Random(seed + t);
            var chosen = Enumerable.Range(0, truth.Roads.Count).Where(i => truth.Roads[i].Line.All(SyntheticWorld.Area.Grow(-10).Contains)).OrderBy(_ => random.Next()).Take(12).ToArray();
            for (int d = 0; d < distances.Length; d++)
            {
                var wrong = truth.Copy();
                foreach (int i in chosen) wrong.Roads[i] = wrong.Roads[i] with { Line = Bowed(wrong.Roads[i].Line, distances[d] * (random.Next(2) * 2 - 1)) };
                var context = new CheckContext(wrong.Package(), new LayerSet { Layers = [ground, surface] }, [], new CheckOptions { Area = SyntheticWorld.Area });
                var findings = new RoadCheck().Run(context).SelectMany(Judge.Findings).Where(f => f.Quantity == "offset").ToArray();
                results[d].Planted += chosen.Length;
                results[d].Certain += chosen.Count(i => findings.Any(f => f.Cause != Cause.Unclear && f.Subject.StartsWith($"road:{i}/", StringComparison.Ordinal)));
                results[d].Sizes.AddRange(chosen.Select(i => findings.Where(f => f.Subject.StartsWith($"road:{i}/", StringComparison.Ordinal)).Select(f => Math.Abs(f.Error)).DefaultIfEmpty(double.NaN).Max()).Where(double.IsFinite));
            }
        }
        return [.. results.Select((r, d) =>
        {
            double rate = (double)r.Sizes.Count / r.Planted;
            var (low, high) = Statistics.Wilson(rate, r.Planted);
            return new ShiftDetection
            {
                Metres = distances[d], Planted = r.Planted, Found = r.Sizes.Count, Certain = r.Certain, Rate = Math.Round(rate, 3), RateLow = Math.Round(low, 3), RateHigh = Math.Round(high, 3), MeasuredMetres = Math.Round(Statistics.Median(r.Sizes), 2),
                RightSize = Math.Round(r.Sizes.Count == 0 ? 0 : (double)r.Sizes.Count(s => Math.Abs(s - distances[d]) < 1.5) / r.Sizes.Count, 3)
            };
        })];
    }

    private static P2[] Bowed(P2[] line, double by) => [.. line.Select((p, i) => p + (line[^1] - line[0]).Unit.Right * (by * Math.Min(1, 2.2 * Math.Sin(Math.PI * i / (line.Length - 1)))))];

    private static void Town(int seed, Tally tally)
    {
        var random = new Random(seed);
        var truth = SyntheticWorld.Create(seed);
        var plants = new List<Plant>();
        var houses = new Queue<int>(Enumerable.Range(0, truth.Houses.Count).Where(i => SyntheticWorld.Area.Grow(-25).Contains(truth.Houses[i].Centre) && truth.Houses[i].Length < 20).OrderBy(_ => random.Next()));
        var roads = new Queue<int>(Enumerable.Range(0, truth.Roads.Count).Where(i => truth.Roads[i].Line.All(SyntheticWorld.Area.Grow(-10).Contains)).OrderBy(_ => random.Next()));
        double Sign() => random.Next(2) == 0 ? -1 : 1;
        void House(SyntheticWorld w, int count, string error, string quantity, Cause cause, string unit, Func<TownHouse, (TownHouse House, double Size)?> change)
        {
            for (int done = 0; done < count && houses.TryDequeue(out int i);)
            {
                if (change(w.Houses[i]) is not { } changed) continue;
                w.Houses[i] = changed.House;
                plants.Add(new Plant(error, "buildings", quantity, cause, truth.Houses[i].Centre, $"building:{i}", changed.Size, unit));
                done++;
            }
        }
        void Road(SyntheticWorld w, int count, string error, string quantity, Cause cause, Func<TownRoad, (TownRoad Road, double Size)> change)
        {
            for (int k = 0; k < count && roads.TryDequeue(out int i); k++)
            {
                var changed = change(w.Roads[i]);
                w.Roads[i] = changed.Road;
                plants.Add(new Plant(error, "roads", quantity, cause, truth.Roads[i].Line[4], $"road:{i}/", changed.Size, "m"));
            }
        }

        var wire = (A: P2.FromBearing(40) * -260, B: P2.FromBearing(40) * 260);
        truth.Wires.Add(wire);
        var (ground, surface) = truth.Lidar(seed);

        var source = truth.Copy();
        Road(source, 5, "road mapped 3 m off", "offset", Cause.Data, r => { double by = 3 * Sign(); return (r with { Line = Bowed(r.Line, by) }, by); });
        Road(source, 3, "road stored 3 m too wide", "width", Cause.Data, r => (r with { Width = r.Width + 3 }, 3));
        Road(source, 3, "road stored 2 m too narrow", "width", Cause.Data, r => (r with { Width = r.Width - 2 }, 2));
        House(source, 5, "building missing from the source map", "presence", Cause.Data, "", h => (h with { Hidden = true }, 1));

        var package = source.Copy();
        House(package, 8, "sloped roof stored flat", "roof_rise", Cause.Processing, "m", h => h.Roof == "flat" || h.Height - h.Eave < 1 ? null : (h with { Roof = "flat", Eave = h.Height }, h.Height - h.Eave));
        House(package, 8, "ridge turned by 90 degrees", "ridge", Cause.Processing, "degrees", h => h.Roof != "gable" || h.Length < 1.2 * h.Depth ? null : (h with { Ridge = h.Ridge + 90 }, 90));
        House(package, 6, "height 2.5 m wrong", "height", Cause.Processing, "m", h => { double by = h.Eave < 3.6 ? 2.5 : 2.5 * Sign(); return (h with { Height = h.Height + by, Eave = h.Eave + by }, by); });
        House(package, 6, "building moved by 3 m", "position", Cause.Processing, "m", h => (h with { Centre = h.Centre + P2.FromBearing(random.NextDouble() * 360) * 3 }, 3));
        House(package, 5, "building lost in processing", "presence", Cause.Processing, "", h => (h with { Hidden = true }, 1));
        var row = Lines.Stations([wire.A, wire.B], 5).Select(s => s.Point).Where(p => truth.Houses.All(h => (h.Centre - p).Length > 11)).ToArray();
        foreach (var p in row) package.Trees.Add(new TownTree(p, 8, 1.8));
        foreach (var g in row.Where(SyntheticWorld.Area.Contains).GroupBy(p => ((int)Math.Floor(p.X / 80), (int)Math.Floor(p.Y / 80))).Where(g => g.Count() >= 5))
            plants.Add(new Plant("wire stored as a row of trees", "trees", "wires", Cause.Data, g.First(), $"wires:{g.Key.Item1},{g.Key.Item2}", g.Count(), "trees"));

        for (int i = 0; i < truth.Houses.Count; i++)
            if (truth.Houses[i].Length > 20) plants.Add(new Plant("two-height building stored with one height", "buildings", "roof_shape", Cause.Processing, truth.Houses[i].Centre, $"building:{i}", 4, "m"));
        foreach (var lot in truth.Lots)
        {
            package.Bushes.AddRange(truth.Raised.Where(r => r.Height < 2.5 && lot.Contains(r.Shape.Centroid)).Select(r => r.Shape));
            plants.Add(new Plant("parked vehicles stored as bushes", "parking", "lot", Cause.Processing, lot.Centroid, "", 0, "%"));
        }

        var drawing = package.Copy();
        Road(drawing, 6, "road drawn 1.4 m too narrow", "width", Cause.Drawing, r => (r with { Width = r.Width - 1.4 }, 1.4));
        House(drawing, 5, "building not drawn", "presence", Cause.Drawing, "", h => (h with { Hidden = true }, 1));
        House(drawing, 5, "building drawn 2 m too high", "height", Cause.Drawing, "m", h => (h with { Height = h.Height + 2, Eave = h.Eave + 2 }, 2));
        House(drawing, 5, "building drawn 2.5 m off", "position", Cause.Drawing, "m", h => (h with { Centre = h.Centre + P2.FromBearing(random.NextDouble() * 360) * 2.5 }, 2.5));
        var bare = P2.FromBearing(random.NextDouble() * 360) * 150;
        for (int i = 0; i < drawing.Trees.Count; i++)
            if ((drawing.Trees[i].At - bare).Length < 50) drawing.Trees[i] = drawing.Trees[i] with { Hidden = true };

        double Noise(double size) => (random.NextDouble() + random.NextDouble() + random.NextDouble() - 1.5) * 2 * size;
        var evidence = truth.Copy();
        for (int i = 0; i < evidence.Houses.Count; i++)
            evidence.Houses[i] = evidence.Houses[i] with { Centre = evidence.Houses[i].Centre + new P2(0.8 + Noise(0.5), -0.6 + Noise(0.5)), Length = evidence.Houses[i].Length + Noise(0.4), Bearing = evidence.Houses[i].Bearing + Noise(1.5) };
        var old = truth.Copy();
        var newer = new List<int>();
        for (int k = 0; k < 8 && houses.TryDequeue(out int i); k++) { old.Houses[i] = old.Houses[i] with { Hidden = true }; newer.Add(i); }

        var context = new CheckContext(package.Package(), new LayerSet { Layers = [source.RoadLayer("source_roads", used: true), source.HouseLayer("source_buildings", used: new[] { "presence", "position", "size", "rotation" }), ground, surface] },
            [new LayerSet { Layers = [evidence.HouseLayer("photo_outlines", "2025", 1, family: "aerial"), truth.SurfaceLayer("paved_outlines", random), old.HouseLayer("old_map", "2009", 0.7, family: "archive")] }],
            new CheckOptions { Seed = seed, Area = SyntheticWorld.Area }) { Tops = SyntheticWorld.Draw(drawing.Package()) };
        Registration.Estimate(context);
        var measurements = WorldChecker.Checks.SelectMany(k => k.Run(context)).ToList();
        var findings = measurements.SelectMany(Judge.Findings).ToList();
        foreach (var p in plants)
        {
            var here = findings.Where(f => f.Theme == p.Theme && f.Quantity == p.Quantity && (p.Covers(f.Subject) || p.Quantity == "lot" && (new P2(f.X, f.Y) - p.At).Length < 45 || p.Quantity == "presence" && (new P2(f.X, f.Y) - p.At).Length < 6));
            tally.Found.Add((p, here.OrderByDescending(f => f.Cause == p.Cause).ThenByDescending(f => f.Confidence).FirstOrDefault()));
        }
        foreach (int i in newer)
        {
            var blamed = findings.FirstOrDefault(f => f.Subject == $"building:{i}" && f.Cause != Cause.Change);
            tally.Measured["house newer than an old map"] = tally.Measured.GetValueOrDefault("house newer than an old map") + 1;
            if (blamed is not null) Alarm("house newer than an old map", blamed);
        }

        // Whatever is reported at a planted place is not a false alarm: one mistake shows in several quantities.
        bool Explained(Finding f)
        {
            var at = new P2(f.X, f.Y);
            return plants.Any(p => p.Covers(f.Subject) || (p.At - at).Length < (p.Theme == "parking" ? 60 : p.Quantity == "roof_shape" ? 30 : p.Theme == "buildings" ? 16 : 0) || p.Theme == "roads" && f.Theme is "junctions" && (p.At - at).Length < 80)
                || f.Theme == "trees" && ((at - bare).Length < 75 || row.Any(q => (q - at).Length < 20));
        }
        void Alarm(string key, Finding f) => (tally.Alarms.TryGetValue(key, out var list) ? list : tally.Alarms[key] = []).Add($"{f.What} ({f.Cause}, {f.X:0}, {f.Y:0}, seed {seed})");
        foreach (var g in measurements.GroupBy(m => $"{m.Subject.Theme} {m.Quantity}")) tally.Measured[g.Key] = tally.Measured.GetValueOrDefault(g.Key) + g.Count();
        foreach (var f in findings.Where(f => !Explained(f))) Alarm($"{f.Theme} {f.Quantity}", f);
    }

    // Photos of the true town from slightly wrong stated places, against a game in which the house in the middle is 4 m too high.
    private static string[] Views(int seed, Tally tally)
    {
        var random = new Random(seed);
        var truth = SyntheticWorld.Create(seed * 100);
        var game = truth.Copy();
        var real = new ModelRenderer(truth.Package());
        var net = new RoadNet(truth.RoadLayer());
        var (before, after) = (new List<double>(), new List<double>());
        int trusted = 0, quiet = 0, stretches = 0, photos = 0;
        string folder = Directory.CreateTempSubdirectory("worldcheck").FullName;
        try
        {
            foreach (int i in Enumerable.Range(0, truth.Houses.Count).Where(i => SyntheticWorld.Area.Grow(-60).Contains(truth.Houses[i].Centre)).OrderBy(_ => random.Next()).Take(12))
            {
                var house = truth.Houses[i];
                var road = net.Nearest(house.Centre, 40)!.Value;
                var stand = road.Point + (road.Point - house.Centre).Unit * 9;
                var exact = new Camera(stand, SyntheticWorld.Hills(stand) + 1.6, (house.Centre - stand).Bearing, 5, 0, 62, 960, 600);
                Photograph(real.View(exact), Path.Combine(folder, $"{i}.png"), random);
                P2 slip = new(random.NextDouble() * 4 - 2, random.NextDouble() * 4 - 2);
                double turn = random.NextDouble() * 10 - 5, distance = (house.Centre - stand).Length;
                game.Houses[i] = house with { Height = house.Height + 4, Eave = house.Eave + 4 };
                var layer = new Layer(new LayerInfo { Id = "photos", Theme = "photos", Type = "photos", Date = "2024", AccuracyM = 3, HeightAccuracyM = 0.5, UsedToBuild = SyntheticWorld.Value(false) },
                [
                    new Feature
                    {
                        Index = i, Point = stand + slip,
                        Properties = new Dictionary<string, System.Text.Json.JsonElement> { ["file"] = SyntheticWorld.Value($"{i}.png"), ["heading"] = SyntheticWorld.Value(exact.Heading + turn), ["pitch"] = SyntheticWorld.Value(5.0), ["hfov"] = SyntheticWorld.Value(62.0) }
                    }
                ], folder: folder);
                var package = game.Package();
                game.Houses[i] = house;
                var measurements = new StreetCheck().Run(new CheckContext(package, null, [new LayerSet { Layers = [layer] }], new CheckOptions { Area = SyntheticWorld.Area })).ToList();
                photos++;
                var plant = new Plant("house 4 m too high, seen in a street photo", "views", "skyline", Cause.Data, house.Centre, "", Math.Atan2(4, distance) * 180 / Math.PI, "degrees");
                if (measurements.Count == 0) { tally.Found.Add((plant, null)); continue; }
                trusted++;
                var stated = new Camera(stand + slip, SyntheticWorld.Hills(stand + slip) + 1.6, exact.Heading + turn, 5, 0, 62, PhotoMatch.Width, 200);
                using var photo = SKBitmap.Decode(Path.Combine(folder, $"{i}.png"));
                before.Add(Math.Abs(turn));
                after.Add(Math.Abs(turn + new PhotoMatch(photo, new ModelRenderer(package).View(stated), stated).Pose.Heading));
                var seen = measurements.SelectMany(Judge.Findings).ToArray();
                tally.Found.Add((plant, seen.Where(f => f.Error > 0 && (new P2(f.X, f.Y) - house.Centre).Length < 11).MaxBy(f => f.Error)));
                stretches += measurements.Count(m => (m.Subject.Position - house.Centre).Length > 14);
                quiet += seen.Count(f => (new P2(f.X, f.Y) - house.Centre).Length > 14);
            }
        }
        finally { Directory.Delete(folder, true); }
        return
        [
            FormattableString.Invariant($"Street photos: {trusted} of {photos} could be lined up. The stated heading was wrong by {Statistics.Median(before):0.0} degrees (median), and by {Statistics.Median(after):0.0} after lining up."),
            $"Street photos: {quiet} false alarms in {stretches} stretches of skyline away from the changed house."
        ];
    }

    private static void Photograph(ViewFrame view, string path, Random random)
    {
        int w = view.Camera.Width, h = view.Camera.Height;
        var pixels = new SKColor[w * h];
        for (int i = 0; i < pixels.Length; i++)
        {
            bool sky = view.Class[i] == Classes.None;
            double k = 200.0 + 40 * (i / w) / h, light = sky ? 1 : 0.85 + 0.15 * Math.Sin(view.Depth[i] / 9);
            var c = sky ? new SKColor((byte)(k - 40), (byte)(k - 15), (byte)k) : Pictures.ColourOf(view.Class[i]);
            byte Tone(byte v) => (byte)Math.Clamp(v * light + random.Next(-7, 8), 0, 255);
            pixels[i] = new SKColor(Tone(c.Red), Tone(c.Green), Tone(c.Blue));
        }
        using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Opaque)) { Pixels = pixels };
        using var file = File.Create(path);
        bitmap.Encode(file, SKEncodedImageFormat.Png, 90);
    }
}
