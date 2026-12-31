using System.Text.Json;

namespace GameEngine.WorldCheck.Synthetic;

public sealed record TownRoad(P2[] Line, string Class, string Name, double Width);

public sealed record TownHouse(P2 Centre, double Bearing, double Length, double Depth, double Height, double Eave, string Roof)
{
    public bool Hidden { get; init; }
    public double Ridge { get; init; } = Bearing;

    public Polygon Outline
    {
        get
        {
            P2 u = P2.FromBearing(Bearing) * (Length / 2), v = P2.FromBearing(Bearing).Right * (Depth / 2);
            return new Polygon([[Centre - u - v, Centre - u + v, Centre + u + v, Centre + u - v]]);
        }
    }
}

public sealed record TownTree(P2 At, double Height, double Crown) { public bool Hidden { get; init; } }

// An invented town with a street grid, houses, trees and gentle hills. Copies of it with changes stand for the source, the package,
// the drawing and the evidence, so every difference between them is known.
public sealed class SyntheticWorld
{
    public const double Size = 700;
    public List<TownRoad> Roads { get; private init; } = [];
    public List<TownHouse> Houses { get; private init; } = [];
    public List<TownTree> Trees { get; private init; } = [];
    public List<P2> Poles { get; private init; } = [];
    public List<(P2 A, P2 B)> Wires { get; private init; } = [];
    public List<(Polygon Shape, double Height)> Raised { get; private init; } = [];
    public List<Polygon> Lots { get; private init; } = [];
    public List<Polygon> Bushes { get; private init; } = [];

    public SyntheticWorld Copy() => new() { Roads = [.. Roads], Houses = [.. Houses], Trees = [.. Trees], Poles = [.. Poles], Wires = [.. Wires], Raised = [.. Raised], Lots = [.. Lots], Bushes = [.. Bushes] };

    public static double Hills(P2 p) => 100 + 4 * Math.Sin(p.X / 140) + 3 * Math.Cos(p.Y / 170) + 0.004 * p.X;

    public static SyntheticWorld Create(int seed)
    {
        var random = new Random(seed);
        var world = new SyntheticWorld();
        double turn = 12 + random.NextDouble() * 25;
        P2 u = P2.FromBearing(turn), v = u.Right;
        P2 At(double a, double b) => u * a + v * b;
        double[] along = [-250, -125, 0, 125, 250], across = [-240, -120, 0, 120, 240];
        void Street(Func<double, P2> at, double[] stops, string cls, string name, double width)
        {
            for (int i = 1; i < stops.Length; i++)
                world.Roads.Add(new TownRoad([.. Enumerable.Range(0, 9).Select(k => at(stops[i - 1] + (stops[i] - stops[i - 1]) * k / 8))], cls, name, width));
        }
        for (int i = 0; i < across.Length; i++)
        {
            double b = across[i];
            Street(a => At(a, b), along, i == 2 ? "secondary" : "residential", $"Long Street {i + 1}", i == 2 ? 10 : 8.4);
        }
        for (int i = 0; i < along.Length; i++)
        {
            double a = along[i];
            Street(b => At(a, b), across, "residential", $"Cross Street {i + 1}", i == 1 ? 6.4 : 8.4);
        }

        foreach (var road in world.Roads)
            foreach (var s in Lines.Stations(road.Line, 23, 24))
                foreach (int side in new[] { -1, 1 })
                {
                    if (random.NextDouble() < 0.12) continue;
                    double length = 9 + random.NextDouble() * 5, depth = 7 + random.NextDouble() * 2.5, eave = 2.8 + random.NextDouble() * 1.4, roof = random.NextDouble();
                    var centre = s.Point + s.Direction.Right * (side * (road.Width / 2 + 9 + depth / 2)) + s.Direction * (random.NextDouble() * 3 - 1.5);
                    if (world.Houses.Any(h => (h.Centre - centre).Length < 17)) continue;
                    double bearing = s.Direction.Bearing + random.NextDouble() * 6 - 3;
                    world.Houses.Add(new TownHouse(centre, bearing % 180, length, depth, roof < 0.12 ? eave : eave + depth / 2 * (0.3 + random.NextDouble() * 0.3), eave, roof < 0.12 ? "flat" : roof < 0.8 ? "gable" : "hip"));
                }
        // In the middle of some blocks: a large building with a tall part, or a car park with rows of vehicles.
        Polygon Slab(P2 c, double l, double w) => new([[c - u * (l / 2) - v * (w / 2), c - u * (l / 2) + v * (w / 2), c + u * (l / 2) + v * (w / 2), c + u * (l / 2) - v * (w / 2)]]);
        foreach (var (a, b, lot) in new[] { (-62.0, -60.0, false), (62.0, 60.0, false), (-62.0, 60.0, true), (62.0, -60.0, true) })
        {
            var c = At(a, b);
            if (lot)
            {
                world.Lots.Add(Slab(c, 62, 56));
                for (double row = -22; row <= 22; row += 11)
                    for (double k = -27; k <= 27; k += 2.8) world.Raised.Add((Slab(c + v * row + u * k, 1.9, 4.6), 1.4 + random.NextDouble() * 0.5));
                continue;
            }
            world.Houses.Add(new TownHouse(c, turn, 32, 18, 5, 5, "flat"));
            world.Raised.Add((Slab(c + u * 8, 15.9, 17.9), 9));
        }
        for (int i = 0; i < 5000 && world.Trees.Count < 900; i++)
        {
            var p = At(random.NextDouble() * 600 - 300, random.NextDouble() * 600 - 300);
            if (world.Houses.Any(h => (h.Centre - p).Length < Math.Max(11, h.Length * 0.75)) || world.Lots.Any(l => l.Contains(p)) || world.Roads.Any(r => Distance(r.Line, p) < 7.5) || world.Trees.Any(t => (t.At - p).Length < 3.2)) continue;
            world.Trees.Add(new TownTree(p, 5 + random.NextDouble() * 8, 1.8 + random.NextDouble() * 1.4));
        }
        foreach (var road in world.Roads.Where((_, i) => i % 2 == 0))
            foreach (var s in Lines.Stations(road.Line, 45, 15)) world.Poles.Add(s.Point + s.Direction.Right * (road.Width / 2 + 1.5));
        return world;
    }

