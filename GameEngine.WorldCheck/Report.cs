using System.Text.Json;

namespace GameEngine.WorldCheck;

public sealed class Tally
{
    public string Theme { get; init; } = "";
    public string Quantity { get; init; } = "";
    public Cause Cause { get; init; }
    public int Places { get; init; }
    public bool Independent { get; init; }
}

public sealed class LayerUse
{
    public string Id { get; init; } = "";
    public string Theme { get; init; } = "";
    public string Role { get; init; } = "";
    public string Date { get; init; } = "";
    public double AccuracyM { get; init; }
    public double Coverage { get; init; }
    public string Licence { get; init; } = "";
    public string UsedToBuild { get; init; } = "";
    public string? Note { get; init; }
}

public sealed class Report
{
    public string Format { get; init; } = "world-check-report";
    public int Version { get; init; } = 1;
    public string Name { get; init; } = "";
    public string Build { get; init; } = "";
    public int Seed { get; init; }
    public string Mode { get; init; } = "";
    public double[] Area { get; init; } = [];
    public int Captures { get; init; }
    public double[][] Tiles { get; init; } = [];
    public int Measurements { get; init; }
    public string[] Checked { get; init; } = [];
    public string[] NotChecked { get; init; } = [];
    public string[] Notes { get; init; } = [];
    public string[] Facts { get; init; } = [];
    public LayerUse[] Layers { get; init; } = [];
    public Score[] Scores { get; init; } = [];
    public Tally[] Totals { get; init; } = [];
    public AreaResult[] NamedAreas { get; init; } = [];
    public CommonShift[] Shifts { get; init; } = [];
    public Pattern[] Patterns { get; init; } = [];
    public int FindingCount { get; init; }
    public Finding[] Findings { get; init; } = [];
    public Dictionary<string, double> Seconds { get; init; } = [];

