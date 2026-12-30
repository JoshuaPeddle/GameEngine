using GameEngine.WorldCheck.Measuring;

namespace GameEngine.WorldCheck.Checks;

public sealed class RoadCheck : IWorldCheck
{
    private const double Chunk = 120;
    public string Theme => "roads";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        var others = c.Others("roads").Select(l => (Layer: l, Net: new RoadNet(l), Shift: c.Shift(l))).ToArray();
        var isOpen = Open(c);
        var results = c.Net.Roads.AsParallel().AsOrdered().SelectMany(road => Pieces(c, road).SelectMany(p => Measure(c, road, p.Id, p.Stations, others, isOpen))).ToList();
        Corroborate(results);
        results.AddRange(Missing(c, others));
        return results;
    }

    // Far from the stored line a yard, a path or the next street can look like the road. A real error of that size goes on along the street.
    private static void Corroborate(List<Measurement> results)
    {
        const double Far = 6;
        P2 Shift(Measurement m, Reading r) => m.Across * r.X;
        var far = results.Where(m => m.Quantity == "offset").SelectMany(m => m.Readings.Where(r => r.Direct && Math.Abs(r.X) > Far).Select(r => (M: m, R: r))).ToArray();
        foreach (var (m, r) in far)
            if (!far.Any(o => o.M != m && o.R.Layer == r.Layer && (o.M.Subject.Position - m.Subject.Position).Length < 250 && (Shift(o.M, o.R) - Shift(m, r)).Length < 6)) m.Replace(r, r with { Alone = true });
    }

    // The stretch of road behind a finding, for its picture.
    public static List<Station> StretchOf(CheckContext c, string subject)
    {
        if (!subject.StartsWith("road:", StringComparison.Ordinal) || !int.TryParse(subject[5..].Split('/', '#')[0], out int index)) return [];
        var isOpen = Open(c);
        return c.Net.Roads.FirstOrDefault(r => r.Index == index) is { } road ? [.. Pieces(c, road).Where(p => p.Id == subject).SelectMany(p => p.Stations).Where(s => isOpen(road, s))] : [];
    }

    // Away from junctions and from roads that run into or beside this one, where nobody can say which edge belongs to which.
    private static Func<Road, Station, bool> Open(CheckContext c)
    {
        static double Half(Road r) => (double.IsFinite(r.Width) ? r.Width : 6) / 2;
        var ends = c.Net.Junctions.Select(j => (j.Point, Radius: j.Roads.Max(i => Half(c.Net.Roads[i])) + 9)).ToArray();
        var index = new SpatialIndex(ends.Select(e => Box.Around(e.Point, e.Radius)));
        return (road, s) => !index.Query(Box.Around(s.Point, 0.1)).Any(i => (ends[i].Point - s.Point).Length < ends[i].Radius)
            && (c.Net.Nearest(s.Point, 14, r => r.Index != road.Index) is not { } b || b.Distance > Half(road) + Half(b.Road) + 1.5);
    }

    private static IEnumerable<(string Id, List<Station> Stations)> Pieces(CheckContext c, Road road)
    {
        var stations = Lines.Stations(road.Line, 5).Where(s => c.Area.Contains(s.Point)).ToList();
        if (stations.Count == 0) yield break;
        int pieces = Math.Max(1, (int)Math.Round(road.Length / Chunk));
        foreach (var g in stations.GroupBy(s => Math.Min(pieces - 1, (int)(s.Along / road.Length * pieces))))
            yield return ($"road:{road.Index}/{g.Key}", [.. g]);
    }

    private static List<Measurement> Measure(CheckContext c, Road road, string id, List<Station> stations, (Layer Layer, RoadNet Net, P2 Shift)[] others, Func<Road, Station, bool> isOpen)
    {
        var results = new List<Measurement>();
        double length = stations.Count * 5;
        Measurement New(string quantity, double tolerance, string unit = "m", double visible = 1, bool bound = false) => new()
        {
            Quantity = quantity, Tolerance = tolerance, Unit = unit, VisiblePerUnit = visible, UpperBound = bound, Weight = length, Across = stations[stations.Count / 2].Direction.Right,
            Subject = c.Place(new Subject { Theme = "roads", Kind = road.Class, Id = id, Name = road.Name, Street = road.Name, Position = stations[stations.Count / 2].Point, Extent = 10, Along = length }, onRoad: road.Driven)
        };
        void Keep(Measurement m) { if (m.Readings.Count > 1) results.Add(m); }

        var open = stations.Where(s => isOpen(road, s)).ToList();
        var presence = New("presence", 0.5, "").Add(c.FromPackage("roads", 1));
        var offset = New("offset", 1.5).Add(c.FromPackage("roads", 0));
        var surface = New("surface", 0.5, "", 0.3).Add(c.FromPackage("roads", 0, 0.05, text: road.Feature.Text("surface") is { Length: > 0 } s0 ? s0 : null));
        var lanes = New("lanes", 0.5, "lanes", 3.5).Add(c.FromPackage("roads", road.Feature.Number("lanes")));
        var width = New("width", 0.8).Add(c.FromPackage("roads", road.Width));
        foreach (var (layer, net, shift) in others)
        {
            var covered = stations.Where(s => layer.Covers(s.Point + shift)).ToList();
            if (covered.Count < Math.Max(2, stations.Count / 2)) continue;
            var hits = covered.Select(s => (S: s, Hit: net.Nearest(s.Point + shift, 12, along: s.Direction))).Where(h => h.Hit is not null).ToArray();
            double matched = (double)hits.Length / covered.Count;
            if (matched > 0.6 || matched < 0.3 && layer.Complete()) presence.Add(c.Read(layer, "presence", matched > 0.5 ? 1 : 0, 0.2));
            if (matched < 0.5) continue;
            var laterals = hits.Select(h => (h.Hit!.Value.Point - shift - h.S.Point).Dot(h.S.Direction.Right)).ToArray();
            double sigma = c.IsSource(layer) && layer.Built("position") ? 0.3 : layer.Accuracy;
            var across = stations[stations.Count / 2].Direction.Right;
            offset.Add(c.Read(layer, "position", Statistics.Median(laterals), Math.Sqrt(sigma * sigma + Math.Pow(Statistics.MedianError(laterals, 0.1), 2))) with { Removed = new P2(shift.Dot(across), 0) });
            var other = hits.GroupBy(h => h.Hit!.Value.Road).MaxBy(g => g.Count())!.Key;
            if (other.Feature.Text("surface") is { Length: > 0 } text) surface.Add(c.Read(layer, "surface", 0, 0.1, text: text));
            if (double.IsFinite(other.Feature.Number("lanes"))) lanes.Add(c.Read(layer, "lanes", other.Feature.Number("lanes"), 0.2));
            if (double.IsFinite(other.Width) && !other.Feature.Estimated("width")) width.Add(c.Read(layer, "width", other.Width, layer.Built("width") ? 0.05 : 0.5));
        }

        foreach (var layer in c.Others("road_surface").Concat(c.Others("landcover").Where(l => l.Raster?.Spacing <= 1)))
        {
            var at = open.Where(s => layer.Covers(s.Point)).ToList();
            if (at.Count < 3) continue;
            double step = layer.Raster is { } r ? r.Spacing / 2 : 0.1;
            Func<P2, bool?> paved = layer.Raster is { } raster
                ? p => raster.Nearest(p) is var v && double.IsFinite(v) ? v is Classes.Road or Classes.Paint : null
                : p => layer.Index.Query(Box.Around(p, 0.01)).Any(i => layer.Features[i].Polygon?.Contains(p) == true);
            if (Profiles.Surface(at, paved, step) is not { } e) continue;
            width.Add(c.Read(layer, "width", e.Width, Math.Max(e.Sigma, (layer.Raster?.Spacing ?? 0.2) * 0.5)));
            if (c.Others("roads").All(o => o.Family != layer.Family)) offset.Add(c.Read(layer, "position", e.Offset, layer.Accuracy));
        }
        foreach (var layer in c.Others("image").Concat(c.Others("intensity")).Where(l => l.Raster?.Spacing <= 1))
            if (open.Where(s => layer.Covers(s.Point)).ToList() is { Count: >= 6 } at && Profiles.Contrast(at, layer.Raster!) is { } e)
            {
                width.Add(c.Read(layer, "width", e.Width, Math.Max(e.Sigma, 0.35)));
                offset.Add(c.Read(layer, "position", e.Offset, Math.Max(layer.Accuracy, e.Sigma)));
            }

        var drawn = Drawn(c, open);
        if (drawn is { } d)
        {
            foreach (var m in new[] { width, offset }) m.SampleWeight = d.Weight;
            width.Add(new Reading(Stage.Capture, "capture", d.Edges.Width, d.Edges.Sigma));
            offset.Add(new Reading(Stage.Capture, "capture", d.Edges.Offset, d.Edges.Sigma));
            var height = New("height", 0.15).Add(c.FromPackage("roads", 0, 0.03)).Add(new Reading(Stage.Capture, "capture", d.Lift, 0.03));
            height.SampleWeight = d.Weight;
            // The deck of a bridge is not on the ground, and neither is a road that is seen under one.
            if (!road.Bridge && !open.Any(s => c.Net.Nearest(s.Point, 20, r => r.Bridge) is not null)) Keep(height);
        }
        else if (open.Count >= 4 && Frames(c, open) is { Count: >= 4 } seen && seen.Count(s => s.Frame.ClassAt(s.At.Point) is Classes.Road or Classes.Paint) < seen.Count * 0.3)
            presence.Add(new Reading(Stage.Capture, "capture", 0, 0.1));

        if (!road.Bridge && double.IsFinite(road.Width))
        {
            var platform = New("platform", 1, bound: true).Add(drawn is { } w ? new Reading(Stage.Package, "package", w.Edges.Width, w.Edges.Sigma) : c.FromPackage("roads", road.Width));
            foreach (var layer in c.Others("terrain").Where(l => l.Raster?.Spacing <= 1))
            {
                if (open.Where(s => layer.Covers(s.Point)).ToList() is not { Count: >= 8 } at || Bed(c, road, at, layer.Raster!) is not { } bed) continue;
                // Much wider smooth ground is a car park or a field beside the road, not the road.
                if (bed.Edges.Width > road.Width + 5.5) continue;
                // Kerb to kerb includes the gutters and an embankment includes its shoulders, so both only say how wide the paving can be at most.
                platform.Add(c.Read(layer, "width", bed.Edges.Width, bed.Edges.Sigma));
                double lawn = Math.Max(0, bed.Edges.Width - road.Width - 0.5) / 2;
                offset.Add(c.Read(layer, "position", bed.Edges.Offset, Math.Sqrt(bed.CentreSigma * bed.CentreSigma + lawn * lawn)) with { Trust = Trust(bed), How = How(bed) });
            }
            Keep(platform);
        }
        foreach (var m in new[] { presence, offset, surface, lanes, width }) Keep(m);
        return results;
    }

    // Rough values from real ground: near the line about one bed in twenty was something else, far from it about half.
    private static double Trust(RoadBed bed) => bed.Aside == 0 ? 1 : bed.Aside > 7 ? 0.5 : 0.85;

    private static string How(RoadBed bed) => bed.Aside == 0 ? "" : FormattableString.Invariant($"The road bed was not on the stored line; a wider search found one {bed.Aside:0.0} m beside the stored line. It may be a yard, a path or other smooth ground, so look at the picture.");

    // Looks on the stored line and to both sides, because a street can be mapped a whole house front away from the real one. The steps
    // near the line are small: a street with six metres between its kerbs no longer contains a line that is three metres off.
    // Beside the line only a kerbed bed about as wide as the road counts, and not one that belongs to another road.
    private static RoadBed? Bed(CheckContext c, Road road, List<Station> at, Raster ground)
    {
        var here = Profiles.Bed(at, ground);
        if (here is { Kerbed: true }) return here;
        foreach (var steps in new double[][] { [2.5, -2.5, 5, -5], [7.5, -7.5], [11, -11], [16, -16] })
        {
            if (steps.Select(Beside).Where(b => b is not null).OrderBy(b => Math.Abs(b!.Value.Edges.Offset)).FirstOrDefault() is { } found) return found;
            if (here is not null) return here;
        }
        return null;

        RoadBed? Beside(double aside)
        {
            var moved = at.Select(s => s with { Point = s.Point + s.Direction.Right * aside }).ToList();
            if (Profiles.Bed(moved, ground) is not { Kerbed: true } bed || bed.Edges.Width < 0.65 * road.Width || bed.Edges.Width > 1.5 * road.Width) return null;
            double centre = aside + bed.Edges.Offset, half = bed.Edges.Width / 2;
            var middle = at[at.Count / 2];
            if (Math.Abs(centre) > 20 || Math.Abs(centre) > 3 && c.Net.Nearest(middle.Point + middle.Direction.Right * centre, Math.Min(8, Math.Abs(centre)), r => r.Index != road.Index, middle.Direction) is not null) return null;
            return bed with { Edges = new Edges(half - centre, half + centre, bed.Edges.Sigma, bed.Edges.Stations), CentreSigma = Math.Abs(centre) > 7 ? Math.Max(bed.CentreSigma, 1) : bed.CentreSigma, Aside = Math.Abs(centre) };
        }
    }

    private static List<(Station At, CaptureFrame Frame)> Frames(CheckContext c, List<Station> stations)
    {
        var seen = new List<(Station, CaptureFrame)>();
        foreach (var s in stations)
            if (c.Tops.Where(t => t.Bounds.Grow(-Profiles.Reach).Contains(s.Point)).OrderByDescending(t => t.TreesHidden).FirstOrDefault() is { } frame) seen.Add((s, frame));
        return seen;
    }

    private static (Edges Edges, double Lift, double Weight)? Drawn(CheckContext c, List<Station> open)
    {
        var at = Frames(c, open);
        if (at.Count < 4) return null;
        var frames = at.Select(a => a.Frame).Distinct().ToArray();
        bool? Paved(P2 p) => frames.FirstOrDefault(f => f.Pixel(p) >= 0) is { } f ? f.ClassAt(p) is Classes.Road or Classes.Paint : null;
        if (Profiles.Surface([.. at.Select(a => a.At)], Paved, frames[0].Step) is not { } e) return null;
        var lifts = at.Select(a => a.Frame.HeightAt(a.At.Point) - c.Ground(a.At.Point)).Where(double.IsFinite).ToArray();
        return (e, lifts.Length > 0 ? Statistics.Median(lifts) : double.NaN, frames.Max(f => f.Weight));
    }

    private static List<Measurement> Missing(CheckContext c, (Layer Layer, RoadNet Net, P2 Shift)[] others)
    {
        var results = new List<(Measurement M, P2[] At)>();
        foreach (var (layer, net, shift) in others.OrderByDescending(o => c.IsSource(o.Layer)))
            foreach (var road in net.Roads)
            {
                var stations = Lines.Stations(road.Line, 10).Select(s => s with { Point = s.Point - shift }).Where(s => c.Area.Contains(s.Point)).ToArray();
                var lost = stations.Where(s => c.Net.Nearest(s.Point, 12, along: s.Direction) is null && c.Net.Nearest(s.Point, 5) is null).ToArray();
                if (lost.Length < 3 || lost.Length < 0.4 * stations.Length) continue;
                var at = lost[lost.Length / 2].Point;
                if (results.FirstOrDefault(r => r.At.Any(p => (p - at).Length < 15)) is { M: not null } same) { same.M.Add(c.Read(layer, "presence", 1, 0.2)); continue; }
                var subject = c.Place(new Subject { Theme = "roads", Kind = road.Class, Id = $"{layer.Id}:{road.Index}", Name = road.Name, Position = at, Extent = 6, Along = lost.Length * 10 });
                results.Add((new Measurement { Subject = subject, Quantity = "presence", Unit = "", Tolerance = 0.5, Weight = lost.Length * 10 }.Add(c.FromPackage("roads", 0)).Add(c.Read(layer, "presence", 1, 0.2)), [.. lost.Select(l => l.Point)]));
            }
        return [.. results.Select(r => r.M)];
    }
}