    private static double Distance(P2[] line, P2 p)
    {
        double least = double.MaxValue;
        for (int i = 1; i < line.Length; i++)
        {
            var d = Lines.Nearest(p, line[i - 1], line[i]) - p;
            least = Math.Min(least, d.Dot(d));
        }
        return Math.Sqrt(least);
    }

    public static JsonElement Value(object value) => JsonSerializer.SerializeToElement(value);

    private static Dictionary<string, JsonElement> Properties(params (string Name, object Value)[] values) => values.ToDictionary(v => v.Name, v => Value(v.Value));

    private static Layer Vector(string id, string theme, string type, IEnumerable<Feature> features, string date, double accuracy, object used, string family) => new(new LayerInfo
    {
        Id = id, Theme = theme, Type = type, Date = date, AccuracyM = accuracy, HeightAccuracyM = 0.3, UsedToBuild = Value(used), OriginFamily = family, Licence = "invented"
    }, [.. features]);

    public Layer RoadLayer(string id = "roads", string date = "2024", double accuracy = 0.5, object? used = null, string family = "map") => Vector(id, "roads", "lines",
        Roads.Select((r, i) => new Feature { Index = i, Line = r.Line, Properties = Properties(("class", r.Class), ("name", r.Name), ("width", r.Width), ("lanes", 2), ("surface", "asphalt")) }), date, accuracy, used ?? false, family);

    public Layer HouseLayer(string id = "buildings", string date = "2024", double accuracy = 0.5, object? used = null, string family = "map") => Vector(id, "buildings", "polygons",
        Houses.Select((h, i) => (h, i)).Where(p => !p.h.Hidden).Select(p => new Feature
        {
            Index = p.i, Polygon = p.h.Outline,
            Properties = Properties(("kind", "house"), ("height", p.h.Height), ("eave", p.h.Eave), ("roof", p.h.Roof), ("ridge", p.h.Ridge), ("base", Hills(p.h.Centre)))
        }), date, accuracy, used ?? false, family);

    // Paved areas as somebody would outline them in an aerial picture: one shape per stretch, edges off by a hand's width or two.
    public Layer SurfaceLayer(string id, Random random) => Vector(id, "road_surface", "polygons", Roads.Select((r, i) =>
    {
        double l = r.Width / 2 + random.NextDouble() * 0.5 - 0.25, w = r.Width / 2 + random.NextDouble() * 0.5 - 0.25;
        P2 Side(int k, double by) => r.Line[k] + (r.Line[Math.Min(k + 1, r.Line.Length - 1)] - r.Line[Math.Max(k - 1, 0)]).Unit.Right * by;
        var all = Enumerable.Range(0, r.Line.Length).ToArray();
        return new Feature { Index = i, Polygon = new Polygon([[.. all.Select(k => Side(k, w)), .. all.Reverse().Select(k => Side(k, -l))]]) };
    }), "2024", 0.3, false, "aerial");

    private static Layer Grid(string id, string theme, Func<P2, double> value, double spacing, object used, string date, string family)
    {
        int n = (int)(Size / spacing) + 1;
        var z = new float[n * n];
        Parallel.For(0, n, r => { for (int c = 0; c < n; c++) z[r * n + c] = (float)value(new P2(-Size / 2 + c * spacing, Size / 2 - r * spacing)); });
        var info = new LayerInfo { Id = id, Theme = theme, Type = "raster", Date = date, AccuracyM = 0.4, HeightAccuracyM = 0.1, Spacing = spacing, UsedToBuild = Value(used), OriginFamily = family, Licence = "invented" };
        return new Layer(info, raster: Raster.FromFloats(z, n, n, spacing, -Size / 2, Size / 2));
    }

