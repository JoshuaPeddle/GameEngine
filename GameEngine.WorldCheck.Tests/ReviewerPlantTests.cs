using GameEngine.WorldCheck.Checks;
using GameEngine.WorldCheck.Synthetic;

namespace GameEngine.WorldCheck.Tests;

// The errors that an independent reviewer planted, over three towns, with the causes he expected.
public class ReviewerPlantTests
{
    private sealed record Plant(string Name, string Quantity, Cause Cause, string Subject);

    private static readonly Lazy<Dictionary<string, (int Planted, int Found, int Right)>> Results = new(Run);

    private static Dictionary<string, (int, int, int)> Run()
    {
        var results = new Dictionary<string, (int Planted, int Found, int Right)>();
        foreach (var (name, found, right) in new[] { 11, 12, 13 }.AsParallel().AsOrdered().SelectMany(Town))
        {
            var r = results.GetValueOrDefault(name);
            results[name] = (r.Planted + 1, r.Found + (found ? 1 : 0), r.Right + (right ? 1 : 0));
        }
        foreach (var r in results) TestContext.Out.WriteLine($"{r.Key}: {r.Value}");
        return results;
    }

    private static List<(string Name, bool Found, bool Right)> Town(int seed)
    {
        var random = new Random(seed);
        var truth = SyntheticWorld.Create(seed);
        var (ground, surface) = truth.Lidar(seed);
        var plants = new List<Plant>();
        var houses = new Queue<int>(Enumerable.Range(0, truth.Houses.Count).Where(i => truth.Houses[i].Length < 20 && SyntheticWorld.Area.Grow(-25).Contains(truth.Houses[i].Centre)).OrderBy(_ => random.Next()));
        var roads = new Queue<int>(Enumerable.Range(0, truth.Roads.Count).Where(i => truth.Roads[i].Line.All(SyntheticWorld.Area.Grow(-10).Contains)).OrderBy(_ => random.Next()));
        P2 Aside(double m) => P2.FromBearing(random.NextDouble() * 360) * m;
        void Houses(SyntheticWorld w, string name, string quantity, Cause cause, Func<TownHouse, TownHouse> change)
        {
            for (int k = 0; k < 8; k++) { int i = houses.Dequeue(); w.Houses[i] = change(w.Houses[i]); plants.Add(new Plant(name, quantity, cause, $"building:{i}")); }
        }
        void Roads(SyntheticWorld w, string name, string quantity, Cause cause, Func<TownRoad, TownRoad> change)
        {
            for (int k = 0; k < 4; k++) { int i = roads.Dequeue(); w.Roads[i] = change(w.Roads[i]); plants.Add(new Plant(name, quantity, cause, $"road:{i}/")); }
        }
        static TownRoad Bowed(TownRoad r, double by) => r with { Line = [.. r.Line.Select((p, i) => i is 0 or 8 ? p : p + (r.Line[8] - r.Line[0]).Unit.Right * by)] };

        var source = truth.Copy();
        Houses(source, "moved 4 m in source", "position", Cause.Data, h => h with { Centre = h.Centre + Aside(4) });
        Houses(source, "rotated 20 in source", "rotation", Cause.Data, h => h with { Bearing = h.Bearing + 20 });
        Houses(source, "length +5 m in source", "size", Cause.Data, h => h with { Length = h.Length + 5 });
        Roads(source, "road 2.2 m aside in source", "offset", Cause.Data, r => Bowed(r, 2.2));
        var package = source.Copy();
        Houses(package, "height +1.5 m", "height", Cause.Processing, h => h with { Height = h.Height + 1.5, Eave = h.Eave + 1.5 });
        Houses(package, "moved 2 m", "position", Cause.Processing, h => h with { Centre = h.Centre + Aside(2) });
        Houses(package, "rotated 20", "rotation", Cause.Processing, h => h with { Bearing = h.Bearing + 20 });
        Roads(package, "road 2.2 m aside", "offset", Cause.Processing, r => Bowed(r, 2.2));
        Roads(package, "road 1.2 m narrower", "width", Cause.Processing, r => r with { Width = r.Width - 1.2 });
        var drawing = package.Copy();
        Houses(drawing, "drawn 1.2 m too high", "height", Cause.Drawing, h => h with { Height = h.Height + 1.2, Eave = h.Eave + 1.2 });
        Houses(drawing, "drawn rotated 25", "rotation", Cause.Drawing, h => h with { Bearing = h.Bearing + 25 });
        Roads(drawing, "drawn 1 m too wide", "width", Cause.Drawing, r => r with { Width = r.Width + 1 });

        var context = new CheckContext(package.Package(), new LayerSet { Layers = [source.RoadLayer("map_roads", used: true), source.HouseLayer("map_houses", used: new[] { "presence", "position", "size", "rotation" }), ground, surface] },
            [new LayerSet { Layers = [truth.HouseLayer("outlines", accuracy: 1, family: "aerial"), truth.SurfaceLayer("paved", random)] }], new CheckOptions { Seed = seed, Area = SyntheticWorld.Area }) { Tops = SyntheticWorld.Draw(drawing.Package()) };
        Registration.Estimate(context);
        var findings = new IWorldCheck[] { new RoadCheck(), new BuildingCheck() }.SelectMany(k => k.Run(context)).SelectMany(Judge.Findings).ToArray();
        return [.. plants.Select(p =>
        {
            var here = findings.Where(f => f.Quantity == p.Quantity && (f.Subject == p.Subject || p.Subject.EndsWith('/') && f.Subject.StartsWith(p.Subject, StringComparison.Ordinal))).ToArray();
            return (p.Name, here.Length > 0, here.Any(f => f.Cause == p.Cause));
        })];
    }

    [TestCase("height +1.5 m", 0.95, 0.95)]
    [TestCase("moved 2 m", 0.95, 0.95)]
    [TestCase("moved 4 m in source", 0.95, 0.95)]
    [TestCase("rotated 20", 0.95, 0.95)]
    [TestCase("rotated 20 in source", 0.95, 0.95)]
    [TestCase("length +5 m in source", 0.95, 0.65)]
    [TestCase("drawn 1.2 m too high", 0.95, 0.95)]
    [TestCase("drawn rotated 25", 0.95, 0.95)]
    [TestCase("road 2.2 m aside in source", 0.95, 0.95)]
    [TestCase("road 2.2 m aside", 0.95, 0.95)]
    [TestCase("road 1.2 m narrower", 0.95, 0.95)]
    [TestCase("drawn 1 m too wide", 0.95, 0.95)]
    public void AreFoundWithTheRightCause(string name, double found, double right)
    {
        var r = Results.Value[name];
        Assert.Multiple(() => { Assert.That((double)r.Found / r.Planted, Is.GreaterThanOrEqualTo(found), "found"); Assert.That((double)r.Right / r.Planted, Is.GreaterThanOrEqualTo(right), "right cause"); });
    }
}
