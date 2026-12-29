namespace GameEngine.WorldCheck.Checks;

public sealed class TreeCheck : IWorldCheck
{
    private const double Cell = 24, Least = 2.5;
    public string Theme => "trees";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        var canopy = c.Package.Of("canopy").Where(l => l.Raster is not null).OrderBy(l => l.Raster!.Spacing).FirstOrDefault();
        var single = c.Package.First("trees");
        if (canopy is null && single is null) return [];
        var buildings = c.Package.First("buildings");
        var others = c.Others("canopy").Where(l => l.Raster?.Spacing <= 2).ToArray();
        var surfaces = c.Others("surface_height").Where(l => l.Raster?.Spacing <= 1.5).ToArray();
        var cells = c.Net.Roads.Where(r => r.Driven).SelectMany(r => Lines.Stations(r.Line, 20)).Where(s => c.Area.Contains(s.Point))
            .SelectMany(s => new[] { -45.0, -22, 22, 45 }.Select(o => s.Point + s.Direction.Right * o)).Select(p => ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Y / Cell))).Distinct().Order().ToArray();
        if (c.Options.Quick) cells = [.. cells.Where((_, i) => i % 4 == 0)];

        bool Roof(P2 p) => buildings?.Index.Query(Box.Around(p, 1.5)).Any(i => buildings.Features[i].Polygon is { } b && (b.Contains(p) || b.NearestEdge(p).Distance < 1.5)) == true;
        double InPackage(P2 p)
        {
            double best = canopy is not null && canopy.Covers(p) ? canopy.Raster!.Nearest(p) : 0;
            if (single is not null)
                foreach (int i in single.Index.Query(Box.Around(p, 6)))
                    if (single.Features[i] is var t && (t.Point - p).Length <= t.Number("crown", 2)) best = Math.Max(best, t.Number("height", 6));
            return best;
        }

        return cells.AsParallel().AsOrdered().SelectMany(key =>
        {
            var points = new List<P2>();
            for (int y = 0; y < 12; y++) for (int x = 0; x < 12; x++) if (new P2((key.Item1 + (x + 0.5) / 12) * Cell, (key.Item2 + (y + 0.5) / 12) * Cell) is var p && !Roof(p)) points.Add(p);
            if (points.Count < 70) return Array.Empty<Measurement>();
            var centre = new P2((key.Item1 + 0.5) * Cell, (key.Item2 + 0.5) * Cell);
            var subject = c.Place(new Subject { Theme = "trees", Kind = "trees", Id = $"trees:{key.Item1},{key.Item2}", Position = centre, Extent = 9 });
            var cover = new Measurement { Subject = subject, Quantity = "cover", Unit = "%", Tolerance = 25, VisiblePerUnit = 0.12 };
            var height = new Measurement { Subject = subject, Quantity = "height", Tolerance = 4 };
            void Add(Func<double, double, string, Reading> read, Func<P2, double> tree, Func<P2, double>? top = null)
            {
                var z = points.Select(tree).Where(double.IsFinite).ToArray();
                if (z.Length < points.Count * 0.8) return;
                double share = 100.0 * z.Count(v => v > Least) / z.Length;
                cover.Add(read(share, 6, "cover"));
                if (share > 25) height.Add(read(Statistics.Quantile(points.Where(p => tree(p) > Least).Select(top ?? tree), 0.8), 1.5, "height"));
            }
            Add((x, s, _) => c.FromPackage("trees", x, s), InPackage);
            foreach (var l in others.Where(l => l.Covers(centre))) Add((x, s, q) => c.Read(l, q, x, s), l.Raster!.Nearest);
            foreach (var l in surfaces.Where(l => l.Covers(centre)))
                if (c.Others("terrain").FirstOrDefault(t => t.Raster?.Spacing <= 2 && t.Covers(centre)) is { } ground)
                    Add((x, s, q) => c.Read(l, q, x, s), p => Lowest(l.Raster!, p) - ground.Raster!.Sample(p), p => l.Raster!.Sample(p) - ground.Raster!.Sample(p));
            if (c.Tops.FirstOrDefault(t => !t.TreesHidden && t.Bounds.Contains(centre + new P2(Cell / 2, Cell / 2)) && t.Bounds.Contains(centre - new P2(Cell / 2, Cell / 2))) is { } frame)
            {
                cover.SampleWeight = height.SampleWeight = frame.Weight;
                Add((x, s, _) => new Reading(Stage.Capture, "capture", x, s), p => frame.ClassAt(p) == Classes.Tree ? !frame.HasHeights ? 6 : frame.HeightAt(p) - c.Ground(p) : 0);
            }
            return new[] { cover, height }.Where(m => m.Of(Stage.Package) is not null && m.Readings.Count > 1).ToArray();
        }).ToList();
    }

    // Wires along a street look like a hedge from above. They are thin, so some direction across them is low on both sides.
    private static double Lowest(Raster r, P2 p)
    {
        double z = r.Sample(p);
        foreach (var d in new[] { new P2(2, 0), new P2(0, 2), new P2(1.5, 1.5), new P2(1.5, -1.5) }) z = Math.Min(z, Math.Max(r.Sample(p + d), r.Sample(p - d)));
        return z;
    }
}

