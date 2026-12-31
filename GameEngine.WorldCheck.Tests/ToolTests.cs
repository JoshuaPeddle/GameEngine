using System.Text;
using GameEngine.WorldCheck.Checks;
using GameEngine.WorldCheck.Synthetic;

namespace GameEngine.WorldCheck.Tests;

public class ToolTests
{
    private string _folder = "";

    [SetUp]
    public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("worldcheck-test").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, true);

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(_folder, name), text);

    private CheckConfig SmallWorld(double storedWidth = 8)
    {
        string Roads(double width) => $$$"""{"type":"FeatureCollection","features":[{"type":"Feature","geometry":{"type":"LineString","coordinates":[[-100,0],[100,0]]},"properties":{"class":"residential","name":"Main Street","width":{{{width}}}}}]}""";
        Write("roads.geojson", Roads(storedWidth));
        Write("surveyed.geojson", Roads(8));
        Write("package.json", """{"format":"world-check-layers","version":1,"name":"small","layers":[{"id":"roads","theme":"roads","type":"lines","file":"roads.geojson","date":"2024"}]}""");
        Write("reference.json", """{"format":"world-check-layers","version":1,"name":"survey","layers":[{"id":"survey","theme":"roads","type":"lines","file":"surveyed.geojson","date":"2024","accuracy_m":0.3,"licence":"none","used_to_build":false}]}""");
        Write("config.json", """{"name":"Small","package":"package.json","references":["reference.json"]}""");
        return CheckConfig.Load(Path.Combine(_folder, "config.json"));
    }

    [Test]
    public void ARunWritesReportPagePicturesAndQuestions()
    {
        string output = Path.Combine(_folder, "out");
        var summary = CheckRun.Run(SmallWorld(storedWidth: 5), new RunOptions { Output = output, Table = true });
        var report = Report.Load(summary.Report);
        Assert.Multiple(() =>
        {
            Assert.That(report.Findings.Select(f => f.Quantity), Does.Contain("width"));
            Assert.That(report.Findings.First(f => f.Quantity == "width").Cause, Is.EqualTo(Cause.Data));
            foreach (string file in new[] { "report.html", "heat.png", "questions.json", "measurements.csv" }) Assert.That(Path.Combine(output, file), Does.Exist);
            Assert.That(Path.Combine(output, report.Findings[0].Picture!), Does.Exist);
            Assert.That(report.NotChecked, Has.Some.Contains("no captures"));
        });
    }

    [Test]
    public void LimitsFailOnBadAndOnMissingMeasurementsButPassOnGoodOnes()
    {
        var bad = Report.Load(CheckRun.Run(SmallWorld(storedWidth: 5), new RunOptions { Output = Path.Combine(_folder, "bad") }).Report);
        var good = Report.Load(CheckRun.Run(SmallWorld(), new RunOptions { Output = Path.Combine(_folder, "good") }).Report);
        var width = new Thresholds { Limits = [new Limit { Theme = "roads", Quantity = "width", WithinAtLeast = 0.9, SamplesAtLeast = 1 }] };
        var trees = new Thresholds { Limits = [new Limit { Theme = "trees", Quantity = "cover", WithinAtLeast = 0.5 }] };
        Assert.Multiple(() =>
        {
            Assert.That(width.Failures(bad, null), Has.Count.EqualTo(1));
            Assert.That(width.Failures(good, null), Is.Empty);
            Assert.That(trees.Failures(good, null).Single(), Does.Contain("not measured"));
        });
        var progress = Comparison.Of(bad, good);
        Assert.Multiple(() => { Assert.That(progress.Fixed, Is.GreaterThan(0)); Assert.That(progress.New, Is.Zero); Assert.That(Comparison.Of(good, bad).New, Is.EqualTo(progress.Fixed)); });
    }

    [Test]
    public void APlaceThatWasNotCapturedAgainIsNotCalledFixed()
    {
        var finding = new Finding { Theme = "roads", Quantity = "width", Kind = "residential", Problem = "too narrow", Cause = Cause.Drawing, X = 500, Evidence = "package", Error = -1 };
        var before = new Report { Findings = [finding], Tiles = [[500, 0, 128]], Area = [0, 0, 1000, 1000] };
        var after = new Report { Tiles = [[0, 0, 128]], Area = [0, 0, 1000, 1000] };
        var c = Comparison.Of(before, after);
        Assert.Multiple(() => { Assert.That(c.Fixed, Is.Zero); Assert.That(c.NotMeasuredAgain, Is.EqualTo(1)); });
    }

    [Test]
    public void ThePlanRepeatsForASeedAndCoversEveryKindOfRoad()
    {
        var package = SyntheticWorld.Create(3).Package();
        CheckContext With(int seed) => new(package, null, [], new CheckOptions { Seed = seed, Area = SyntheticWorld.Area });
        string Centres(int seed) => string.Join(";", SamplePlanner.Plan(With(seed), 20).Requests.Select(r => $"{r.Stratum}{r.Center![0]},{r.Center[1]}"));
        string first = Centres(1), again = Centres(1);
        Assert.Multiple(() =>
        {
            Assert.That(again, Is.EqualTo(first));
            Assert.That(Centres(2), Is.Not.EqualTo(first));
            Assert.That(first, Does.Contain("secondary/").And.Contain("residential/").And.Contain("major junction"));
        });
    }

    [Test]
    public void ANamedAreaIsPlannedWholeAndReportedOnItsOwn()
    {
        var package = SyntheticWorld.Create(3).Package();
        var area = new NamedArea { Name = "Model street", Box = [-100, -100, 100, 100] };
        var context = new CheckContext(package, null, [], new CheckOptions { Area = SyntheticWorld.Area, NamedAreas = [area] });
        var tiles = SamplePlanner.Plan(context, 4).Requests.Where(r => r.Stratum == "Model street").ToArray();
        var near = new Measurement { Subject = new Subject { Theme = "roads", Kind = "residential", Id = "a", Position = default, RoadDistance = 0 }, Quantity = "width", Tolerance = 0.5 };
        near.Add(new Reading(Stage.Package, "package", 8, 0)).Add(new Reading(Stage.Capture, "capture", 6, 0.1));
        var result = Report.From(context, "x", [near], []).NamedAreas.Single();
        Assert.Multiple(() =>
        {
            Assert.That(tiles, Has.Length.GreaterThanOrEqualTo(8));
            Assert.That(tiles.Select(t => t.Weight), Is.All.EqualTo(1));
            Assert.That(result.Findings, Is.EqualTo(1));
            Assert.That(result.Scores.Single().Within, Is.Zero);
        });
    }

    [Test]
    public void PartsOfABuildingKeepTheirOwnHeights()
    {
        var feature = new Feature
        {
            Index = 0, Polygon = new Polygon([[new P2(0, 0), new P2(20, 0), new P2(20, 10), new P2(0, 10)]]),
            Properties = System.Text.Json.JsonDocument.Parse("""{"base":100,"height":5,"roof":"flat","parts":[{"outline":[[[0,0],[10,0],[10,10],[0,10]]],"height":9,"roof":"flat"}]}""").RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value)
        };
        var model = BuildingModel.From(feature, _ => 0);
        Assert.Multiple(() => { Assert.That(model.RoofAt(new P2(5, 5)), Is.EqualTo(109)); Assert.That(model.RoofAt(new P2(15, 5)), Is.EqualTo(105)); Assert.That(model.Top, Is.EqualTo(109)); });
    }

    // Naming a value for gaps, even one that never occurs, takes the long way through every sample.
    [Test]
    public void TheShortWayToReadHeightsGivesExactlyWhatTheLongWayDoes()
    {
        var random = new Random(4);
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>([.. Enumerable.Range(0, 7 * 5).Select(i => i == 16 ? float.NaN : random.NextSingle() * 90 - 20)]).ToArray();
        using var quick = new Raster(bytes, 7, 5, 0.5, 10, 20, SampleFormat.F32);
        using var thorough = new Raster(bytes, 7, 5, 0.5, 10, 20, SampleFormat.F32, nodata: -9999);
        for (int row = -8; row <= 48; row++)
            for (int col = -8; col <= 64; col++)
            {
                var p = new P2(10 + col * 0.0625, 20 - row * 0.0625);
                Assert.That(quick.Sample(p), Is.EqualTo(thorough.Sample(p)), p.ToString());
            }
        Assert.That(new[] { new P2(9.99, 19), new P2(13.01, 19), new P2(11, 20.01), new P2(11, 17.99) }.Select(quick.Sample), Is.All.NaN, "outside");
        Assert.That(new[] { new P2(10, 20), new P2(13, 18), new P2(11.2, 18.3) }.Select(quick.Sample), Has.None.NaN, "inside");
    }

    [Test]
    public void CapturesSurviveTheTripThroughFiles()
    {
        var frame = new ModelRenderer(SyntheticWorld.Create(3).Package()).Top("a", default, 64, 128);
        frame.Save(_folder);
        var notes = new List<string>();
        var loaded = CaptureFrame.Load(_folder, CaptureRequest.Top("a", default, 64, 128), notes)!;
        Assert.Multiple(() =>
        {
            Assert.That(notes, Is.Empty);
            Assert.That(loaded.Class, Is.EqualTo(frame.Class));
            Assert.That(loaded.HeightAt(4000), Is.EqualTo(frame.HeightAt(4000)).Within(0.011));
            Assert.That(Enumerable.Range(0, frame.Class.Length).All(i => loaded.ObjectAt(i) == frame.ObjectAt(i)), Is.True);
        });
    }

    [Test]
    public void ARequestTheGameCouldNotServeIsReportedAndNotGuessed()
    {
        Write("b.json", """{"error":"outside the map"}""");
        var notes = new List<string>();
        Assert.That(CaptureFrame.Load(_folder, CaptureRequest.Top("b", default, 64, 64), notes), Is.Null);
        Assert.That(notes.Single(), Does.Contain("outside the map"));
    }

    [Test]
    public void WrongFilesAreRefusedWithAReason()
    {
        SmallWorld();
        Write("package.json", """{"format":"world-check-layers","version":1,"layers":[{"id":"h","theme":"terrain","type":"raster","file":"h.u16","format":"u16","width":10,"height":10,"spacing":1}]}""");
        File.WriteAllBytes(Path.Combine(_folder, "h.u16"), Encoding.ASCII.GetBytes("short"));
        Assert.That(() => LayerSet.Load(Path.Combine(_folder, "package.json")), Throws.TypeOf<InvalidDataException>().With.Message.Contains("needs 200"));
    }

    [Test]
    public void TreesInOneLineAlongTheMapGridAreFoundWithoutEvidence()
    {
        var town = SyntheticWorld.Create(5);
        for (int i = 0; i < 25; i++) town.Trees.Add(new TownTree(new P2(41.5, -140 + i * 11), 6, 2));
        var findings = new SeamCheck().Run(new CheckContext(town.Package(), null, [], new CheckOptions { Area = SyntheticWorld.Area })).SelectMany(Judge.Findings).ToArray();
        Assert.That(findings, Is.Not.Empty);
        Assert.That(findings.Select(f => f.X), Is.All.EqualTo(41.5).Within(3));
    }

    [Test]
    public void TheCrowdedEdgeOfAWoodIsNotASeam()
    {
        var town = SyntheticWorld.Create(5);
        var random = new Random(1);
        for (int i = 0; i < 900; i++) town.Trees.Add(new TownTree(new P2(40 + 60 * Math.Pow(random.NextDouble(), 1.2), -150 + random.NextDouble() * 300), 4, 1));
        Assert.That(new SeamCheck().Run(new CheckContext(town.Package(), null, [], new CheckOptions { Area = SyntheticWorld.Area })).SelectMany(Judge.Findings), Is.Empty);
    }

    [TestCase(0, 0)]
    [TestCase(3.4, 1)]
    public void ACentreLineAlongTheEdgeIsReported(double aside, int findings)
    {
        static System.Text.Json.JsonElement Value(object v) => SyntheticWorld.Value(v);
        var road = new Feature { Index = 0, Line = [new P2(-100, 0), new P2(100, 0)], Properties = new Dictionary<string, System.Text.Json.JsonElement> { ["class"] = Value("primary"), ["width"] = Value(8.0), ["lanes"] = Value(2) } };
        var line = new Feature { Index = 0, Line = [new P2(-80, aside), new P2(80, aside)], Properties = new Dictionary<string, System.Text.Json.JsonElement> { ["kind"] = Value("centre"), ["road"] = Value(0) } };
        var package = new LayerSet { Layers = [new Layer(new LayerInfo { Id = "roads", Theme = "roads" }, [road]), new Layer(new LayerInfo { Id = "paint", Theme = "paint" }, [line])] };
        Assert.That(new PaintCheck().Run(new CheckContext(package, null, [], new CheckOptions())).SelectMany(Judge.Findings).Count(), Is.EqualTo(findings));
    }

    [Test]
    public void AShiftCommonToAllRoadsIsReportedOnce()
    {
        var truth = SyntheticWorld.Create(9);
        var (ground, surface) = truth.Lidar(9);
        var moved = truth.Copy();
        for (int i = 0; i < moved.Roads.Count; i++) moved.Roads[i] = moved.Roads[i] with { Line = [.. moved.Roads[i].Line.Select(p => p + new P2(2.4, 2.6))] };
        var context = new CheckContext(moved.Package(), new LayerSet { Layers = [ground, surface] }, [], new CheckOptions { Area = SyntheticWorld.Area });
        var shift = Judge.Shifts([.. new RoadCheck().Run(context)]).Single(s => s.Kind == "all");
        Assert.Multiple(() =>
        {
            Assert.That(shift.East, Is.EqualTo(-2.4).Within(0.4));
            Assert.That(shift.North, Is.EqualTo(-2.6).Within(0.4));
            Assert.That(shift.WithinAfter, Is.GreaterThan(0.95));
            Assert.That(shift.Independent, Is.True);
        });
    }
}
