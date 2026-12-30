using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GameEngine.WorldCheck;

public static class Classes
{
    public const byte None = 0, Ground = 1, Road = 2, Paint = 3, Kerb = 4, Parking = 5, Building = 6, Tree = 7, Water = 8, Pole = 9, Sign = 10, Barrier = 11, Airfield = 12, Other = 13;
    public static readonly string[] Names = ["nothing", "ground", "road", "paint", "kerb", "parking", "building", "tree", "water", "pole", "sign", "barrier", "airfield", "other"];
    public static uint ObjectId(byte cls, int index) => (uint)cls << 24 | (uint)(index + 1);
    public static (byte Class, int Index) FromObjectId(uint id) => ((byte)(id >> 24), (int)(id & 0xFFFFFF) - 1);
}

public sealed class Feature
{
    public required int Index { get; init; }
    public Polygon? Polygon { get; init; }
    public P2[] Line { get; init; } = [];
    public P2 Point { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Properties { get; init; } = new Dictionary<string, JsonElement>();
    public Box Bounds => Polygon?.Bounds ?? (Line.Length > 0 ? Box.Of(Line) : Box.Of([Point]));
    public P2 Centre => Polygon?.Centroid ?? (Line.Length > 0 ? Line[Line.Length / 2] : Point);

    public double Number(string name, double fallback = double.NaN) =>
        Properties.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

    public string Text(string name, string fallback = "") => Properties.TryGetValue(name, out var v)
        ? v.ValueKind switch { JsonValueKind.String => v.GetString()!, JsonValueKind.Number => v.GetDouble().ToString(CultureInfo.InvariantCulture), _ => fallback }
        : fallback;

    public bool Flag(string name) => Properties.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.True;

    public bool Estimated(string quantity) => Properties.TryGetValue("estimated", out var v) && v.ValueKind == JsonValueKind.Array && v.EnumerateArray().Any(e => e.GetString() == quantity);
}

public sealed class LayerInfo
{
    public string Id { get; set; } = "";
    public string Theme { get; set; } = "";
    public string Type { get; set; } = "";
    public string File { get; set; } = "";
    public string? Date { get; set; }
    public double AccuracyM { get; set; } = 1;
    public double HeightAccuracyM { get; set; } = 0.3;
    public string Licence { get; set; } = "";
    public string? OriginFamily { get; set; }
    public JsonElement UsedToBuild { get; set; }
    public bool Complete { get; set; } = true;
    public double CompleteAboveM2 { get; set; }
    public string? Note { get; set; }
    public double[][][]? Coverage { get; set; }
    public string? Format { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Spacing { get; set; }
    public double WestX { get; set; }
    public double NorthY { get; set; }
    public double Scale { get; set; } = 1;
    public double Offset { get; set; }
    public double? Nodata { get; set; }
    public Dictionary<string, int>? Classes { get; set; }
}

public sealed class Layer
{
    private readonly Polygon[]? _coverage;
    private readonly HashSet<string>? _used;
    private readonly bool _usedForAll;
    private SpatialIndex? _index;

    public Layer(LayerInfo info, IReadOnlyList<Feature>? features = null, Raster? raster = null, string folder = "")
    {
        (Info, Features, Raster, Folder) = (info, features ?? [], raster, folder);
        _coverage = info.Coverage?.Select(ring => new Polygon([[.. ring.Select(p => new P2(p[0], p[1]))]])).ToArray();
        _usedForAll = info.UsedToBuild.ValueKind == JsonValueKind.True;
        if (info.UsedToBuild.ValueKind == JsonValueKind.Array) _used = [.. info.UsedToBuild.EnumerateArray().Select(e => e.GetString()!)];
    }

    public LayerInfo Info { get; }
    public string Folder { get; }
    public string Id => Info.Id;
    public string Theme => Info.Theme;
    public IReadOnlyList<Feature> Features { get; }
    public Raster? Raster { get; }
    public SpatialIndex Index => _index ??= new SpatialIndex(Features.Select(f => f.Bounds));
    public string Family => Info.OriginFamily ?? Id;
    public double Accuracy => Info.AccuracyM;
    public bool Complete(double size = double.MaxValue) => Info.Complete && size >= Info.CompleteAboveM2;