// Rows of parked vehicles stand about as high as scrub. On flat, mostly paved ground they are vehicles.
public sealed class LotCheck : IWorldCheck
{
    private const double Cell = 30;
    public string Theme => "parking";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        var cover = c.Package.Of("landcover").Where(l => l.Raster is not null).OrderBy(l => l.Raster!.Spacing).FirstOrDefault();
        var surface = c.Others("surface_height").FirstOrDefault(l => l.Raster?.Spacing <= 1.5);
        var ground = c.Others("terrain").FirstOrDefault(l => l.Raster?.Spacing <= 2);
        if (cover is null || surface is null || ground is null) return [];
        var cells = c.Net.Roads.Where(r => r.Driven).SelectMany(r => Lines.Stations(r.Line, 25)).Where(s => c.Area.Contains(s.Point))
            .SelectMany(s => new[] { -100.0, -70, -40, 0, 40, 70, 100 }.Select(o => s.Point + s.Direction.Right * o)).Select(p => ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Y / Cell))).Distinct().Order().ToArray();
        return cells.AsParallel().AsOrdered().Select(key =>
        {
            var points = Enumerable.Range(0, 225).Select(i => new P2((key.Item1 + (i % 15 + 0.5) / 15) * Cell, (key.Item2 + (i / 15 + 0.5) / 15) * Cell)).ToArray();
            var classes = points.Select(cover.Raster!.Nearest).ToArray();
            double paved = classes.Count(v => v is Classes.Other or Classes.Parking or Classes.Road) / 225.0;
            var bushes = points.Where((_, i) => classes[i] == Classes.Tree).ToArray();
            if (paved < 0.35) return null;
            double Above(P2 p) => surface.Raster!.Sample(p) - ground.Raster!.Sample(p);
            var middle = new P2((key.Item1 + 0.5) * Cell, (key.Item2 + 0.5) * Cell);
            var levels = points.Select(ground.Raster!.Sample).ToArray();
            if (levels.Any(z => !double.IsFinite(z)) || Statistics.Quantile(levels, 0.95) - Statistics.Quantile(levels, 0.05) > 1.5) return null;
            var high = bushes.Select(Above).ToArray();
            bool vehicles = bushes.Length >= 14 && Statistics.Quantile(high, 0.9) < 3.4 && high.Count(h => h is > 0.7 and < 3.2) > 0.55 * high.Length;
            var subject = c.Place(new Subject { Theme = "parking", Kind = "paved lot", Id = $"lot:{key.Item1},{key.Item2}", Position = bushes.Length > 0 ? bushes[bushes.Length / 2] : middle, Extent = 10 });
            var m = new Measurement { Subject = subject, Quantity = "lot", Unit = "%", Tolerance = 5, VisiblePerUnit = 0.3 }.Add(c.FromPackage("landcover", vehicles ? 100.0 * bushes.Length / 225 : 0, 1)).Add(c.Read(surface, "cover", 0, 1));
            return m;
        }).OfType<Measurement>().ToList();
    }
}

