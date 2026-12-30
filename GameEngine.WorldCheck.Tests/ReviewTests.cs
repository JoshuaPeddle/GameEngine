using GameEngine.WorldCheck.Checks;
using GameEngine.WorldCheck.Synthetic;
using SkiaSharp;

namespace GameEngine.WorldCheck.Tests;

public class ReviewTests
{
    private static readonly object All = true;
    private static readonly string[] Outline = ["presence", "position", "size", "rotation", "height"];

    private static SyntheticWorld Shifted(SyntheticWorld w, double east, double north)
    {
        var by = new P2(east, north);
        var s = w.Copy();
        for (int i = 0; i < s.Houses.Count; i++) s.Houses[i] = s.Houses[i] with { Centre = s.Houses[i].Centre + by };
        for (int i = 0; i < s.Roads.Count; i++) s.Roads[i] = s.Roads[i] with { Line = [.. s.Roads[i].Line.Select(p => p + by)] };
        return s;
    }

    private static (CheckContext Context, List<Measurement> Measurements, List<Finding> Findings) Check(LayerSet package, IEnumerable<Layer> sources, IEnumerable<Layer> evidence, IWorldCheck[]? checks = null, IReadOnlyList<CaptureFrame>? tops = null)
    {
        var c = new CheckContext(package, new LayerSet { Layers = [.. sources] }, [new LayerSet { Layers = [.. evidence] }], new CheckOptions { Area = SyntheticWorld.Area }) { Tops = tops ?? [] };
        Registration.Estimate(c);
        var m = (checks ?? [new RoadCheck(), new BuildingCheck()]).SelectMany(k => k.Run(c)).ToList();
        return (c, m, [.. m.SelectMany(Judge.Findings)]);
    }

    private static Score Score(CheckContext c, List<Measurement> m, string theme, string quantity, string against) =>
        Judge.Scores(m, c.Sources.Layers.Concat(c.References).ToDictionary(l => l.Id), (_, _) => 1, c.Registration).Single(s => s.Theme == theme && s.Quantity == quantity && s.Against == against && s.Compared == "package");

    [Test]
    public void AShiftAgainstItsOwnSourceIsAProcessingErrorAndNeverTakenOut()
    {
        var truth = SyntheticWorld.Create(21);
        var (c, m, f) = Check(Shifted(truth, 1.3, 1.3).Package(), [truth.RoadLayer("map_roads", used: All), truth.HouseLayer("map_houses", used: Outline, accuracy: 1)], []);
        Assert.Multiple(() =>
        {
            Assert.That(c.Registration, Is.Empty);
            Assert.That(f.Count(x => x is { Quantity: "position", Cause: Cause.Processing }), Is.GreaterThan(0.8 * truth.Houses.Count(h => SyntheticWorld.Area.Contains(h.Centre))));
            Assert.That(f.Where(x => x.Cause == Cause.Data), Is.Empty);
            Assert.That(Score(c, m, "buildings", "position", "map_houses").Bias, Is.EqualTo(1.84).Within(0.1));
        });
    }

    [Test]
    public void AShiftTakenOutOfAnIndependentMapStaysInTheScoreAndIsReportedWhenMapsAgree()
    {
        var truth = SyntheticWorld.Create(22);
        var game = Shifted(truth, 0, -1.4);
        var (c, m, _) = Check(game.Package(), [], [truth.HouseLayer("outlines", accuracy: 1, family: "one"), truth.RoadLayer("streets", accuracy: 1, family: "two")]);
        var score = Score(c, m, "buildings", "position", "outlines");
        var report = Report.From(c, "x", m, []);
        Assert.Multiple(() =>
        {
            Assert.That(score.Bias, Is.EqualTo(1.4).Within(0.1));
            Assert.That(score.RemovedNorth, Is.EqualTo(1.4).Within(0.1));
            Assert.That(report.Findings.Where(f => f.Theme == "map").Select(f => f.What).SingleOrDefault(), Does.Contain("outlines").And.Contain("streets").And.Contain("1.4 m"));
        });
    }

