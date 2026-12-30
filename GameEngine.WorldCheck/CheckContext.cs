namespace GameEngine.WorldCheck;

public sealed record Road(int Index, P2[] Line, string Class, string Name, double Width, bool Bridge, double Length)
{
    public Feature Feature { get; init; } = null!;
    public bool Driven => Class is not ("track" or "path" or "footway" or "cycleway" or "steps");
}

// A road that passes through counts twice, once for each arm.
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
        AddCrossings(ends);
        Junctions = [.. ends.Values.Where(e => e.Roads.Count >= 3).OrderBy(e => e.At.X).ThenBy(e => e.At.Y).Select(e => new Junction(e.At, [.. e.Roads]))];
    }

    public Road[] Roads { get; }
    public Junction[] Junctions { get; }

    // Maps do not always split a road where another one meets or crosses it.
    private void AddCrossings(Dictionary<(long, long), (P2 At, List<int> Roads)> ends)
    {
        (P2 At, List<int> Roads) Spot(P2 p)
        {
            var (x, y) = ((long)Math.Round(p.X * 4), (long)Math.Round(p.Y * 4));
            for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++) if (ends.TryGetValue((x + dx, y + dy), out var near)) return near;
            return ends[(x, y)] = (p, []);
        }
        bool Tip(int road, P2 p) => (Roads[road].Line[0] - p).Length < 0.6 || (Roads[road].Line[^1] - p).Length < 0.6;
        var done = new HashSet<(int, long, long)>();
        void Pass(P2 at, int road) { var s = Spot(at); if (done.Add((road, (long)Math.Round(s.At.X * 2), (long)Math.Round(s.At.Y * 2)))) { s.Roads.Add(road); s.Roads.Add(road); } }
        foreach (var e in ends.Values.ToArray())
            foreach (int i in _index.Query(Box.Around(e.At, 0.6)))
                if (!Tip(_segments[i].Road, e.At) && !Roads[_segments[i].Road].Bridge && !e.Roads.Any(r => Roads[r].Bridge) && (Lines.Nearest(e.At, _segments[i].A, _segments[i].B) - e.At).Length < 0.6) Pass(e.At, _segments[i].Road);
        for (int i = 0; i < _segments.Length; i++)
        {
            var s = _segments[i];
            foreach (int k in _index.Query(Box.Of([s.A, s.B])))
            {
                var o = _segments[k];
                if (k <= i || o.Road == s.Road || Roads[s.Road].Bridge || Roads[o.Road].Bridge) continue;
                P2 u = s.B - s.A, v = o.B - o.A;
                double d = u.Cross(v);
                if (Math.Abs(d) < 1e-9) continue;
                double a = (o.A - s.A).Cross(v) / d, b = (o.A - s.A).Cross(u) / d;
                if (a is < 0 or > 1 || b is < 0 or > 1 || s.A + u * a is var at && (Tip(s.Road, at) || Tip(o.Road, at))) continue;
                Pass(at, s.Road);
                Pass(at, o.Road);
            }
        }
    }

    // The roads leaving a junction, each drawn away from it.
    public IReadOnlyList<(Road Road, P2[] Line)> ArmsOf(Junction j)
    {
        var arms = new List<(Road, P2[])>();
        foreach (int i in j.Roads.Distinct())
        {
            var line = Roads[i].Line;
            if ((line[0] - j.Point).Length < 0.6) arms.Add((Roads[i], line));
            if ((line[^1] - j.Point).Length < 0.6) arms.Add((Roads[i], [.. line.Reverse()]));
            if (arms.Any(a => a.Item1 == Roads[i])) continue;
            int at = Enumerable.Range(1, line.Length - 1).MinBy(k => (Lines.Nearest(j.Point, line[k - 1], line[k]) - j.Point).Length);
            arms.Add((Roads[i], [j.Point, .. line[at..].SkipWhile(p => (p - j.Point).Length < 0.1)]));
            arms.Add((Roads[i], [j.Point, .. line[..at].Reverse().SkipWhile(p => (p - j.Point).Length < 0.1)]));
        }
        return arms;
    }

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
        LayerSet[] referenceSets = [.. references];
        references = referenceSets;
        References = [.. references.SelectMany(r => r.Layers)];
        _sources = [.. Sources.Layers];
        CompareFrames([package, Sources, .. referenceSets]);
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

    // Coordinates in another projection are plain nonsense here. Another datum is only a metre or two, so it is said and not refused.
    private void CompareFrames(LayerSet[] sets)
    {
        static string Plain(string p) => string.Join(' ', p.Replace("+no_defs", "").Replace("+type=crs", "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
        var stated = sets.Where(s => s.Projection.Length > 0).ToArray();
        if (stated.FirstOrDefault(s => Plain(s.Projection) != Plain(stated[0].Projection)) is { } other)
            throw new InvalidDataException($"\"{other.Name}\" uses another projection than \"{stated[0].Name}\": {other.Projection} against {stated[0].Projection}.");
        foreach (var (what, get) in new (string, Func<LayerSet, string>)[] { ("datum", s => s.Datum), ("height datum", s => s.HeightDatum) })
        {
            var named = sets.Where(s => get(s).Length > 0).ToArray();
            foreach (var s in named.Where(s => !get(s).Equals(get(named[0]), StringComparison.OrdinalIgnoreCase)))
                Notes.Add($"\"{s.Name}\" states the {what} {get(s)}, \"{named[0].Name}\" states {get(named[0])}. Nothing is converted here, so constant differences between them are to be expected.");
        }
        var known = WorldChecker.Themes;
        foreach (var l in sets.SelectMany(s => s.Layers).Where(l => !known.Contains(l.Theme)).DistinctBy(l => l.Id)) Notes.Add($"Layer \"{l.Id}\" has the theme \"{l.Theme}\", which no check uses. Known themes: {string.Join(", ", known)}.");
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
    public Dictionary<string, P2> RasterShift { get; } = [];
    public List<(string Layer, string Family, P2 Shift, int Samples)> WholeShifts { get; } = [];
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