// Overhead wires are the classic false tree: high points in a thin, straight, continuous line.
public sealed class WireCheck : IWorldCheck
{
    public string Theme => "wires";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        if (c.Package.First("trees") is not { } trees || trees.Features.Count == 0) return [];
        var surface = c.Others("surface_height").FirstOrDefault(l => l.Raster?.Spacing <= 1.5);
        if (surface is null) return [];
        return trees.Features.Where(t => t.Polygon is null && c.Area.Contains(t.Point) && surface.Covers(t.Point)).GroupBy(t => ((int)Math.Floor(t.Point.X / 80), (int)Math.Floor(t.Point.Y / 80))).OrderBy(g => g.Key).AsParallel().AsOrdered().Select(g =>
        {
            var wires = g.Where(t => IsWire(c, surface, t.Point)).ToArray();
            var at = wires.Length > 0 ? wires[wires.Length / 2].Point : g.First().Point;
            var subject = c.Place(new Subject { Theme = "trees", Kind = "single trees", Name = "trees", Id = $"wires:{g.Key.Item1},{g.Key.Item2}", Position = at, Extent = 8, Along = wires.Length * 8 });
            return new Measurement { Subject = subject, Quantity = "wires", Unit = "trees", Tolerance = 2.5, VisiblePerUnit = 0.8, Weight = g.Count() }.Add(c.FromPackage("trees", wires.Length)).Add(c.Read(surface, "class", 0, 1));
        }).ToList();
    }

    public static bool IsWire(CheckContext c, Layer surface, P2 p)
    {
        double Z(P2 q) => surface.Raster!.Sample(q);
        double ground = c.Ground(p), top = Z(p) - ground;
        if (top < 3) return false;
        for (int a = 0; a < 180; a += 15)
        {
            var along = P2.FromBearing(a);
            if (Math.Max(Z(p + along.Right * 2.5), Z(p - along.Right * 2.5)) - ground > 0.45 * top) continue;
            var line = Enumerable.Range(-8, 17).Where(k => Math.Abs(k) > 1).Select(k => Z(p + along * k) - ground).ToArray();
            if (line.Count(z => z > 0.6 * top) >= 13) return true;
        }
        return false;
    }
}