    [TestCase(1.5)]
    [TestCase(2.5)]
    public void ASidewaysShiftDoesNotTurnIntoRoofErrors(double metres)
    {
        int houses = 0, wrong = 0;
        foreach (int seed in new[] { 23, 24 })
        {
            var truth = SyntheticWorld.Create(seed);
            var (ground, surface) = truth.Lidar(seed);
            var (_, m, f) = Check(Shifted(truth, metres * 0.8, metres * 0.6).Package(), [ground, surface], [], [new BuildingCheck()]);
            houses += m.Count(x => x.Quantity == "roof_rise");
            wrong += f.Count(x => x.Quantity is "roof_rise" or "roof" or "ridge");
        }
        Assert.That(houses, Is.GreaterThan(100));
        Assert.That(wrong, Is.LessThanOrEqualTo(0.03 * houses));
    }

    [Test]
    public void ANarrowerRoadThanTheSourceSaysIsProcessing()
    {
        var truth = SyntheticWorld.Create(25);
        var package = truth.Copy();
        for (int i = 0; i < package.Roads.Count; i += 2) package.Roads[i] = package.Roads[i] with { Width = package.Roads[i].Width - 1.2 };
        var (_, _, f) = Check(package.Package(), [truth.RoadLayer("map_roads", used: All)], [truth.SurfaceLayer("paved", new Random(1))], [new RoadCheck()]);
        var width = f.Where(x => x.Quantity == "width").ToArray();
        Assert.That(width, Has.Length.GreaterThan(15));
        Assert.That(width.Select(x => x.Cause), Is.All.EqualTo(Cause.Processing));
    }

    [Test]
    public void AMapThatOnlyGaveTheNamesIsNotTreatedAsExactAboutPositions()
    {
        var truth = SyntheticWorld.Create(33);
        var rough = truth.Copy();
        // Among streets of one direction the errors cancel, so that no whole-map shift hides in them.
        var seen = new Dictionary<bool, int>();
        for (int i = 0; i < rough.Roads.Count; i++)
        {
            var r = rough.Roads[i];
            var along = r.Line[8] - r.Line[0];
            bool east = Math.Abs(along.X) > Math.Abs(along.Y);
            int turn = seen[east] = seen.GetValueOrDefault(east) + 1;
            double by = 2.4 * (turn % 3 - 1);
            rough.Roads[i] = r with { Line = [.. r.Line.Select(p => p + (r.Line[8] - r.Line[0]).Unit.Right * by)] };
        }
        var (c, _, f) = Check(truth.Package(), [rough.RoadLayer("names_map", used: new[] { "names", "class" }, accuracy: 2.5)], [], [new RoadCheck()]);
        Assert.That(c.Registration.GetValueOrDefault("names_map").Length, Is.LessThan(0.3), "the test itself");
        Assert.That(f.Where(x => x.Quantity == "offset"), Is.Empty);
    }

    [Test]
    public void AHouseNewerThanAnOldMapIsAChangeEvenWithoutSources()
    {
        var m = new Measurement { Subject = new Subject { Theme = "buildings", Kind = "house", Id = "h", Position = default, RoadDistance = 10 }, Quantity = "presence", Tolerance = 0.5 };
        m.Add(new Reading(Stage.Package, "package", 1, 0, YearFrom: 2024, YearTo: 2025)).Add(new Reading(Stage.Evidence, "old", 0, 0.2, Independent: true, YearFrom: 2009, YearTo: 2010));
        Assert.That(Judge.Findings(m).Single().Cause, Is.EqualTo(Cause.Change));
    }

    [Test]
    public void ABridgeDeckIsNotADrawingError()
    {
        var road = SyntheticWorld.Create(26);
        var package = road.Package();
        var deck = package.First("roads")!.Features[0];
        var bridged = new Feature { Index = 0, Line = deck.Line, Properties = new Dictionary<string, System.Text.Json.JsonElement>(deck.Properties) { ["bridge"] = SyntheticWorld.Value(true) } };
        var set = new LayerSet { Layers = [.. package.Layers.Select(l => l.Theme == "roads" ? new Layer(l.Info, [bridged, .. l.Features.Skip(1)]) : l)] };
        var middle = deck.Line[4];
        var flat = new ModelRenderer(package).Top("t", middle, 128, 512, trees: false);
        var raised = new CaptureFrame(flat.Class, [.. Enumerable.Range(0, flat.Class.Length).Select(i => (float)flat.HeightAt(i) + (flat.Class[i] == Classes.Road ? 6 : 0))]) { Id = "t", Centre = middle, Size = 128, Width = 512, Height = 512, TreesHidden = true };
        var (_, _, f) = Check(set, [], [], [new RoadCheck()], [raised]);
        Assert.That(f.Where(x => x.Subject.StartsWith("road:0/", StringComparison.Ordinal) && x.Quantity == "height"), Is.Empty);
    }

