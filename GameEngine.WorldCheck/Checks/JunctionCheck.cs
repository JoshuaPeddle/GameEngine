namespace GameEngine.WorldCheck.Checks;

public sealed class JunctionCheck : IWorldCheck
{
    private const double Radius = 22;
    public string Theme => "junctions";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        var model = new ModelRenderer(c.Package);
        var maps = c.Others("road_surface").Concat(c.Others("landcover").Where(l => l.Raster?.Spacing <= 1)).ToArray();
        return c.Net.Junctions.Where(j => c.Area.Contains(j.Point) && j.Roads.Count(r => c.Net.Roads[r].Driven) >= 3).AsParallel().AsOrdered().SelectMany(j =>
        {
            var frame = c.Tops.Where(t => t.Bounds.Grow(-Radius).Contains(j.Point)).OrderByDescending(t => t.TreesHidden).FirstOrDefault();
            var here = maps.Where(l => l.Covers(j.Point)).ToArray();
            if (frame is null && here.Length == 0) return Array.Empty<Measurement>();
            var names = string.Join(" and ", j.Roads.Select(r => c.Net.Roads[r].Name).Where(n => n.Length > 0).Distinct().Order(StringComparer.Ordinal).Take(3));
            string rank = j.Roads.Select(r => c.Net.Roads[r].Class).MaxBy(RoadNet.Traffic)!;
            var subject = c.Place(new Subject { Theme = "junctions", Kind = $"{rank} junction", Id = FormattableString.Invariant($"junction:{j.Point.X:0},{j.Point.Y:0}"), Name = names, Street = names, Position = j.Point, Extent = 12 }, true);
            var expected = model.Top("j", j.Point, 2 * Radius + 4, 160, trees: false);
            var own = Measure(j.Point, p => Paved(expected.ClassAt(p)));
            var area = new Measurement { Subject = subject, Quantity = "size", Unit = "m2", Tolerance = Math.Max(60, 0.3 * own.Area), VisiblePerUnit = 1 / Math.Sqrt(Math.Max(1, own.Area)) }.Add(c.FromPackage("roads", own.Area, 25));
            var arms = new Measurement { Subject = subject, Quantity = "arms", Unit = "arms", Tolerance = 0.5, VisiblePerUnit = 7 }.Add(c.FromPackage("roads", own.Arms, 0.2));
            void Add(Func<double, double, Reading> read, Func<P2, bool> paved)
            {
                var (size, count) = Measure(j.Point, paved);
                if (size < 20) return;
                area.Add(read(size, 25));
                arms.Add(read(count, 0.3));
            }
            if (frame is not null) Add((x, s) => new Reading(Stage.Capture, "capture", x, s), p => Paved(frame.ClassAt(p)));
            foreach (var l in here)
                Add((x, s) => c.Read(l, "width", x, s), l.Raster is { } r ? p => r.Nearest(p) is Classes.Road or Classes.Paint : p => l.Index.Query(Box.Around(p, 0.01)).Any(i => l.Features[i].Polygon?.Contains(p) == true));
            if (frame is not null) area.SampleWeight = arms.SampleWeight = frame.Weight;
            return new[] { area, arms }.Where(m => m.Readings.Count > 1).ToArray();
        }).ToList();
    }

    private static bool Paved(byte c) => c is Classes.Road or Classes.Paint;

    private static (double Area, int Arms) Measure(P2 centre, Func<P2, bool> paved)
    {
        const double Step = 0.5;
        int n = 0;
        for (double y = -Radius; y <= Radius; y += Step)
            for (double x = -Radius; x <= Radius; x += Step)
                if (x * x + y * y <= Radius * Radius && paved(centre + new P2(x, y))) n++;
        const int Around = 280;
        var ring = Enumerable.Range(0, Around).Select(i => paved(centre + P2.FromBearing(i * 360.0 / Around) * (Radius - 1))).ToArray();
        // Lanes with a strip of less than three metres between them belong to one arm.
        for (int i = 0; i < Around; i++)
            if (ring[i] && Enumerable.Range(2, 5).FirstOrDefault(k => ring[(i + k) % Around]) is > 0 and var next)
                for (int k = 1; k < next; k++) ring[(i + k) % Around] = true;
        int arms = 0, run = 0, start = Array.IndexOf(ring, false);
        if (start < 0) return (n * Step * Step, 1);
        for (int k = 1; k <= Around; k++)
        {
            if (ring[(start + k) % Around]) { run++; continue; }
            if (run >= 5) arms++;
            run = 0;
        }
        return (n * Step * Step, arms);
    }
}