public sealed class WaterCheck : IWorldCheck
{
    public string Theme => "water";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        if (c.Package.First("water") is not { } package) yield break;
        var others = c.Others("water").Where(l => l.Features.Count > 0).ToArray();
        foreach (var f in package.Features.Where(f => f.Polygon is { Area: > 60 } && c.Area.Overlaps(f.Bounds)))
        {
            var near = c.Net.Nearest(f.Centre, 400, r => r.Driven);
            var shore = near is null ? f.Centre : f.Polygon!.NearestEdge(near.Value.Point).Point;
            var subject = c.Place(new Subject { Theme = "water", Kind = f.Text("kind", "water"), Id = $"water:{f.Index}", Name = f.Text("name"), Position = shore, Extent = Math.Min(40, Math.Sqrt(f.Polygon!.Area)) });
            var presence = new Measurement { Subject = subject, Quantity = "presence", Unit = "", Tolerance = 0.5 }.Add(c.FromPackage("water", 1));
            var size = new Measurement { Subject = subject, Quantity = "size", Unit = "m2", Tolerance = Math.Max(40, 0.2 * f.Polygon!.Area), VisiblePerUnit = 0.5 / Math.Sqrt(f.Polygon.Area) }.Add(c.FromPackage("water", f.Polygon.Area));
            foreach (var layer in others.Where(l => l.Covers(f.Centre)))
            {
                var twins = layer.Index.Query(f.Bounds).Select(i => layer.Features[i]).Where(o => o.Polygon is { } p && Mask.Overlap(p, f.Polygon) > 0.2 * Math.Min(p.Area, f.Polygon.Area)).ToArray();
                if (twins.Length > 0 || layer.Complete(f.Polygon.Area)) presence.Add(c.Read(layer, "presence", twins.Length > 0 ? 1 : 0, 0.2));
                if (twins.Length == 1) size.Add(c.Read(layer, "size", twins[0].Polygon!.Area, 0.04 * f.Polygon.Area));
            }
            var seen = c.Tops.Where(t => t.Bounds.Overlaps(f.Bounds)).ToArray();
            if (seen.Length > 0)
            {
                int inside = 0, wet = 0;
                foreach (var t in seen) for (int i = 0; i < t.Class.Length; i += 61) if (f.Polygon.Contains(t.At(i)) && f.Polygon.NearestEdge(t.At(i)).Distance > 1.5 && t.Class[i] != Classes.Tree) { inside++; if (t.Class[i] == Classes.Water) wet++; }
                if (inside > 40) presence.Add(new Reading(Stage.Capture, "capture", wet > 0.5 * inside ? 1 : 0, 0.1));
            }
            if (presence.Readings.Count > 1) yield return presence;
            if (size.Readings.Count > 1) yield return size;
        }
        foreach (var layer in others)
            foreach (var f in layer.Features.Where(f => f.Polygon is { Area: > 100 } && c.Area.Contains(f.Centre) && !package.Index.Query(f.Bounds).Any(i => package.Features[i].Polygon is { } p && Mask.Overlap(p, f.Polygon) > 0.1 * Math.Min(p.Area, f.Polygon.Area))))
            {
                var subject = c.Place(new Subject { Theme = "water", Kind = f.Text("kind", "water"), Id = $"{layer.Id}:{f.Index}", Name = f.Text("name"), Position = f.Centre, Extent = Math.Min(40, Math.Sqrt(f.Polygon!.Area)) });
                yield return new Measurement { Subject = subject, Quantity = "presence", Unit = "", Tolerance = 0.5 }.Add(c.FromPackage("water", 0)).Add(c.Read(layer, "presence", 1, 0.2, feature: f));
            }
    }
}

public sealed class TerrainCheck : IWorldCheck
{
    public string Theme => "terrain";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        if (c.Terrain.Count == 0) return [];
        var others = c.Others("terrain").Where(l => l.Raster is not null).ToArray();
        if (others.Length == 0 && c.Tops.Count == 0) return [];
        var places = c.Net.Roads.Where(r => r.Driven).SelectMany(r => Lines.Stations(r.Line, c.Options.Quick ? 80 : 40)).Where(s => c.Area.Contains(s.Point))
            .SelectMany(s => new[] { (Kind: "road", Off: 0.0), (Kind: "roadside", Off: 14.0), (Kind: "roadside", Off: -14.0), (Kind: "open land", Off: 45.0) }.Select(o => (o.Kind, At: s.Point + s.Direction.Right * o.Off))).ToArray();
        return places.AsParallel().AsOrdered().Select((p, i) =>
        {
            var around = new[] { p.At, p.At + new P2(3, 0), p.At + new P2(-3, 0), p.At + new P2(0, 3), p.At + new P2(0, -3) };
            var m = new Measurement { Subject = c.Place(new Subject { Theme = "terrain", Kind = p.Kind, Id = $"terrain:{i}", Position = p.At, Extent = 6 }), Quantity = "height", Tolerance = p.Kind == "road" ? 0.3 : 0.5 };
            double z = Statistics.Median(around.Select(c.Ground));
            m.Add(c.FromPackage("terrain", 0, 0.05));
            foreach (var l in others.Where(l => l.Covers(p.At))) m.Add(c.Read(l, "height", Statistics.Median(around.Select(l.Raster!.Sample)) - z, Math.Max(0.08, l.Info.HeightAccuracyM)));
            if (c.Tops.FirstOrDefault(t => t.Bounds.Contains(p.At)) is { HasHeights: true } frame && frame.ClassAt(p.At) is Classes.Ground or Classes.Road or Classes.Paint or Classes.Kerb or Classes.Parking)
            {
                m.Add(new Reading(Stage.Capture, "capture", frame.HeightAt(p.At) - c.Ground(p.At), 0.05));
                m.SampleWeight = frame.Weight;
            }
            return m;
        }).Where(m => m.Readings.Count > 1).ToList();
    }
}