    [Test]
    public void NoisyLidarRaisesNoFalseRoadAlarms()
    {
        foreach (int seed in new[] { 27, 28, 29 })
        {
            var truth = SyntheticWorld.Create(seed);
            var (ground, surface) = truth.Lidar(seed, noise: 0.15);
            var (_, _, f) = Check(truth.Package(), [ground, surface], [], [new RoadCheck()]);
            Assert.That(f.Where(x => x.Cause != Cause.Unclear).Select(x => x.What), Is.Empty);
        }
    }

    [Test]
    public void AStreetThatChangesAlongItsWayIsNotNoise()
    {
        var truth = SyntheticWorld.Create(27);
        var (ground, _) = truth.Lidar(27);
        var road = truth.Roads[4];
        var u = (road.Line[8] - road.Line[0]).Unit;
        var g = ground.Raster!;
        var tilted = new float[g.Width * g.Height];
        // The cross fall swings by three percent along the street, as it does on bends and hills.
        for (int i = 0; i < tilted.Length; i++)
        {
            var p = new P2(g.West + i % g.Width, g.North - i / g.Width) - road.Line[0];
            tilted[i] = (float)(g.At(i % g.Width, i / g.Width) + 0.03 * Math.Sin(p.Dot(u) / 12) * p.Dot(u.Right));
        }
        var stations = Lines.Stations(road.Line, 5, 12);
        var bed = Measuring.Profiles.Bed(stations, Raster.FromFloats(tilted, g.Width, g.Height, 1, g.West, g.North));
        Assert.That(bed, Is.Not.Null);
        Assert.That(bed!.Value.Edges.Offset, Is.EqualTo(0).Within(0.5));
    }