    public static Report From(CheckContext c, string name, List<Measurement> measurements, Dictionary<string, double> seconds)
    {
        var findings = Judge.Rank(measurements.SelectMany(Judge.Findings).Concat(Checks.Registration.WholeMap(c) is { } whole ? [whole] : []));
        var patterns = Judge.Patterns(measurements, findings);
        var layers = c.Sources.Layers.Concat(c.References).GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First());
        var scores = Judge.Scores(measurements, layers, (l, _) => c.Coverage(l), c.Registration);
        AreaResult In(NamedArea area)
        {
            var here = findings.Where(f => area.Bounds.Contains(new P2(f.X, f.Y))).ToList();
            foreach (var f in here) f.Place = area.Name;
            return new AreaResult
            {
                Name = area.Name, Box = area.Box, Findings = here.Count, Notice = Math.Round(here.Sum(f => f.Notice), 1), Totals = Count(here), Worst = [.. here.Take(8).Select(f => FormattableString.Invariant($"{f.Cause}: {f.What} ({f.Street}, {f.X:0}, {f.Y:0})"))],
                Scores = [.. Judge.Scores([.. measurements.Where(m => area.Bounds.Contains(m.Subject.Position))], layers, (l, _) => c.Coverage(l), c.Registration)]
            };
        }
        return new Report
        {
            NamedAreas = [.. c.Options.NamedAreas.Select(In)],
            Name = name, Build = c.Build, Seed = c.Options.Seed, Mode = c.Options.Quick ? "quick" : "full", Area = [Math.Round(c.Area.X0), Math.Round(c.Area.Y0), Math.Round(c.Area.X1), Math.Round(c.Area.Y1)], Captures = c.Tops.Count, Tiles = [.. c.Tops.Select(t => new[] { t.Centre.X, t.Centre.Y, t.Size }).DistinctBy(t => (t[0], t[1]))],
            Measurements = measurements.Count, Checked = [.. scores.Select(s => $"{s.Theme} {s.Quantity}").Distinct()], NotChecked = Gaps(c, scores), Notes = [.. c.Notes, .. Settled(measurements)], Facts = [.. PackageTotals(c).Concat(c.Facts.Select(f => $"Published: {f.Theme}, {f.What}: {f.Value} {f.Unit} ({f.Source})"))],
            Layers = [.. layers.Values.Select(l => new LayerUse { Id = l.Id, Theme = l.Theme, Role = c.IsSource(l) ? "source" : "evidence", Date = l.Info.Date ?? "unknown", AccuracyM = l.Accuracy, Coverage = Math.Round(c.Coverage(l), 3), Licence = l.Info.Licence, Note = l.Info.Note, UsedToBuild = l.Info.UsedToBuild.ValueKind == JsonValueKind.Undefined ? "not stated" : l.Info.UsedToBuild.ToString() })],
            Scores = [.. scores], Totals = Count(findings),
            Shifts = [.. Judge.Shifts(measurements)], Patterns = [.. patterns], FindingCount = findings.Count, Findings = [.. findings], Seconds = seconds
        };
    }

    private static IEnumerable<string> Settled(List<Measurement> measurements)
    {
        foreach (var g in measurements.Where(Judge.Settled).GroupBy(m => (m.Subject.Theme, m.Quantity)).OrderByDescending(g => g.Count()))
            yield return $"{g.Key.Theme} {g.Key.Quantity}: at {g.Count()} places a map disagrees with the game but a direct measurement sides with the game. They are not listed as errors; the scores against that map still count them.";
    }

    // Published totals rarely cover exactly the checked area, so they stand next to each other without a verdict.
    private static IEnumerable<string> PackageTotals(CheckContext c)
    {
        if (c.Facts.Count == 0) yield break;
        var inside = c.Net.Roads.Where(r => r.Driven && c.Area.Contains(r.Line[r.Line.Length / 2])).ToArray();
        foreach (var g in inside.GroupBy(r => r.Class).OrderByDescending(g => g.Sum(r => r.Length)))
            yield return FormattableString.Invariant($"Package: {g.Key} roads in the checked area: {g.Sum(r => r.Length) / 1000:0.0} km, {g.Sum(r => r.Length * (r.Feature.Number("lanes") is var n && double.IsFinite(n) ? n : 2)) / 1000:0.0} km of lanes, median width {Statistics.Median(g.Select(r => r.Width)):0.0} m");
    }

    private static Tally[] Count(IEnumerable<Finding> findings) => [.. findings.GroupBy(f => (f.Theme, f.Quantity, f.Cause, f.Independent)).Select(g => new Tally { Theme = g.Key.Theme, Quantity = g.Key.Quantity, Cause = g.Key.Cause, Independent = g.Key.Independent, Places = g.Count() }).OrderByDescending(t => t.Places)];

    private static string[] Gaps(CheckContext c, List<Score> scores)
    {
        var gaps = new List<string>();
        foreach (var (theme, quantity) in new[] { ("roads", "presence"), ("roads", "offset"), ("roads", "width"), ("roads", "surface"), ("junctions", "size"), ("paint", "centre_line"), ("buildings", "presence"), ("buildings", "position"), ("buildings", "size"), ("buildings", "height"), ("buildings", "roof"), ("buildings", "class"), ("trees", "cover"), ("water", "presence"), ("terrain", "height"), ("poles", "presence"), ("signs", "presence") })
        {
            var own = scores.Where(s => s.Theme == theme && s.Quantity == quantity).ToArray();
            if (own.Length == 0) gaps.Add($"{theme} {quantity}: no evidence at all");
            else if (!own.Any(s => s.Independent)) gaps.Add($"{theme} {quantity}: only compared with data the game was built from, so realism is unknown");
        }
        if (c.Tops.Count == 0) gaps.Add("what the game draws: no captures in this run");
        return [.. gaps];
    }

    // The worst places with few repeats of one mistake, because a list of ten copies of the same error tells nobody much.
    public IEnumerable<Finding> Worst(int count, int perPattern = 2)
    {
        var used = new Dictionary<string, int>();
        var subjects = new HashSet<string>();
        foreach (var f in Findings)
        {
            string key = f.Key + "/" + f.Kind;
            int n = used.GetValueOrDefault(key);
            if (n >= perPattern || !subjects.Add(f.Subject)) continue;
            used[key] = n + 1;
            yield return f;
            if (--count == 0) yield break;
        }
    }

    public void Save(string path) => File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions));
    public static Report Load(string path) => JsonSerializer.Deserialize<Report>(File.ReadAllBytes(path), JsonOptions) ?? throw new InvalidDataException($"{path} is empty.");

    public static readonly JsonSerializerOptions JsonOptions = new(Json.Options) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) } };
}
