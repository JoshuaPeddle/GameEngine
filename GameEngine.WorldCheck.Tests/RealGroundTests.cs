using GameEngine.WorldCheck.Checks;

namespace GameEngine.WorldCheck.Tests;

// Real lidar and real street lines of a Canadian town, so that the road measurement is tested on ground that nobody invented.
public class RealGroundTests
{
    private static string At(string name) => Path.Combine(AppContext.BaseDirectory, "RealGround", name);

    private static readonly Lazy<Layer> Ground = new(() =>
    {
        var info = new LayerInfo { Id = "lidar", Theme = "terrain", Type = "raster", File = "ground.u16.gz", Format = "u16", Width = 501, Height = 501, Spacing = 1, WestX = -250, NorthY = 250, Scale = 0.01, Offset = -100, Nodata = 0, Date = "2024", AccuracyM = 0.3, HeightAccuracyM = 0.1 };
        return new Layer(info, raster: Raster.Open(info, At("ground.u16.gz")));
    });

    private static readonly LayerInfo Info = new() { Id = "roads", Theme = "roads", Type = "lines", Date = "2024" };
    private static readonly Lazy<Feature[]> Streets = new(() => [.. GeoJson.Read(File.ReadAllBytes(At("streets.geojson")), Info).Where(f => f.Line.Length > 1).Select((f, i) => new Feature { Index = i, Properties = f.Properties, Line = f.Line })]);

    // What the lidar says about every readable stretch, with one street moved to its right and the others left alone.
    private static Dictionary<string, double> Offsets(int street = -1, double aside = 0)
    {
        P2[] Move(P2[] line) => [.. line.Select((p, i) => p + (line[Math.Min(i + 1, line.Length - 1)] - line[Math.Max(i - 1, 0)]).Unit.Right * aside)];
        var streets = Streets.Value.Select(f => f.Index != street ? f : new Feature { Index = f.Index, Properties = f.Properties, Line = Move(f.Line) }).ToArray();
        var c = new CheckContext(new LayerSet { Layers = [new Layer(Info, streets)] }, null, [new LayerSet { Layers = [Ground.Value] }], new CheckOptions { Area = Box.Around(default, 230) });
        return new RoadCheck().Run(c).Where(m => m.Quantity == "offset").SelectMany(m => m.Readings.Where(r => r.Layer == "lidar" && !r.Alone).Select(r => (m.Subject.Id, r.X))).ToDictionary(m => m.Id, m => m.X);
    }

    private static readonly Lazy<Dictionary<string, double>> Untouched = new(() => Offsets());

    // The street lines were drawn from pictures by people who never saw this lidar.
    [Test]
    public void TheMapAndTheLidarAgreeWhereABedIsRead()
    {
        TestContext.Out.WriteLine($"{Untouched.Value.Count} readable: {string.Join(" ", Untouched.Value.Values.Select(v => v.ToString("0.0")))}");
        Assert.That(Untouched.Value, Has.Count.GreaterThanOrEqualTo(8));
        Assert.That(Untouched.Value.Values, Has.All.InRange(-2.5, 2.5));
    }

    [TestCase(2.5)]
    [TestCase(-2.5)]
    [TestCase(4)]
    [TestCase(-4)]
    public void AStreetMovedByAKnownDistanceIsReadBack(double metres)
    {
        var errors = new List<double>();
        foreach (int street in Untouched.Value.Keys.Select(k => int.Parse(k[5..].Split('/')[0])).Distinct())
        {
            var moved = Offsets(street, metres);
            errors.AddRange(Untouched.Value.Where(u => u.Key.StartsWith($"road:{street}/", StringComparison.Ordinal) && moved.ContainsKey(u.Key)).Select(u => moved[u.Key] - u.Value + metres));
        }
        TestContext.Out.WriteLine($"{metres}: {errors.Count} of {Untouched.Value.Count}, {string.Join(" ", errors.Select(e => e.ToString("0.0")))}");
        Assert.Multiple(() =>
        {
            Assert.That(errors, Has.Count.GreaterThanOrEqualTo((int)(0.8 * Untouched.Value.Count)));
            Assert.That((double)errors.Count(e => Math.Abs(e) <= 1) / errors.Count, Is.GreaterThanOrEqualTo(0.85));
        });
    }
}