    [Test]
    public void TheBedOfTheNextStreetIsNotTakenForAnother()
    {
        var truth = SyntheticWorld.Create(31);
        var (ground, _) = truth.Lidar(31);
        var stored = truth.Copy();
        var real = truth.Roads[4];
        // A street that does not exist, stored twelve metres beside a real one. The lidar shows only the real one.
        stored.Roads.Add(real with { Name = "Nowhere", Line = [.. real.Line.Select(p => p + (real.Line[8] - real.Line[0]).Unit.Right * 12)] });
        var (_, m, _) = Check(stored.Package(), [], [ground], [new RoadCheck()]);
        var offsets = m.Where(x => x.Quantity == "offset").ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(offsets.Any(x => x.Subject.Name == real.Name), "the real street is measured");
            Assert.That(offsets.Where(x => x.Subject.Name == "Nowhere").SelectMany(x => x.Readings.Where(r => r.Stage == Stage.Evidence)).Select(r => r.X), Is.Empty);
        });
    }

    [Test]
    public void AShiftOfTheRoadsAgainstTheirOwnSourceIsNeverTakenOut()
    {
        var truth = SyntheticWorld.Create(24);
        var shifted = truth.Copy();
        for (int i = 0; i < shifted.Roads.Count; i++) shifted.Roads[i] = shifted.Roads[i] with { Line = [.. shifted.Roads[i].Line.Select(p => p + new P2(1.6, 1.6))] };
        var (c, m, f) = Check(shifted.Package(), [truth.RoadLayer("roads_source", used: true, accuracy: 2)], [], [new RoadCheck()]);
        Assert.Multiple(() =>
        {
            Assert.That(c.Registration, Is.Empty);
            // Streets that run along the shift barely move sideways, so only about half of them can show it.
            Assert.That(f.Count(x => x is { Quantity: "offset", Cause: Cause.Processing }), Is.GreaterThan(0.4 * m.Count(x => x.Quantity == "offset")));
            Assert.That(f.Where(x => x.Quantity == "offset").Select(x => x.Cause), Has.All.EqualTo(Cause.Processing));
        });
    }

    [Test]
    public void AHeightPictureThatLiesAsideIsLookedUpWhereTheBuildingsStand()
    {
        var truth = SyntheticWorld.Create(26);
        var (_, surface) = truth.Lidar(26);
        var aside = new Layer(surface.Info, raster: Raster.FromFloats([.. Enumerable.Range(0, surface.Raster!.Width * surface.Raster.Height).Select(i => (float)surface.Raster.At(i % surface.Raster.Width, i / surface.Raster.Width))],
            surface.Raster.Width, surface.Raster.Height, surface.Raster.Spacing, surface.Raster.West + 1.5, surface.Raster.North));
        var (c, _, _) = Check(truth.Package(), [], [aside], [new BuildingCheck()]);
        Assert.That(c.RasterShift.GetValueOrDefault(surface.Id).X, Is.EqualTo(1.5).Within(0.4));
    }

    [TestCase(12, 0.6)]
    [TestCase(3.2, 0.9)]
    public void ABedFoundBesideTheLineIsLessCertainAndSaysSo(double metres, double most)
    {
        var truth = SyntheticWorld.Create(29);
        var (ground, _) = truth.Lidar(29);
        var stored = truth.Copy();
        // The second cross street is the narrow one, so its real bed no longer reaches the stored line.
        int narrow = stored.Roads.FindIndex(r => r.Width < 7);
        var road = stored.Roads[narrow];
        stored.Roads[narrow] = road with { Line = [.. road.Line.Select(p => p + (road.Line[8] - road.Line[0]).Unit.Right * metres)] };
        var (_, _, f) = Check(stored.Package(), [], [ground], [new RoadCheck()]);
        var found = f.Where(x => x.Quantity == "offset" && x.Name == road.Name).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(found, Is.Not.Empty);
            Assert.That(found.Select(x => x.Confidence), Has.All.LessThanOrEqualTo(most));
            Assert.That(found.Select(x => x.Reason), Has.All.Contains("beside the stored line"));
        });
    }

    [Test]
    public void AMapThatSidesWithThePackageAgainstItsSourceLeavesTheCaseUnclear()
    {
        var m = new Measurement { Subject = new Subject { Theme = "buildings", Kind = "house", Id = "h", Position = default, RoadDistance = 10 }, Quantity = "height", Tolerance = 0.8 };
        m.Add(new Reading(Stage.Package, "package", 5, 0)).Add(new Reading(Stage.Source, "lidar", 8, 0.2, Direct: true)).Add(new Reading(Stage.Evidence, "map", 5, 0.2, Independent: true));
        Assert.That(Judge.Findings(m).Single().Cause, Is.EqualTo(Cause.Unclear));
    }

    [Test]
    public void ConfidenceFallsWithTheMeasuringError()
    {
        var m = new Measurement { Subject = new Subject { Theme = "roads", Kind = "r", Id = "r", Position = default }, Quantity = "width", Tolerance = 0.8 };
        double At(double sigma) => m.Confidence(new Reading(Stage.Package, "package", 8, 0), new Reading(Stage.Evidence, "e", 6, sigma));
        Assert.Multiple(() => { Assert.That(At(0.2), Is.GreaterThan(0.99)); Assert.That(At(1.2), Is.EqualTo(0.841).Within(0.01)); Assert.That(At(5), Is.LessThan(0.62)); });
    }

    [Test]
    public void ALayerOfTheSameOriginAsASourceIsNotIndependent()
    {
        var w = SyntheticWorld.Create(3);
        var source = w.HouseLayer("source", used: new[] { "position" }, family: "survey");
        var sibling = w.HouseLayer("sibling", family: "survey");
        var stranger = w.HouseLayer("stranger", family: "other");
        var c = new CheckContext(w.Package(), new LayerSet { Layers = [source] }, [new LayerSet { Layers = [sibling, stranger] }], new CheckOptions());
        Assert.Multiple(() =>
        {
            Assert.That(c.Independent(source, "position"), Is.False);
            Assert.That(c.Independent(sibling, "position"), Is.False);
            Assert.That(c.Independent(sibling, "height"), Is.True);
            Assert.That(c.Independent(stranger, "position"), Is.True);
        });
    }

    // Worked out by hand: looking east from the origin, 90 degrees wide, so the focal length is 100 pixels.
    [TestCase(0, 0, 10, 0, 0, 100, 50)]
    [TestCase(0, 0, 10, -10, 0, 200, 50)]
    [TestCase(0, 0, 10, 0, 5, 100, 0)]
    [TestCase(45, 0, 10, 0, 10, 100, 50)]
    [TestCase(0, 90, 10, 0, 5, 50, 50)]
    [TestCase(0, 90, 10, -5, 0, 100, 0)]
    public void TheCameraFollowsTheContract(double pitch, double roll, double x, double y, double z, double col, double row)
    {
        var seen = new Camera(default, 0, 90, pitch, roll, 90, 200, 100).Project(new P2(x, y), z);
        Assert.Multiple(() => { Assert.That(seen.Col, Is.EqualTo(col).Within(0.01)); Assert.That(seen.Row, Is.EqualTo(row).Within(0.01)); });
    }

    [Test]
    public void EveryCheckIsRunAndFindsItsOwnKindOfError()
    {
        Assert.That(WorldChecker.Checks.Select(k => k.Theme), Is.EquivalentTo(new[] { "roads", "junctions", "paint", "buildings", "trees", "wires", "parking", "water", "terrain", "poles", "signs", "seams", "surface", "views" }));
        var truth = SyntheticWorld.Create(30);
        static Layer Points(string id, string theme, IEnumerable<P2> at, bool evidence) => new(new LayerInfo { Id = id, Theme = theme, Type = "points", Date = "2024", AccuracyM = 0.3, UsedToBuild = SyntheticWorld.Value(!evidence) }, [.. at.Select((p, i) => new Feature { Index = i, Point = p })]);
        static Layer Ponds(string id, IEnumerable<P2> at) => new(new LayerInfo { Id = id, Theme = "water", Type = "polygons", Date = "2024", UsedToBuild = SyntheticWorld.Value(false) }, [.. at.Select((p, i) => new Feature { Index = i, Polygon = new Polygon([[p, p + new P2(20, 0), p + new P2(20, 15), p + new P2(0, 15)]]) })]);
        var beside = truth.Roads[5].Line[4] + new P2(4, 4);
        var package = truth.Package();
        var hill = package.First("terrain")!.Raster!;
        var raised = new float[hill.Width * hill.Height];
        for (int i = 0; i < raised.Length; i++) raised[i] = (float)hill.At(i % hill.Width, i / hill.Width) + 1;
        var survey = new Layer(new LayerInfo { Id = "survey", Theme = "terrain", Type = "raster", Date = "2024", HeightAccuracyM = 0.1, UsedToBuild = SyntheticWorld.Value(false) }, raster: Raster.FromFloats(raised, hill.Width, hill.Height, hill.Spacing, hill.West, hill.North));
        var c = new CheckContext(new LayerSet { Layers = [.. package.Layers, Points("signs", "signs", [beside], false), Ponds("water", [new P2(0, 0)])] }, null,
            [new LayerSet { Layers = [survey, Points("seen_poles", "poles", truth.Poles.Skip(5), true), Points("seen_signs", "signs", [beside + new P2(60, 0), truth.Roads[7].Line[4]], true), Ponds("seen_water", [new P2(0, 0), new P2(60, 60)])] }], new CheckOptions { Area = SyntheticWorld.Area });
        foreach (var (theme, quantity) in new[] { ("terrain", "height"), ("poles", "presence"), ("signs", "presence"), ("water", "presence") })
            Assert.That(WorldChecker.Checks.Single(k => k.Theme == theme).Run(c).SelectMany(Judge.Findings).Where(f => f.Quantity == quantity), Is.Not.Empty, theme);
    }

    [Test]
    public void AMissingArmBareWoodsAndAPaintedMouthAreFoundInTheDrawing()
    {
        var truth = SyntheticWorld.Create(32);
        var wooded = truth.Trees.OrderBy(t => t.At.Length).First().At;
        for (int x = -4; x <= 4; x++) for (int y = -4; y <= 4; y++) truth.Trees.Add(truth.Trees[0] with { At = wooded + new P2(3 * x, 3 * y), Crown = 2.5 });
        var package = truth.Package();
        var net = new RoadNet(package.First("roads"));
        var junction = net.Junctions.First(j => j.Roads.Length == 4 && SyntheticWorld.Area.Grow(-90).Contains(j.Point));
        var drawing = truth.Copy();
        int gone = junction.Roads[0];
        drawing.Roads[gone] = drawing.Roads[gone] with { Line = [new P2(330, 330), new P2(340, 330)] };
        drawing.Trees.Clear();
        var renderer = new ModelRenderer(drawing.Package());
        var (bare, full) = (renderer.Top("b", junction.Point, 128, 640, trees: false), renderer.Top("f", junction.Point, 128, 640));
        // A line painted along the edge of one road, straight over the mouth of the road beside it.
        var (arm, line) = net.ArmsOf(junction)[1];
        var into = (line[1] - line[0]).Unit;
        for (int i = 0; i < bare.Class.Length; i++)
            if (bare.Class[i] == Classes.Road && Math.Abs((bare.At(i) - junction.Point).Dot(into) - 4.4) < 0.25 && Math.Abs((bare.At(i) - junction.Point).Cross(into)) < 6) bare.Class[i] = Classes.Paint;
        var wood = renderer.Top("w", wooded, 128, 640);
        var (_, _, f) = Check(package, [], [], [new JunctionCheck(), new TreeCheck(), new SurfaceCheck()], [bare, full, wood]);
        Assert.Multiple(() =>
        {
            Assert.That(f.Any(x => x is { Theme: "junctions", Quantity: "arms", Cause: Cause.Drawing, Error: -1 }), "arm");
            Assert.That(f.Any(x => x is { Theme: "trees", Quantity: "cover", Problem: "too little", Cause: Cause.Drawing }), "trees");
            Assert.That(f.Any(x => x.Quantity == "mouth" && x.Subject.StartsWith($"mouth:{arm.Index}@", StringComparison.Ordinal)), "mouth");
        });
    }

    [Test]
    public void JunctionsInTheMiddleOfALineAreSeen()
    {
        static Feature Road(int i, params P2[] line) => new() { Index = i, Line = line, Properties = new Dictionary<string, System.Text.Json.JsonElement> { ["class"] = SyntheticWorld.Value("residential"), ["width"] = SyntheticWorld.Value(8.0) } };
        var net = new RoadNet(new Layer(new LayerInfo { Id = "roads", Theme = "roads" }, [Road(0, new P2(-100, 0), new P2(100, 0)), Road(1, new P2(20, 0), new P2(20, 80)), Road(2, new P2(-40, -50), new P2(-40, 50))]));
        Assert.That(net.Junctions.Select(j => (j.Point.X, net.ArmsOf(j).Count)), Is.EquivalentTo(new[] { (20.0, 3), (-40.0, 4) }));
    }

    [Test]
    public void APointCanBePrinted() => Assert.That(new P2(1.5, -2).ToString(), Is.EqualTo("(1.5, -2)"));

    // The capture here comes from a plain drawing canvas, not from the checker's own renderer.
    [Test]
    public void ACaptureFromAnotherPainterIsMeasuredRight()
    {
        var truth = SyntheticWorld.Create(31);
        var package = truth.Package();
        var centre = truth.Roads[9].Line[4];
        const int Pixels = 768;
        const float Scale = Pixels / 128f;
        SKPoint On(P2 p) => new((float)(p.X - centre.X + 64) * Scale, (float)(centre.Y + 64 - p.Y) * Scale);
        using var bitmap = new SKBitmap(new SKImageInfo(Pixels, Pixels, SKColorType.Gray8, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(1, 1, 1));
            foreach (var r in truth.Roads)
            {
                using var pen = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = (float)(r.Width - 2) * Scale, Color = new SKColor(2, 2, 2), IsAntialias = false };
                for (int i = 1; i < r.Line.Length; i++) canvas.DrawLine(On(r.Line[i - 1]), On(r.Line[i]), pen);
            }
            foreach (var h in truth.Houses.Where((_, i) => i % 4 != 0))
            {
                using var path = new SKPathBuilder();
                path.AddPoly([.. h.Outline.Rings[0].Select(p => On(p + new P2(2.5, 0)))]);
                using var shape = path.Detach();
                using var fill = new SKPaint { Color = new SKColor(6, 6, 6), IsAntialias = false };
                canvas.DrawPath(shape, fill);
            }
        }
        var frame = new CaptureFrame(bitmap.GetPixelSpan().ToArray()) { Id = "x", Centre = centre, Size = 128, Width = Pixels, Height = Pixels, TreesHidden = true };
        var (_, m, f) = Check(package, [], [], null, [frame]);
        var width = f.Where(x => x is { Theme: "roads", Quantity: "width" }).ToArray();
        var moved = f.Where(x => x is { Theme: "buildings", Quantity: "position" }).ToArray();
        int inside = truth.Houses.Where((h, i) => i % 4 == 0 && frame.Bounds.Grow(-9).Contains(h.Centre)).Count();
        Assert.Multiple(() =>
        {
            Assert.That(width, Is.Not.Empty);
            Assert.That(width.Select(x => x.Error), Is.All.EqualTo(-2).Within(0.4));
            Assert.That(moved, Is.Not.Empty);
            Assert.That(moved.Select(x => x.Error), Is.All.EqualTo(2.5).Within(0.6));
            Assert.That(f.Count(x => x is { Theme: "buildings", Quantity: "presence", Problem: "missing" }), Is.InRange(Math.Max(1, inside - 1), inside + 3));
        });
    }
}
