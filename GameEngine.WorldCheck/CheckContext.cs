namespace GameEngine.WorldCheck;

public sealed record Road(int Index, P2[] Line, string Class, string Name, double Width, bool Bridge, double Length)
{
    public Feature Feature { get; init; } = null!;
    public bool Driven => Class is not ("track" or "path" or "footway" or "cycleway" or "steps");
}

public sealed record Junction(P2 Point, int[] Roads);

public sealed class RoadNet
{
    private readonly (int Road, P2 A, P2 B)[] _segments;
    private readonly SpatialIndex _index;

    public RoadNet(Layer? layer)
    {
        Roads = [.. (layer?.Features ?? []).Where(f => f.Line.Length > 1).Select(f => new Road(f.Index, f.Line, f.Text("class", "road"), f.Text("name"), f.Number("width"), f.Flag("bridge"), Lines.Length(f.Line)) { Feature = f })];
        _segments = [.. Roads.SelectMany((r, i) => Enumerable.Range(1, r.Line.Length - 1).Select(k => (i, r.Line[k - 1], r.Line[k])))];
        _index = new SpatialIndex(_segments.Select(s => Box.Of([s.A, s.B])));
        var ends = new Dictionary<(long, long), (P2 At, List<int> Roads)>();
        for (int i = 0; i < Roads.Length; i++)
            foreach (var p in new[] { Roads[i].Line[0], Roads[i].Line[^1] })
            {
                var key = ((long)Math.Round(p.X * 4), (long)Math.Round(p.Y * 4));
                (ends.TryGetValue(key, out var e) ? e : ends[key] = (p, [])).Roads.Add(i);
            }
        Junctions = [.. ends.Values.Where(e => e.Roads.Count >= 3).OrderBy(e => e.At.X).ThenBy(e => e.At.Y).Select(e => new Junction(e.At, [.. e.Roads]))];
    }

    public Road[] Roads { get; }
    public Junction[] Junctions { get; }

    public readonly record struct Hit(Road Road, P2 Point, P2 Direction, double Distance);

    public Hit? Nearest(P2 p, double reach, Func<Road, bool>? filter = null, P2? along = null, double maxAngle = 25)
    {
        Hit? best = null;
        foreach (int i in _index.Query(Box.Around(p, reach)))
        {
            var s = _segments[i];
            var road = Roads[s.Road];
            if (filter?.Invoke(road) == false) continue;
            var direction = (s.B - s.A).Unit;
            if (along is { } a && Lines.AngleBetween(a.Bearing, direction.Bearing, 180) > maxAngle) continue;
            var q = Lines.Nearest(p, s.A, s.B);
            double d = (q - p).Length;
            if (d <= reach && (best is null || d < best.Value.Distance)) best = new Hit(road, q, direction, d);
        }
        return best;
    }

    public static double Traffic(string cls) => cls switch
    {
        "trunk" or "primary" or "motorway" => 1,
        "secondary" => 0.9,
        "tertiary" => 0.8,
        "residential" or "living_street" or "unclassified" => 0.6,
        "service" => 0.25,
        _ when cls.EndsWith("_link", StringComparison.Ordinal) => 0.7,
        _ => 0.1
    };
}

public sealed class CheckOptions
{
    public int Seed { get; init; } = 1;
    public bool Quick { get; init; }
    public Box? Area { get; init; }
    public IReadOnlyList<NamedArea> NamedAreas { get; init; } = [];
    public IReadOnlyCollection<string> Only { get; init; } = [];
    public double RoadReach { get; init; } = 80;
}

public sealed class CheckContext
{
    private readonly HashSet<Layer> _sources;
    private readonly SpatialIndex _buildings;
    private readonly Feature[] _buildingFeatures;
    private readonly (P2 At, string Name)[] _places;
    private readonly Feature[] _areas;
    private readonly SpatialIndex _areaIndex;

    public CheckContext(LayerSet package, LayerSet? sources, IEnumerable<LayerSet> references, CheckOptions options)
    {
        (Package, Sources, Options) = (package, sources ?? new LayerSet(), options);
        references = [.. references];
        References = [.. references.SelectMany(r => r.Layers)];
        _sources = [.. Sources.Layers];
        Facts = [.. references.SelectMany(r => r.Facts)];
        Net = new RoadNet(package.First("roads"));
        _buildingFeatures = [.. package.First("buildings")?.Features ?? []];
        _buildings = new SpatialIndex(_buildingFeatures.Select(b => b.Bounds));
        _places = [.. (package.First("places")?.Features ?? []).Where(f => f.Text("name").Length > 0).Select(f => (f.Centre, f.Text("name")))];
        _areas = [.. (package.First("areas")?.Features ?? []).Where(f => f.Polygon is not null)];
        _areaIndex = new SpatialIndex(_areas.Select(a => a.Bounds), 200);
        Area = options.Area ?? Net.Roads.Aggregate(Box.Empty, (b, r) => r.Line.Aggregate(b, (c, p) => c.Include(p))).Grow(50);
        Terrain = package.Of("terrain").Where(t => t.Raster is not null).OrderBy(t => t.Raster!.Spacing).ToArray();
    }

