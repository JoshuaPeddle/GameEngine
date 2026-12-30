namespace GameEngine.WorldCheck.Checks;

// Needs no evidence at all: nature and people do not line things up along the grid lines of a map file, but tiled processing does.
public sealed class SeamCheck : IWorldCheck
{
    public string Theme => "seams";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        foreach (string theme in new[] { "trees", "poles", "signs" })
            if (c.Package.First(theme) is { } layer)
                foreach (var m in new[] { true, false }.SelectMany(alongY => Lined(c, theme, [.. layer.Features.Where(f => f.Polygon is null && f.Line.Length == 0).Select(f => f.Point)], alongY))) yield return m;
        foreach (var layer in c.Package.Layers.Where(l => l.Raster is not null && l.Theme is "terrain" or "canopy"))
            foreach (var m in Steps(c, layer)) yield return m;
    }

    private static List<Measurement> Lined(CheckContext c, string theme, P2[] points, bool alongY)
    {
        const double Long = 300, Wide = 4;
        var found = new List<Measurement>();
        double Across(P2 p) => alongY ? p.X : p.Y;
        double Along(P2 p) => alongY ? p.Y : p.X;
        foreach (var strip in points.GroupBy(p => (int)Math.Floor(Along(p) / Long)))
        {
            var sorted = strip.Select(Across).Order().ToArray();
            int Count(double from, double to) => Below(sorted, to) - Below(sorted, from);
            foreach (double width in new[] { 1.0, Wide })
            {
                double skip = double.MinValue;
                foreach (double start in sorted.Select(v => Math.Round(v - width / 2, 1)).Distinct())
                {
                    int here = Count(start, start + width);
                    if (here < 8 || start < skip) continue;
// The busy neighbours count, not the usual ones: the edge of a wood along a road is crowded over many metres, a seam over one.
                    double expected = Math.Max(0.5, Enumerable.Range(-10, 21).Where(k => Math.Abs(k) > 1).Select(k => (double)Count(start + k * width, start + (k + 1) * width)).Order().ElementAt(16));
                    // Poisson bound, strict enough for the hundreds of thousands of strips that a large map holds.
                    double unlikely = here * Math.Log(here / expected) - (here - expected);
                    if (here < 2.5 * expected || unlikely < 14) continue;
                    skip = start + Wide * 2;
                    var middle = strip.Where(p => Across(p) >= start && Across(p) < start + width).OrderBy(Along).ToArray();
                    var at = middle[middle.Length / 2];
                    if (theme == "trees" && c.Others("surface_height").FirstOrDefault(l => l.Raster?.Spacing <= 1.5 && l.Covers(at)) is { } surface && middle.Count(p => WireCheck.IsWire(c, surface, p)) * 3 > middle.Length) continue;
                    if (found.Any(f => Math.Abs(Across(f.Subject.Position) - Across(at)) < Wide * 2 && Math.Abs(Along(f.Subject.Position) - Along(at)) < Long)) continue;
                    var subject = c.Place(new Subject { Theme = theme, Kind = theme, Name = theme, Id = FormattableString.Invariant($"line:{theme}:{at.X:0},{at.Y:0}"), Position = at, Extent = 8, Along = Long });
                    found.Add(new Measurement { Subject = subject, Quantity = "lined_up", Unit = theme, Tolerance = 0.5 }.Add(c.FromPackage(theme, here)).Add(new Reading(Stage.Source, "their neighbourhood", expected, Math.Sqrt(expected))));
                }
            }
        }
        return found;
    }

    private static int Below(double[] sorted, double value)
    {
        int i = Array.BinarySearch(sorted, value);
        if (i < 0) return ~i;
        while (i > 0 && sorted[i - 1] == value) i--;
        return i;
    }

    private static IEnumerable<Measurement> Steps(CheckContext c, Layer layer)
    {
        var r = layer.Raster!;
        const int Block = 256;
        foreach (bool columns in new[] { true, false })
        {
            int across = columns ? r.Width : r.Height, along = columns ? r.Height : r.Width;
            for (int from = 0; from + Block <= along; from += Block)
            {
                int start = from;
                var bend = new double[across];
                Parallel.For(1, across - 2, i =>
                {
                    double sum = 0;
                    for (int k = start; k < start + Block; k += 2)
                    {
                        double Z(int o) => columns ? r.At(i + o, k) : r.At(k, i + o);
                        double d = Math.Abs(Z(1) - Z(0)) - (Math.Abs(Z(0) - Z(-1)) + Math.Abs(Z(2) - Z(1))) / 2;
                        if (double.IsFinite(d)) sum += Math.Clamp(d, -3, 3);
                    }
                    bend[i] = sum / (Block / 2);
                });
                double noise = Math.Max(0.02, Statistics.Spread(bend));
                for (int i = 3; i < across - 4; i++)
                {
                    if (bend[i] < 12 * noise || bend[i] < (layer.Theme == "canopy" ? 1.5 : 0.3)) continue;
                    var at = columns ? new P2(r.West + (i + 0.5) * r.Spacing, r.North - (start + Block / 2) * r.Spacing) : new P2(r.West + (start + Block / 2) * r.Spacing, r.North - (i + 0.5) * r.Spacing);
                    if (!c.Area.Contains(at)) continue;
                    var subject = c.Place(new Subject { Theme = layer.Theme, Kind = "seam", Name = layer.Id, Id = FormattableString.Invariant($"step:{layer.Id}:{at.X:0},{at.Y:0}"), Position = at, Extent = 8, Along = Block * r.Spacing });
                    yield return new Measurement { Subject = subject, Quantity = "step", Tolerance = 0.2 }.Add(c.FromPackage(layer.Theme, bend[i], noise)).Add(new Reading(Stage.Source, "the next columns", 0, noise));
                }
            }
        }
    }
}