    public bool Built(string quantity) => _usedForAll || _used?.Contains(quantity) == true;
    public bool Covers(P2 p) => (_coverage is null || _coverage.Any(c => c.Contains(p))) && (Raster is null || Raster.Bounds.Contains(p));

    // Years as a range, so that "2019/2024" stays honestly vague.
    public (double From, double To) Years(Feature? feature = null)
    {
        string text = feature?.Text("date") is { Length: > 0 } own ? own : Info.Date ?? "";
        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Year).Where(y => y > 0).ToArray();
        if (parts.Length == 0) return (double.NaN, double.NaN);
        double end = text.Contains('-') ? 0 : 1;
        return (parts[0], parts[^1] + end);
    }

    private static double Year(string text)
    {
        if (DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date.Year + (date.DayOfYear - 1) / 365.25;
        return int.TryParse(text, out int year) ? year : -1;
    }
}

public sealed class Fact
{
    public string Theme { get; set; } = "";
    public string What { get; set; } = "";
    public JsonElement Value { get; set; }
    public string Unit { get; set; } = "";
    public string Source { get; set; } = "";
}

public sealed class LayerSet
{
    public string Name { get; init; } = "";
    public string Projection { get; init; } = "";
    public string Datum { get; init; } = "";
    public string HeightDatum { get; init; } = "";
    public IReadOnlyList<Layer> Layers { get; init; } = [];
    public IReadOnlyList<Fact> Facts { get; init; } = [];

    public IEnumerable<Layer> Of(string theme) => Layers.Where(l => l.Theme == theme);
    public Layer? First(string theme) => Of(theme).FirstOrDefault();

    public static LayerSet Load(string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var file = JsonSerializer.Deserialize<SetFile>(File.ReadAllBytes(path), Json.Options) ?? throw new InvalidDataException($"{path} is empty.");
        if (file.Format != "world-check-layers") throw new InvalidDataException($"{path}: format is \"{file.Format}\", expected \"world-check-layers\".");
        if (file.Version != 1) throw new InvalidDataException($"{path}: version {file.Version} is not supported, only 1 is.");
        return new LayerSet { Name = file.Name, Projection = file.Projection, Datum = file.Datum, HeightDatum = file.HeightDatum, Facts = file.Facts, Layers = Together(() => file.Layers.AsParallel().AsOrdered().Select(i => LoadLayer(folder, i)).ToArray()) };
    }

    // Work done side by side wraps its errors; the caller wants the first one itself.
    internal static T Together<T>(Func<T> work)
    {
        try { return work(); }
        catch (AggregateException e) { throw e.Flatten().InnerExceptions[0]; }
    }

    private static Layer LoadLayer(string folder, LayerInfo info)
    {
        if (info.Id.Length == 0 || info.Theme.Length == 0) throw new InvalidDataException("Every layer needs an id and a theme.");
        string file = Path.Combine(folder, info.File);
        if (!File.Exists(file)) throw new FileNotFoundException($"Layer \"{info.Id}\": {file} is missing.");
        return info.Type switch
        {
            "raster" => new Layer(info, raster: Bounded(Raster.Open(info, file), info), folder: folder),
            "polygons" or "lines" or "points" or "photos" => new Layer(info, Features(file, info), folder: Path.GetDirectoryName(file)!),
            _ => throw new InvalidDataException($"Layer \"{info.Id}\": type \"{info.Type}\" is not one of raster, polygons, lines, points, photos.")
        };
    }

    private static Raster Bounded(Raster raster, LayerInfo info) => raster.Bounds is var b && Limits.Sane([b.X0, b.Y0, b.X1, b.Y1]) ? raster
        : throw new InvalidDataException(FormattableString.Invariant($"Layer \"{info.Id}\": it runs from ({b.X0:0}, {b.Y0:0}) to ({b.X1:0}, {b.Y1:0}). west_x, north_y and spacing must be local metres, at most {Limits.Widest / 1000:0} km across."));