public sealed class PointCheck(string theme, double reach, double tolerance) : IWorldCheck
{
    public string Theme => theme;

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        var package = c.Package.First(theme);
        var others = c.Others(theme).Where(l => l.Features.Count > 0).ToArray();
        byte cls = theme == "poles" ? Classes.Pole : Classes.Sign;
        if (package is null && others.Length == 0) return [];
        var results = new List<Measurement>();
        Measurement New(Subject s, string quantity, double limit, string unit = "m") => new() { Subject = s, Quantity = quantity, Unit = unit, Tolerance = limit };
        Subject Where(Feature f, string id) => c.Place(new Subject { Theme = theme, Kind = f.Text("kind", theme.TrimEnd('s')), Id = id, Position = f.Point, Extent = theme == "poles" ? 3 : 1.5 });
        foreach (var f in (package?.Features ?? []).Where(f => c.Area.Contains(f.Point)))
        {
            var s = Where(f, $"{theme}:{f.Index}");
            var presence = New(s, "presence", 0.5, "").Add(c.FromPackage(theme, 1));
            var position = New(s, "position", tolerance).Add(c.FromPackage(theme, 0));
            var height = New(s, "height", 1.5).Add(c.FromPackage(theme, f.Number("height")));
            foreach (var layer in others.Where(l => l.Covers(f.Point)))
            {
                var near = layer.Index.Query(Box.Around(f.Point, reach)).Select(i => layer.Features[i]).Where(o => (o.Point - f.Point).Length <= reach).OrderBy(o => (o.Point - f.Point).Length).FirstOrDefault();
                if (near is not null || layer.Complete()) presence.Add(c.Read(layer, "presence", near is null ? 0 : 1, 0.2));
                if (near is null) continue;
                position.Add(c.Read(layer, "position", near.Point.X - f.Point.X, layer.Accuracy, near.Point.Y - f.Point.Y));
                height.Add(c.Read(layer, "height", near.Number("height"), layer.Info.HeightAccuracyM));
            }
            if (c.Tops.FirstOrDefault(t => t.TreesHidden && t.Bounds.Grow(-2).Contains(f.Point)) is { } frame)
            {
                int r = (int)Math.Ceiling(1 / frame.Step), at = frame.Pixel(f.Point);
                bool seen = false;
                for (int y = -r; y <= r && !seen; y++) for (int x = -r; x <= r && !seen; x++) seen = frame.Class[at + y * frame.Width + x] == cls;
                presence.Add(new Reading(Stage.Capture, "capture", seen ? 1 : 0, 0.1));
                presence.SampleWeight = frame.Weight;
            }
            results.AddRange(new[] { presence, position, height }.Where(m => m.Of(Stage.Package) is not null && m.Readings.Count > 1));
        }
        foreach (var layer in others)
            foreach (var f in layer.Features.Where(f => c.Area.Contains(f.Point) && package?.Index.Query(Box.Around(f.Point, reach)).Any(i => (package.Features[i].Point - f.Point).Length <= reach) != true && c.Net.Nearest(f.Point, 30, r => r.Driven) is not null))
                results.Add(New(Where(f, $"{layer.Id}:{f.Index}"), "presence", 0.5, "").Add(c.FromPackage(theme, 0)).Add(c.Read(layer, "presence", 1, 0.2, feature: f)));
        return results;
    }
}