// Mistakes that show in the drawn picture alone.
public sealed class SurfaceCheck : IWorldCheck
{
    public string Theme => "surface";

    public IEnumerable<Measurement> Run(CheckContext c) => c.Tops.Where(t => t.TreesHidden).AsParallel().AsOrdered().WithDegreeOfParallelism(4).SelectMany(t => Mouths(c, t).Concat(Joints(c, t)).ToArray()).DistinctBy(m => (m.Subject.Id, m.Quantity)).ToList();

    private static IEnumerable<Measurement> Mouths(CheckContext c, CaptureFrame t)
    {
        foreach (var j in c.Net.Junctions.Where(j => t.Bounds.Grow(-14).Contains(j.Point)))
            foreach (int i in j.Roads.Distinct())
            {
                var arm = c.Net.Roads[i];
                var line = (arm.Line[0] - j.Point).Length < 1 ? arm.Line : [.. arm.Line.Reverse()];
                if (Lines.Stations(line, 1).FirstOrDefault(s => s.Along > 9) is not { Along: > 0 } inside) continue;
                var into = (inside.Point - j.Point).Unit;
                var through = j.Roads.Where(o => o != i).Select(o => c.Net.Roads[o]).Where(o => o.Driven && RoadNet.Traffic(o.Class) >= RoadNet.Traffic(arm.Class)).ToArray();
                if (through.Length < 2 || !arm.Driven) continue;
                var ways = through.Select(o => ((o.Line[0] - j.Point).Length < 1 ? o.Line : o.Line.Reverse().ToArray()) is var l && Lines.Stations(l, 1).FirstOrDefault(s => s.Along > 9) is { Along: > 0 } s ? (s.Point - j.Point).Unit : default).ToArray();
                if (!ways.Any(a => ways.Any(b => a.Dot(b) < -0.9))) continue;
                var major = ways.First(a => ways.Any(b => a.Dot(b) < -0.9));
                double slant = Math.Abs(into.Cross(major));
                if (slant < 0.35) continue;
                double edge = through.Max(o => o.Width) / 2, half = arm.Width / 2 * 0.8 / slant, worst = 0;
                for (double d = edge - 1; d <= edge + 0.8; d += t.Step)
                {
                    var middle = j.Point + into * (d / slant);
                    var across = Enumerable.Range(0, 24).Select(k => t.ClassAt(middle + major * ((k / 23.0 * 2 - 1) * half)) == Classes.Paint).ToArray();
                    worst = Math.Max(worst, across.Count(a => a) / 24.0);
                }
                var subject = c.Place(new Subject { Theme = "junctions", Kind = "side road", Name = arm.Name, Street = arm.Name, Id = FormattableString.Invariant($"mouth:{arm.Index}@{j.Point.X:0},{j.Point.Y:0}"), Position = j.Point + into * (edge / slant), Extent = arm.Width }, true);
                yield return new Measurement { Subject = subject, Quantity = "mouth", SampleWeight = t.Weight, Unit = "", Tolerance = 0.5, VisiblePerUnit = 0.5 }.Add(c.FromPackage("roads", 0, 0.05, text: "open")).Add(new Reading(Stage.Capture, "capture", 0, 0.05, Text: worst > 0.75 ? "a line painted across" : "open"));
            }
    }

    private static IEnumerable<Measurement> Joints(CheckContext c, CaptureFrame t)
    {
        if (t.ColourPath is null) yield break;
        using var picture = SkiaSharp.SKBitmap.Decode(t.ColourPath);
        if (picture is null || picture.Width != t.Width) yield break;
        var pixels = picture.Pixels;
        double Light(P2 p) => t.Pixel(p) is >= 0 and var i && t.Class[i] == Classes.Road ? pixels[i].Red * 0.3 + pixels[i].Green * 0.59 + pixels[i].Blue * 0.11 : double.NaN;
        foreach (var road in c.Net.Roads.Where(r => r.Driven && Box.Of(r.Line).Overlaps(t.Bounds)))
        {
            const double Step = 0.25;
            var stations = Lines.Stations(road.Line, Step, 12).Where(s => t.Bounds.Grow(-4).Contains(s.Point)).ToArray();
            if (stations.Length < 80) continue;
            var light = stations.Select(s => Statistics.Median(new[] { -2.2, -1.5, -0.9, 0.9, 1.5, 2.2 }.Select(o => Light(s.Point + s.Direction.Right * o)))).ToArray();
            int dips = 0;
            for (int i = 16; i < light.Length - 16; i++)
            {
                double around = Math.Min(Statistics.Median(light[(i - 16)..(i - 4)]), Statistics.Median(light[(i + 5)..(i + 17)]));
                if (light[i] < 0.82 * around) { dips++; i += 12; }
            }
            var subject = c.Place(new Subject { Theme = "roads", Kind = road.Class, Name = road.Name, Street = road.Name, Id = $"road:{road.Index}#{t.Id}", Position = stations[stations.Length / 2].Point, Extent = 4, Along = stations.Length * Step }, true);
            yield return new Measurement { Subject = subject, Quantity = "dark_joints", SampleWeight = t.Weight, Unit = "stripes", Tolerance = 0.5, VisiblePerUnit = 0.5 }.Add(c.FromPackage("roads", 0)).Add(new Reading(Stage.Capture, "capture", dips, 0.2));
        }
    }
}