    public LayerSet Package { get; }
    public LayerSet Sources { get; }
    public IReadOnlyList<Layer> References { get; }
    public CheckOptions Options { get; }
    public IReadOnlyList<Fact> Facts { get; }
    public RoadNet Net { get; }
    public Box Area { get; }
    public IReadOnlyList<Layer> Terrain { get; }
    public IReadOnlyList<CaptureFrame> Tops { get; set; } = [];
    public IReadOnlyDictionary<string, ViewFrame> Views { get; set; } = new Dictionary<string, ViewFrame>();
    public IReadOnlyDictionary<string, string> ViewPictures { get; set; } = new Dictionary<string, string>();
    public Dictionary<string, P2> Registration { get; } = [];
    public List<string> Notes { get; } = [];
    public string Build { get; set; } = "";

    public IEnumerable<Layer> Others(string theme) => Sources.Of(theme).Concat(References.Where(l => l.Theme == theme));
    public bool IsSource(Layer layer) => _sources.Contains(layer);
    public P2 Shift(Layer layer) => Registration.GetValueOrDefault(layer.Id);

    public bool Independent(Layer layer, string quantity) =>
        !layer.Built(quantity) && !Sources.Layers.Concat(References).Any(s => s != layer && s.Family == layer.Family && Related(s.Theme, layer.Theme) && s.Built(quantity));

    private static bool Related(string a, string b) => a == b || (a, b) is ("surface_height", "buildings" or "trees" or "canopy") or ("buildings" or "trees" or "canopy", "surface_height");

    public Reading Read(Layer layer, string quantity, double x, double sigma, double y = 0, string? text = null, Feature? feature = null)
    {
        var (from, to) = layer.Years(feature);
        bool independent = Independent(layer, quantity);
        return new Reading(IsSource(layer) && layer.Built(quantity) ? Stage.Source : Stage.Evidence, layer.Id, x, sigma, y, text, independent, from, to, layer.Accuracy, layer.Raster is not null);
    }

    public Reading FromPackage(string theme, double x, double sigma = 0, double y = 0, string? text = null)
    {
        var years = Package.First(theme)?.Years() ?? (double.NaN, double.NaN);
        return new Reading(Stage.Package, "package", x, sigma, y, text, false, years.From, years.To);
    }

    public double Ground(P2 p)
    {
        foreach (var t in Terrain)
            if (t.Raster!.Sample(p) is var z && double.IsFinite(z)) return z;
        return 0;
    }

    public string Zone(P2 p)
    {
        var hit = _areaIndex.Query(Box.Around(p, 0.1)).Select(i => _areas[i]).Where(a => a.Polygon!.Contains(p)).OrderBy(a => a.Polygon!.Area).FirstOrDefault();
        return hit?.Text("kind", "open") ?? "open";
    }

    public Subject Place(Subject s, bool onRoad = false, bool tall = false)
    {
        var near = Net.Nearest(s.Position, 300, r => r.Driven);
        if (near is { } hit)
        {
            s.RoadDistance = onRoad ? 0 : Math.Max(0, hit.Distance - hit.Road.Width / 2);
            s.Traffic = RoadNet.Traffic(hit.Road.Class);
            if (s.Street.Length == 0) s.Street = hit.Road.Name.Length > 0 ? hit.Road.Name : Net.Nearest(s.Position, 300, r => r.Name.Length > 0) is { } named ? "near " + named.Road.Name : hit.Road.Class + " road";
            if (!onRoad && !tall) s.Traffic *= Math.Pow(0.35, Math.Min(3, Blocking(s.Position, hit.Point)));
        }
        if (s.Name.Length > 0 && s.Theme == "buildings" || _places.Any(p => (p.At - s.Position).Length < 40)) s.Prominence = 1.6;
        if (s.Stratum.Length == 0) s.Stratum = Zone(s.Position);
        return s;
    }

    private int Blocking(P2 from, P2 to)
    {
        var line = to - from;
        double length = line.Length;
        if (length < 1) return 0;
        var hits = new HashSet<int>();
        foreach (int i in _buildings.Query(Box.Of([from, to])))
            for (double t = 0; t < length; t += 2)
                if (_buildingFeatures[i].Polygon?.Contains(from + line * (t / length)) == true) { hits.Add(i); break; }
        hits.RemoveWhere(i => _buildingFeatures[i].Polygon!.Contains(from));
        return hits.Count;
    }

    // Share of the checked roads that a layer covers, so a good score over a small part is seen as such.
    public double Coverage(Layer layer)
    {
        var points = Net.Roads.Where(r => r.Driven).SelectMany(r => Lines.Stations(r.Line, 200)).Select(s => s.Point).Where(Area.Contains).ToArray();
        return points.Length == 0 ? 1 : (double)points.Count(layer.Covers) / points.Length;
    }
}