    private static List<Feature> Features(string file, LayerInfo info)
    {
        try
        {
            var features = GeoJson.Read(File.ReadAllBytes(file), info);
            if (features.Count > 0 && features.Select(f => f.Bounds).Aggregate((a, b) => new Box(Math.Min(a.X0, b.X0), Math.Min(a.Y0, b.Y0), Math.Max(a.X1, b.X1), Math.Max(a.Y1, b.Y1))) is var all && !Limits.Sane([all.X0, all.Y0, all.X1, all.Y1]))
                throw new InvalidDataException(FormattableString.Invariant($"Layer \"{info.Id}\": its coordinates run from ({all.X0:0}, {all.Y0:0}) to ({all.X1:0}, {all.Y1:0}). They must be local metres, at most {Limits.Widest / 1000:0} km across."));
            return features;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or FormatException)
        {
            throw new InvalidDataException($"Layer \"{info.Id}\": {info.File} is not valid GeoJSON. {e.Message}");
        }
    }

    private sealed class SetFile
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public string Name { get; set; } = "";
        public string Projection { get; set; } = "";
        public string Datum { get; set; } = "";
        public string HeightDatum { get; set; } = "";
        public LayerInfo[] Layers { get; set; } = [];
        public Fact[] Facts { get; set; } = [];
    }
}

// Bounds for anything a person or a program may hand in. Beyond them the grids and searches would run for ever.
public static class Limits
{
    public const double Farthest = 2e7, Widest = 1e6;
    public static bool Sane(double[] box) => box.All(v => double.IsFinite(v) && Math.Abs(v) <= Farthest) && box[2] - box[0] <= Widest && box[3] - box[1] <= Widest;
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Settings that a person types are refused when a name is unknown; a silent typing error would look like a passed test.
    public static readonly JsonSerializerOptions Strict = new(Options) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
}

public static class GeoJson
{
    public static List<Feature> Read(byte[] bytes, LayerInfo info)
    {
        using var document = JsonDocument.Parse(bytes);
        if (!document.RootElement.TryGetProperty("features", out var features)) throw new InvalidDataException($"Layer \"{info.Id}\": {info.File} is not a GeoJSON FeatureCollection.");
        var result = new List<Feature>();
        int index = 0;
        foreach (var f in features.EnumerateArray())
        {
            var properties = f.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object ? p.EnumerateObject().ToDictionary(e => e.Name, e => e.Value.Clone()) : [];
            if (f.TryGetProperty("geometry", out var g) && g.ValueKind == JsonValueKind.Object)
            {
                var c = g.GetProperty("coordinates");
                string kind = g.GetProperty("type").GetString()!;
                IEnumerable<Feature> parts = kind switch
                {
                    "Point" => [new Feature { Index = index, Point = At(c), Properties = properties }],
                    "LineString" => [new Feature { Index = index, Line = Path(c), Properties = properties }],
                    "MultiLineString" => c.EnumerateArray().Select(l => new Feature { Index = index, Line = Path(l), Properties = properties }).ToArray(),
                    "Polygon" => [new Feature { Index = index, Polygon = Shape(c), Properties = properties }],
                    "MultiPolygon" => c.EnumerateArray().Select(s => new Feature { Index = index, Polygon = Shape(s), Properties = properties }).ToArray(),
                    _ => throw new InvalidDataException($"Layer \"{info.Id}\": geometry \"{kind}\" is not supported.")
                };
                result.AddRange(parts);
            }
            index++;
        }
        return result;
    }

    private static P2 At(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble());
    private static P2[] Path(JsonElement e) => [.. e.EnumerateArray().Select(At)];

    private static Polygon Shape(JsonElement e) => new([.. e.EnumerateArray().Select(r =>
    {
        var points = Path(r);
        return points.Length > 1 && (points[0] - points[^1]).Length < 1e-9 ? points[..^1] : points;
    })]);
}