    public LayerSet Package() => new()
    {
        Name = "invented",
        Layers =
        [
            RoadLayer(), HouseLayer(),
            Vector("trees", "trees", "points", Trees.Select((t, i) => (t, i)).Where(p => !p.t.Hidden).Select(p => new Feature { Index = p.i, Point = p.t.At, Properties = Properties(("height", p.t.Height), ("crown", p.t.Crown)) }), "2024", 0.5, false, "map"),
            Vector("poles", "poles", "points", Poles.Select((p, i) => new Feature { Index = i, Point = p, Properties = Properties(("height", 9.0)) }), "2024", 0.5, false, "map"),
            Grid("terrain", "terrain", Hills, 2, false, "2024", "map"),
            Grid("cover", "landcover", p => Bushes.Any(b => b.Contains(p)) ? Classes.Tree : Lots.Any(l => l.Contains(p)) ? Classes.Other : Classes.Ground, 2, false, "2024", "map")
        ]
    };

    // Streets fall two percent to both gutters, have a kerb, and lawns rise behind it. One sample is the mean over a square metre.
    private double Ground(P2 p, (TownRoad Road, Box Box)[] near)
    {
        double sum = 0;
        for (int k = 0; k < 9; k++)
        {
            var q = p + new P2((k % 3 - 1) / 3.0, (k / 3 - 1) / 3.0);
            double z = Hills(q), best = double.MaxValue, half = 0;
            foreach (var (road, box) in near)
                if (box.Contains(q) && Distance(road.Line, q) - road.Width / 2 is var d && d < best) (best, half) = (d, road.Width / 2);
            if (best < 30) z += best <= 0 ? -0.02 * (best + half) : -0.02 * half + 0.13 * Math.Clamp(best / 0.2, 0, 1) + 0.02 * Math.Min(best, 8);
            sum += z;
        }
        return sum / 9;
    }

    public (Layer Ground, Layer Surface) Lidar(int seed, double noise = 0.02)
    {
        var boxes = Roads.Select(r => (r, Box.Of(r.Line).Grow(31))).ToArray();
        var models = Houses.Where(h => !h.Hidden).Select((h, i) => new BuildingModel(i, h.Outline, Hills(h.Centre), h.Height, h.Eave, h.Roof, h.Ridge)).ToArray();
        var houses = new SpatialIndex(models.Select(m => m.Footprint.Bounds));
        var raised = new SpatialIndex(Raised.Select(r => r.Shape.Bounds));
        var trees = new SpatialIndex(Trees.Select(t => Box.Around(t.At, t.Crown)));
        double Noise(P2 p, int salt)
        {
            uint h = (uint)(seed * 73856093 ^ salt * 19349663 ^ (int)Math.Round(p.X) * 83492791 ^ (int)Math.Round(p.Y) * 49979687);
            h = (h ^ h >> 15) * 2246822519;
            return (((h ^ h >> 13) % 2001) / 1000.0 - 1) * noise;
        }
        double Bare(P2 p) => Ground(p, boxes) + Noise(p, 1);
        double Top(P2 p)
        {
            double sum = 0;
            for (int k = 0; k < 4; k++)
            {
                var q = p + new P2(k % 2 * 0.5 - 0.25, k / 2 * 0.5 - 0.25);
                double z = double.MinValue;
                foreach (int i in houses.Query(Box.Around(q, 0.01))) if (models[i].Footprint.Contains(q)) z = Math.Max(z, models[i].RoofAt(q));
                foreach (int i in trees.Query(Box.Around(q, 0.01)))
                    if ((Trees[i].At - q).Length is var d && d < Trees[i].Crown) z = Math.Max(z, Hills(q) + Trees[i].Height * (1 - 0.5 * d / Trees[i].Crown));
                foreach (int i in raised.Query(Box.Around(q, 0.01))) if (Raised[i].Shape.Contains(q)) z = Math.Max(z, Hills(q) + Raised[i].Height);
                foreach (var (a, b) in Wires) if ((Lines.Nearest(q, a, b) - q).Length < 0.7) z = Math.Max(z, Hills(q) + 8);
                sum += z == double.MinValue ? Ground(q, boxes) : z;
            }
            return sum / 4 + Noise(p, 2);
        }
        return (Grid("lidar_ground", "terrain", Bare, 1, new[] { "height" }, "2024-07-01", "lidar"),
            Grid("lidar_surface", "surface_height", Top, 1, new[] { "height", "roof", "ridge", "roof_rise", "presence", "position", "size", "cover" }, "2024-07-01", "lidar"));
    }

    public static Box Area => Box.Around(default, 300);

    public static List<CaptureFrame> Draw(LayerSet drawn, double step = 0.25)
    {
        var renderer = new ModelRenderer(drawn);
        var frames = new List<CaptureFrame>();
        for (double y = -240; y <= 240; y += 96)
            for (double x = -240; x <= 240; x += 96)
                foreach (bool trees in new[] { false, true }) frames.Add(renderer.Top($"t{x},{y},{trees}", new P2(x, y), 128, (int)(128 / step), trees));
        return frames;
    }
}