public sealed class PaintCheck : IWorldCheck
{
    public string Theme => "paint";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        foreach (var stray in Strays(c)) yield return stray;
        var others = c.Others("paint").Where(l => l.Features.Count > 0).ToArray();
        if (others.Length == 0) yield break;
        var package = c.Package.First("paint");
        foreach (var road in c.Net.Roads.Where(r => r is { Driven: true, Length: > 40 }))
        {
            var stations = Lines.Stations(road.Line, 4, 15).Where(s => c.Area.Contains(s.Point)).ToList();
            if (stations.Count < 5) continue;
            var subject = c.Place(new Subject { Theme = "paint", Kind = road.Class, Id = $"paint:{road.Index}", Name = road.Name, Street = road.Name, Position = stations[stations.Count / 2].Point, Extent = 4, Along = road.Length }, true);
            var m = new Measurement { Subject = subject, Quantity = "centre_line", Unit = "", Tolerance = 0.5, Weight = road.Length };
            bool Line(Layer l, Station s) => l.Index.Query(Box.Around(s.Point, 1.5)).Any(i => l.Features[i].Line is { Length: > 1 } line && Enumerable.Range(1, line.Length - 1).Any(k => (Lines.Nearest(s.Point, line[k - 1], line[k]) - s.Point).Length < 1.5));
            static string Word(double share) => share > 0.3 ? "painted" : "none";
            if (package is not null) m.Add(c.FromPackage("paint", 0, 0.05, text: Word((double)stations.Count(s => Line(package, s)) / stations.Count)));
            foreach (var l in others.Where(l => l.Covers(subject.Position))) m.Add(c.Read(l, "paint", 0, 0.15, text: Word((double)stations.Count(s => Line(l, s)) / stations.Count)));
            var seen = stations.Select(s => (s, F: c.Tops.Where(t => t.Bounds.Grow(-3).Contains(s.Point)).OrderByDescending(t => t.TreesHidden).FirstOrDefault())).Where(p => p.F is not null).ToArray();
            if (seen.Length >= 5)
            {
                double share = (double)seen.Count(p => Enumerable.Range(-12, 25).Any(o => p.F!.ClassAt(p.s.Point + p.s.Direction.Right * (o * 0.1)) == Classes.Paint)) / seen.Length;
                var drawn = new Reading(Stage.Capture, "capture", 0, 0.1, Text: Word(share));
                m.Add(drawn);
                // Without paint in the package the drawing itself is what is compared with the real road.
                if (package is null) m.Add(drawn with { Stage = Stage.Package, Layer = "package" });
            }
            if (m.Of(Stage.Package) is not null && m.Readings.Count > 1) yield return m;
        }
    }

    // A centre line can only lie between two lanes. One that runs along the edge leads every driver astray.
    private static IEnumerable<Measurement> Strays(CheckContext c)
    {
        var roads = c.Net.Roads.ToDictionary(r => r.Index);
        foreach (var line in (c.Package.First("paint")?.Features ?? []).Where(f => f.Line.Length > 1 && f.Text("kind") == "centre" && c.Area.Contains(f.Centre)))
        {
            if (!roads.TryGetValue((int)line.Number("road", -1), out var road) || !double.IsFinite(road.Width)) continue;
            double lanes = Math.Max(2, road.Feature.Number("lanes", 2)), room = road.Width / 2 * (1 - 2 / lanes);
            // Near the ends the road widens into junctions, where its usual width says little.
            var off = Lines.Stations(line.Line, 4).Where(s => (s.Point - road.Line[0]).Length > 15 && (s.Point - road.Line[^1]).Length > 15)
                .Select(s => (s.Point, Off: Enumerable.Range(1, road.Line.Length - 1).Min(k => (Lines.Nearest(s.Point, road.Line[k - 1], road.Line[k]) - s.Point).Length) - room)).ToArray();
            if (off.Length < 3) continue;
            var ordered = off.OrderBy(o => o.Off).ToArray();
            var worst = ordered[(int)(0.8 * (ordered.Length - 1))];
            var subject = c.Place(new Subject { Theme = "paint", Kind = road.Class, Id = $"centre:{line.Index}", Name = road.Name, Street = road.Name, Position = worst.Point, Extent = 6, Along = off.Count(o => o.Off > 1.5) * 4 }, true);
            yield return new Measurement { Subject = subject, Quantity = "stray", Tolerance = 1.5, Weight = off.Length }.Add(c.FromPackage("paint", Math.Max(0, worst.Off), 0.2)).Add(new Reading(Stage.Source, "the lanes of the road", 0, 0.2));
        }
    }
}
