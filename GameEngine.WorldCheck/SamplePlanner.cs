namespace GameEngine.WorldCheck;

public static class SamplePlanner
{
    public const double Tile = 128;

    // Random tiles per kind of road and surroundings, with their weights, plus the important junctions. The same seed gives the same plan.
    public static RequestFile Plan(CheckContext c, int tiles, int pixels = 800)
    {
        var random = new Random(c.Options.Seed);
        var strata = c.Net.Roads.Where(r => r.Driven).SelectMany(r => Lines.Stations(r.Line, 40).Select(s => (s.Point, Stratum: $"{r.Class}/{c.Zone(s.Point)}"))).Where(s => c.Area.Contains(s.Point))
            .GroupBy(s => s.Stratum).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, Points: g.Select(p => p.Point).ToArray())).ToArray();
        double total = strata.Sum(s => Math.Sqrt(s.Points.Length));
        var chosen = new List<(P2 At, string Stratum, double Weight)>();
        int forJunctions = tiles / 4;
        foreach (var (stratum, points) in strata)
        {
            int wanted = Math.Clamp((int)Math.Round((tiles - forJunctions) * Math.Sqrt(points.Length) / total), 1, points.Length);
            foreach (var p in points.OrderBy(_ => random.Next()).Take(wanted)) chosen.Add((p, stratum, (double)points.Length / wanted));
        }
        foreach (var j in c.Net.Junctions.Where(j => c.Area.Contains(j.Point)).Select(j => (j.Point, Rank: j.Roads.Sum(r => RoadNet.Traffic(c.Net.Roads[r].Class)))).OrderByDescending(j => j.Rank))
        {
            if (forJunctions == 0) break;
            if (chosen.Any(t => (t.At - j.Point).Length < Tile / 3)) continue;
            chosen.Add((j.Point, "major junction", 1));
            forJunctions--;
        }
        // Named areas are looked at in every run, whole, so that progress there does not depend on the draw. They stand only for themselves.
        foreach (var area in c.Options.NamedAreas)
        {
            var points = c.Net.Roads.Where(r => r.Driven).SelectMany(r => Lines.Stations(r.Line, 10)).Select(s => s.Point).Where(area.Bounds.Contains);
            chosen.AddRange(points.GroupBy(p => ((int)Math.Floor(p.X / 96), (int)Math.Floor(p.Y / 96))).OrderBy(g => g.Key).Select(g => (new P2((g.Key.Item1 + 0.5) * 96, (g.Key.Item2 + 0.5) * 96), area.Name, 1.0)));
        }
        var requests = new List<CaptureRequest>();
        foreach (var ((at, stratum, weight), i) in chosen.Select((t, i) => (t, i)))
            foreach (bool bare in new[] { true, false })
                requests.Add(new CaptureRequest
                {
                    Id = $"t{i:0000}{(bare ? "" : "v")}", Center = [Math.Round(at.X, 2), Math.Round(at.Y, 2)], SizeM = Tile, Pixels = pixels, Stratum = stratum, Weight = Math.Round(weight, 3),
                    Hide = bare ? [Classes.Tree, Classes.Other] : [Classes.Other]
                });
        requests.AddRange(Checks.StreetCheck.Requests(c));
        return new RequestFile { Requests = [.. requests] };
    }
}
