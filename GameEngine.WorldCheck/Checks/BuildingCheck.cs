using GameEngine.WorldCheck.Measuring;

namespace GameEngine.WorldCheck.Checks;

public sealed class BuildingCheck : IWorldCheck
{
    public string Theme => "buildings";

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        var package = c.Package.First("buildings");
        if (package is null) return [];
        var maps = c.Others("buildings").Where(l => l.Features.Count > 0).ToArray();
        var surfaces = c.Others("surface_height").Where(l => l.Raster?.Spacing <= 1.5).ToArray();
        var known = package.Features.Where(f => f.Polygon is not null && c.Area.Contains(f.Centre)).ToArray();
        var partial = Partial(c, package, known, maps, surfaces);
        var results = known.AsParallel().AsOrdered().SelectMany(f => Measure(c, package, f, maps, surfaces, partial)).ToList();
        results.AddRange(Missing(c, package, maps, surfaces, partial));
        results.AddRange(Invented(c, package));
        return results;
    }

    // How many buildings that a height picture shows standing does a map know? If it misses many, a gap in it proves nothing.
    private static HashSet<Layer> Partial(CheckContext c, Layer package, Feature[] known, Layer[] maps, Layer[] surfaces)
    {
        var partial = new HashSet<Layer>();
        foreach (var layer in maps.Where(l => l.Complete() || l.Info.CompleteAboveM2 > 0).Where(l => !(c.IsSource(l) && l.Built("presence"))))
        {
            var random = new Random(c.Options.Seed);
            var shift = c.Shift(layer);
            var standing = known.Where(f => layer.Complete(f.Polygon!.Area) && layer.Covers(f.Centre + shift)).OrderBy(_ => random.Next()).Take(800)
                .Where(f => surfaces.Any(s => s.Covers(f.Centre) && Statistics.Median(Inside(f.Polygon!, 0.8).Select(p => s.Raster!.Sample(p) - c.Ground(f.Centre))) > 2)).ToArray();
            if (standing.Length < 30) continue;
            double share = standing.AsParallel().Count(f => Match(package, f, layer, shift).Item2.Length > 0) / (double)standing.Length;
            if (share >= 0.97) continue;
            partial.Add(layer);
            c.Notes.Add(FormattableString.Invariant($"{layer.Id} knows only {share:0%} of {standing.Length} sampled buildings that the height data shows standing, so a building missing from it is not counted against the game."));
        }
        return partial;
    }

    private static Subject SubjectOf(CheckContext c, Feature f, string kind, string id, double height) => c.Place(new Subject
    {
        Theme = "buildings", Kind = kind, Id = id, Name = f.Text("name"), Position = f.Centre, Extent = Math.Sqrt(Math.Sqrt(f.Polygon!.Area) * Math.Max(2, height))
    }, tall: height > 12);

    private static IEnumerable<Measurement> Measure(CheckContext c, Layer package, Feature f, Layer[] maps, Layer[] surfaces, HashSet<Layer> partial)
    {
        var shape = f.Polygon!;
        double side = Math.Sqrt(shape.Area), height = f.Number("height", 5);
        var model = BuildingModel.From(f, c.Ground);
        string family = f.Text("from");
        var subject = SubjectOf(c, f, f.Text("kind", "building"), $"building:{f.Index}", height);
        Measurement New(string quantity, double tolerance, string unit = "m", double visible = 1, double period = 0) => new() { Subject = subject, Quantity = quantity, Tolerance = tolerance, Unit = unit, VisiblePerUnit = visible, Period = period };

        var presence = New("presence", 0.5, "").Add(c.FromPackage("buildings", 1));
        var position = New("position", 1.5).Add(c.FromPackage("buildings", 0));
        var rotation = New("rotation", 10, "degrees", side * Math.PI / 360, 90).Add(c.FromPackage("buildings", 0));
        var size = New("size", Math.Max(10, 0.16 * shape.Area), "m2", 1 / side).Add(c.FromPackage("buildings", shape.Area));
        var tall = New("height", Math.Max(0.9, 0.15 * height)).Add(c.FromPackage("buildings", height));
        var rise = New("roof_rise", 0.45, visible: 1.5).Add(c.FromPackage("buildings", model.Roof == "flat" ? 0 : height - model.Eave));
        var roof = New("roof", 0.5, "", 0.25).Add(c.FromPackage("buildings", 0, 0.05, text: Word(model.Roof)));
        var form = New("roof_shape", 1.2, visible: 1.5);
        var ridge = New("ridge", 15, "degrees", side * Math.PI / 720, 180);
        if (model.Roof is "gable" or "shed") ridge.Add(c.FromPackage("buildings", model.Ridge));
        if (model.Roof == "unknown") { rise.Readings.Clear(); roof.Readings.Clear(); }
        var kind = New("class", 0.5, "", 0.2).Add(c.FromPackage("buildings", 0, f.Estimated("class") ? 0.1 : 0.02, text: Group(f.Text("kind"))));

        Reading Tag(Reading r, Layer l) => family.Length > 0 && family == l.Family ? r with { Independent = false, Stage = c.IsSource(l) ? Stage.Source : r.Stage } : r;
        foreach (var layer in maps)
        {
            var shift = c.Shift(layer);
            if (!layer.Covers(f.Centre + shift)) continue;
            var (kindOfMatch, twins) = Match(package, f, layer, shift);
            if (!partial.Contains(layer) && (twins.Length > 0 || layer.Complete(shape.Area))) presence.Add(Tag(c.Read(layer, "presence", twins.Length > 0 ? 1 : 0, 0.2), layer));
            if (twins.Length == 0) continue;
            if (Group(twins[0].Text("kind")) is { Length: > 0 } other) kind.Add(Tag(c.Read(layer, "class", 0, 0.1, text: other, feature: twins[0]), layer));
            if (kindOfMatch == Pairing.Several) continue;
            var twin = twins[0].Polygon!;
            if (Math.Abs(Math.Log(twin.Area / shape.Area)) > 1.2) continue;
            var fit = Alignment.Match(shape, twin);
            // Where two outlines disagree, the height picture says which one sits on the building.
            var judge = surfaces.FirstOrDefault(s => s.Covers(f.Centre));
            double doubt = judge is not null && !c.IsSource(layer) && Support(judge, shape) > Support(judge, twin.Transform(p => p - shift)) + 0.02 ? 3 : 1;
            // A copy can be compared exactly with what it was copied from, however inexact both are against the real place.
            bool copied = c.IsSource(layer) && layer.Built("position");
            double exact = copied ? 0.2 : layer.Accuracy, sigma = Math.Sqrt(exact * exact + fit.Residual * fit.Residual) * doubt;
            position.Add(Tag(c.Read(layer, "position", fit.Shift.X - shift.X, sigma, fit.Shift.Y - shift.Y, feature: twins[0]) with { Removed = shift }, layer));
            var (a, b) = (shape.MinimumRect(), twin.MinimumRect());
            if (a.Length > 1.15 * a.Width && b.Length > 1.15 * b.Width || shape.Rings[0].Length == 4) rotation.Add(Tag(c.Read(layer, "rotation", fit.Rotation, Math.Max(1.5, Math.Atan2(sigma, side) * 60), feature: twins[0]), layer));
            size.Add(Tag(c.Read(layer, "size", twin.Area, 4 * side * Math.Min(exact, 1) * 0.35 * doubt * doubt, feature: twins[0]), layer));
            if (double.IsFinite(twins[0].Number("height")) && !twins[0].Estimated("height")) tall.Add(Tag(c.Read(layer, "height", twins[0].Number("height"), layer.Info.HeightAccuracyM, feature: twins[0]), layer));
        }

        foreach (var layer in surfaces)
        {
            if (!layer.Covers(f.Centre)) continue;
            double floor = Floor(c, shape, model.Base);
            double Above(P2 p) => layer.Raster!.Sample(p) - floor;
            var inner = Inside(shape, 0.8).Select(p => Above(p + c.RasterShift.GetValueOrDefault(layer.Id))).Where(double.IsFinite).ToArray();
            if (inner.Length < 4) continue;
            double middle = Statistics.Median(inner);
            presence.Add(c.Read(layer, "presence", middle > 1.5 ? 1 : 0, Math.Abs(middle - 1.5) < 0.4 ? 0.6 : 0.2));
            if (middle < 1.5) continue;
            var slid = shape.Area > 25 ? Alignment.Slide(shape, Above, middle) : null;
            // From here on the building is looked at where the picture has it, or a small sideways error would read as a wrong roof.
            var aside = slid?.Shift ?? c.RasterShift.GetValueOrDefault(layer.Id);
            double There(P2 p) => Above(p + aside);
            if (slid is { } slide) position.Add(c.Read(layer, "position", slide.Shift.X, Math.Sqrt(slide.Sigma * slide.Sigma + layer.Accuracy * layer.Accuracy), slide.Shift.Y));
            if (shape.Area >= 250 && form.Readings.Count == 0)
            {
                AddForm(c.FromPackage("buildings", 0), model.RoofAt, p => layer.Raster!.Sample(p + aside));
                form.Add(c.Read(layer, "roof", 0, 0.1));
            }
            AddRoof(Roofs.Fit(shape, There, layer.Raster!.Spacing), 0, (q, x, s, text) => c.Read(layer, q, x, Math.Max(s, 0.1), text: text));
        }

        foreach (var frame in c.Tops.Where(t => t.Bounds.Contains(new P2(shape.Bounds.X0, shape.Bounds.Y0)) && t.Bounds.Contains(new P2(shape.Bounds.X1, shape.Bounds.Y1))).OrderByDescending(t => t.TreesHidden).Take(1))
            Capture(frame);

        foreach (var m in new[] { presence, position, rotation, size, tall, rise, roof, ridge, kind, form }) if (m.Readings.Count > 1 && m.Of(Stage.Package) is not null) yield return m;

        // One simple roof cannot stand for a building with parts of different heights, so large ones are compared point by point.
        void AddForm(Reading like, Func<P2, double> roofAt, Func<P2, double> real)
        {
            var off = Inside(shape, 1.2).Select(p => Math.Abs(roofAt(p) - real(p))).Where(double.IsFinite).ToArray();
            if (off.Length >= 20) form.Add(like with { X = Statistics.Quantile(off, 0.75), Sigma = 0.25, Text = null, Y = 0 });
        }

        void AddRoof(RoofShape? fit, double floor, Func<string, double, double, string?, Reading> read)
        {
            if (fit is null) return;
            // Where no roof shape fits, a tree usually hangs over the building, and the height is the tree's.
            tall.Add(read("height", fit.Top - floor, fit.Shape == "unclear" && shape.Area < 250 ? 3 : Math.Max(0.15, fit.Sigma), null));
            if (fit.Shape == "unclear") return;
            // Samples a metre wide round off ridges and eaves, more so on steep roofs.
            rise.Add(read("roof_rise", fit.Rise, fit.Sigma + 0.1 + 0.15 * fit.Rise, null));
            roof.Add(read("roof", 0, Math.Clamp(0.65 - Math.Abs(fit.Gain - 0.45), 0.05, 0.5), Word(fit.Shape)));
            if (fit.Shape == "gable") ridge.Add(read("ridge", fit.Ridge, 4, null));
        }

        void Capture(CaptureFrame frame)
        {
            foreach (var m in new[] { presence, position, rotation, size, tall, rise, roof, ridge, form }) m.SampleWeight = frame.Weight;
            uint id = Classes.ObjectId(Classes.Building, f.Index);
            var box = shape.Bounds.Grow(8);
            var drawn = Mask.Over(box, Math.Max(frame.Step, 0.2));
            for (int i = 0; i < drawn.Cells.Length; i++)
                if (frame.Pixel(drawn.At(i % drawn.Width, i / drawn.Width)) is >= 0 and var k)
                    drawn.Cells[i] = frame.HasObjects ? frame.ObjectAt(k) == id : frame.Class[k] == Classes.Building && Owner(package, frame.At(k)) is var o && (o == f.Index || o < 0 && shape.NearestEdge(frame.At(k)).Distance < 3);
            double area = drawn.Area;
            presence.Add(new Reading(Stage.Capture, "capture", area > 0.2 * shape.Area ? 1 : 0, 0.1));
            if (area <= 0.2 * shape.Area) return;
            double overhang = Math.Min(shape.SampleEdge(0.5).Count * 0.5 * 0.6, Math.Max(0, area - shape.Area));
            size.Add(new Reading(Stage.Capture, "capture", area - overhang, side * frame.Step + 1));
            double Inside01(P2 p) => frame.Pixel(p) is >= 0 and var k && (frame.HasObjects ? frame.ObjectAt(k) == id : frame.Class[k] == Classes.Building) ? 1 : 0;
            P2 aside = default;
            if (Alignment.Slide(shape, Inside01, 1) is { } slide)
            {
                position.Add(new Reading(Stage.Capture, "capture", slide.Shift.X, 0.2, slide.Shift.Y));
                if (slide.Shift.Length > 0.3) aside = slide.Shift;
            }
            if (Turned(drawn, shape) is { } turn) rotation.Add(new Reading(Stage.Capture, "capture", turn, 1.5));
            if (frame.HasHeights && form.Readings.Count > 0 && surfaces.FirstOrDefault(l => l.Covers(f.Centre)) is { } seen) AddForm(new Reading(Stage.Capture, "capture", 0, 0), p => frame.HeightAt(p + aside), p => seen.Raster!.Sample(p + c.RasterShift.GetValueOrDefault(seen.Id)));
            if (frame.HasHeights)
                AddRoof(Roofs.Fit(shape, p => Inside01(p + aside) > 0 ? frame.HeightAt(p + aside) : double.NaN, frame.Step), model.Base, (_, x, s, text) => new Reading(Stage.Capture, "capture", x, s, 0, text));
        }
    }

    // How much higher the ground is covered inside an outline than just outside it.
    private static double Support(Layer surface, Polygon shape)
    {
        double low = Statistics.Quantile(shape.SampleEdge(1.5).Select(p => surface.Raster!.Sample(p + (p - shape.Centroid).Unit * 2.5)), 0.2), high = Statistics.Median(Inside(shape, 0.8).Select(surface.Raster!.Sample));
        double Share(IEnumerable<P2> points) => points.Select(p => Math.Clamp((surface.Raster!.Sample(p) - low) / Math.Max(1, high - low), 0, 1)).DefaultIfEmpty(0).Average();
        var edge = shape.SampleEdge(1);
        return Share(Inside(shape, 0.2)) + Share(edge.Select(p => p - (p - shape.Centroid).Unit * 0.7)) - 2 * Share(edge.Select(p => p + (p - shape.Centroid).Unit * 1));
    }

    // How far the drawn outline is turned against the stored one, from the smallest box around each.
    private static double? Turned(Mask drawn, Polygon shape)
    {
        var cells = Enumerable.Range(0, drawn.Cells.Length).Where(i => drawn.Cells[i]).Select(i => drawn.At(i % drawn.Width, i / drawn.Width)).ToArray();
        if (cells.Length < 60) return null;
        var (seen, stored) = (new Polygon([cells]).MinimumRect(), shape.MinimumRect());
        if (seen.Length * seen.Width > 1.35 * cells.Length * drawn.Step * drawn.Step || stored.Length * stored.Width > 1.25 * shape.Area) return null;
        double turn = seen.Axis.Bearing - stored.Axis.Bearing;
        return turn - 90 * Math.Round(turn / 90);
    }

    private static string Word(string roof) => roof switch { "flat" => "flat", "shed" => "one slope", _ => "ridged" };

    private enum Pairing { None, Single, Several }

    // One map often draws as two buildings what another draws as one; then only the presence can be compared.
    private static (Pairing, Feature[]) Match(Layer package, Feature f, Layer layer, P2 shift)
    {
        var shape = f.Polygon!;
        var moved = shift.Length > 0 ? shape.Transform(p => p + shift) : shape;
        var near = layer.Index.Query(moved.Bounds.Grow(12)).Select(i => layer.Features[i]).Where(o => o.Polygon is not null).ToArray();
        var over = near.Select(o => (O: o, Share: Mask.Overlap(moved, o.Polygon!) / Math.Min(moved.Area, o.Polygon!.Area))).Where(o => o.Share > 0.25).OrderByDescending(o => o.Share).ToArray();
        if (over.Length > 0)
        {
            var other = over[0].O.Polygon!;
            int sharing = package.Index.Query(other.Bounds).Select(i => package.Features[i]).Count(p => p.Polygon is not null && Mask.Overlap(p.Polygon.Transform(q => q + shift), other) > 0.25 * Math.Min(p.Polygon.Area, other.Area));
            return (over.Length == 1 && sharing <= 1 ? Pairing.Single : Pairing.Several, [.. over.Select(o => o.O)]);
        }
        var lonely = near.Where(o => (o.Centre - moved.Centroid).Length < 12 && Math.Abs(Math.Log(o.Polygon!.Area / moved.Area)) < 0.4 && !package.Index.Query(o.Polygon.Bounds).Any(i => package.Features[i].Polygon is { } p && Mask.Overlap(p.Transform(q => q + shift), o.Polygon) > 0.2 * o.Polygon.Area)).ToArray();
        return lonely.Length == 1 ? (Pairing.Single, lonely) : (Pairing.None, []);
    }

    private static int Owner(Layer package, P2 p)
    {
        foreach (int i in package.Index.Query(Box.Around(p, 0.01))) if (package.Features[i].Polygon?.Contains(p) == true) return package.Features[i].Index;
        return -1;
    }

    private static double Floor(CheckContext c, Polygon shape, double fallback)
    {
        var ground = c.Others("terrain").FirstOrDefault(l => l.Raster?.Spacing <= 2 && l.Covers(shape.Centroid));
        if (ground is null) return fallback;
        var around = shape.SampleEdge(1.5).Select(p => p + (p - shape.Centroid).Unit * 1.5).Select(ground.Raster!.Sample).Where(double.IsFinite).ToArray();
        return around.Length < 3 ? fallback : Statistics.Quantile(around, 0.2);
    }

    private static List<P2> Inside(Polygon shape, double inset)
    {
        double step = Math.Max(0.8, Math.Sqrt(shape.Area / 200));
        var points = new List<P2>();
        for (double y = shape.Bounds.Y0 + step / 2; y < shape.Bounds.Y1; y += step)
            for (double x = shape.Bounds.X0 + step / 2; x < shape.Bounds.X1; x += step)
                if (new P2(x, y) is var p && shape.Contains(p) && shape.NearestEdge(p).Distance >= inset) points.Add(p);
        return points;
    }

    private static string Group(string kind) => kind switch
    {
        "" => "",
        "house" or "detached" or "bungalow" or "residential" or "semidetached_house" or "cabin" or "mobile_home" or "static_caravan" => "home",
        "garage" or "garages" or "shed" or "carport" or "boathouse" => "outbuilding",
        "apartments" or "dormitory" or "terrace" => "apartments",
        _ => "other"
    };

    private static List<Measurement> Missing(CheckContext c, Layer package, Layer[] maps, Layer[] surfaces, HashSet<Layer> partial)
    {
        var results = new List<(Polygon Shape, Measurement M)>();
        void Report(Layer layer, Polygon shape, double height, Reading reading, Feature f)
        {
            if (results.FirstOrDefault(r => r.M.Of(Stage.Package)!.X == 0 && (r.Shape.Centroid - shape.Centroid).Length < 6) is { M: not null } same) { same.M.Add(reading); return; }
            var kind = shape.Area < 32 ? "shed" : shape.Area < 330 ? "house or garage" : "large building";
            var subject = SubjectOf(c, f, kind, $"{layer.Id}:{f.Index}", height);
            results.Add((shape, new Measurement { Subject = subject, Quantity = "presence", Unit = "", Tolerance = 0.5 }.Add(c.FromPackage("buildings", 0)).Add(reading)));
        }
        foreach (var layer in maps)
        {
            var shift = c.Shift(layer);
            var lost = layer.Features.Where(f => f.Polygon is { Area: > 10 } && c.Area.Contains(f.Centre - shift)).AsParallel().AsOrdered().Select(f => (F: f, Shape: f.Polygon!.Transform(p => p - shift)))
                .Where(o => !package.Index.Query(o.Shape.Bounds.Grow(3)).Any(i => package.Features[i].Polygon is { } p && (Mask.Overlap(p, o.Shape) > 0.1 * Math.Min(p.Area, o.Shape.Area) || (p.Centroid - o.Shape.Centroid).Length < 6))).ToArray();
            // A map with gaps is judged from its own side: how many of its buildings does the game have?
            if (partial.Contains(layer))
            {
                var missing = lost.Select(l => l.F).ToHashSet();
                results.AddRange(layer.Features.Where(f => f.Polygon is { Area: > 10 } && c.Area.Contains(f.Centre - shift) && !missing.Contains(f)).Select(f => (f.Polygon!, new Measurement { Subject = SubjectOf(c, f, "building", $"{layer.Id}:{f.Index}", 4), Quantity = "presence", Unit = "", Tolerance = 0.5 }
                    .Add(c.FromPackage("buildings", 1)).Add(c.Read(layer, "presence", 1, 0.2, feature: f)))));
            }
            foreach (var (f, shape) in lost)
            {
                if (OnRoad(c, shape.Centroid)) continue;
                var moved = new Feature { Index = f.Index, Polygon = shape, Properties = f.Properties };
                Report(layer, shape, f.Number("height", 4), c.Read(layer, "presence", 1, 0.2, feature: f), moved);
                foreach (var s in surfaces.Where(s => s.Covers(shape.Centroid)))
                {
                    double floor = Floor(c, shape, c.Ground(shape.Centroid));
                    double middle = Statistics.Median(Inside(shape, 0.8).Select(p => s.Raster!.Sample(p) - floor));
                    if (middle < 1.5) results[^1].M.Add(c.Read(s, "presence", 0, 0.3));
                    else if (Roofs.Fit(shape, s.Raster!.Sample, s.Raster!.Spacing) is { Residual: < 0.2 }) results[^1].M.Add(c.Read(s, "presence", 1, 0.3));
                    else results[^1].M.Add(c.Read(s, "presence", 0, 0.4));
                }
            }
        }
        // The source maps that do not have it either show that nothing was lost on the way into the package.
        foreach (var (shape, m) in results.Where(r => r.M.Of(Stage.Package)!.X == 0).ToArray()) Absent(shape, m);
        void Absent(Polygon shape, Measurement m)
        {
            foreach (var layer in maps.Where(l => c.IsSource(l) && l.Built("presence") && l.Complete(shape.Area) && l.Covers(shape.Centroid) && m.Readings.All(r => r.Layer != l.Id)))
                if (!layer.Index.Query(shape.Bounds).Any(i => layer.Features[i].Polygon is { } p && Mask.Overlap(p.Transform(q => q - c.Shift(layer)), shape) > 0.1 * shape.Area)) m.Add(c.Read(layer, "presence", 0, 0.2));
        }
        foreach (var layer in surfaces)
            foreach (var (shape, height, i) in Standing(c, layer, package).Select((s, i) => (s.Shape, s.Height, i)))
                {
                int before = results.Count;
                Report(layer, shape, height, c.Read(layer, "presence", 1, 0.3), new Feature { Index = i, Polygon = shape });
                if (results.Count > before) Absent(shape, results[^1].M);
            }
        return [.. results.Select(r => r.M)];
    }

    // Survey aircraft catch lorries and buses too.
    private static bool OnRoad(CheckContext c, P2 p) => c.Net.Nearest(p, 20, r => r.Driven) is { } lane && lane.Distance < lane.Road.Width / 2 + 2;

    // Smooth, box-shaped things that stand near a road where the package has no building.
    private static List<(Polygon Shape, double Height)> Standing(CheckContext c, Layer surface, Layer package)
    {
        var ground = c.Others("terrain").FirstOrDefault(l => l.Raster?.Spacing <= 2);
        if (ground is null) return [];
        const double Tile = 128, Edge = 24;
        var tiles = c.Net.Roads.Where(r => r.Driven).SelectMany(r => Lines.Stations(r.Line, 40)).Where(s => c.Area.Contains(s.Point))
            .SelectMany(s => new[] { new P2(-60, -60), new P2(60, -60), new P2(-60, 60), new P2(60, 60) }.Select(o => ((int)Math.Floor((s.Point.X + o.X) / Tile), (int)Math.Floor((s.Point.Y + o.Y) / Tile)))).Distinct().Order().ToArray();
        return [.. tiles.AsParallel().AsOrdered().SelectMany(t =>
        {
            var core = new Box(t.Item1 * Tile, t.Item2 * Tile, (t.Item1 + 1) * Tile, (t.Item2 + 1) * Tile);
            var mask = Mask.Over(core.Grow(Edge), 1);
            int w = mask.Width, h = mask.Height;
            var z = new double[w * h];
            for (int i = 0; i < z.Length; i++) { var p = mask.At(i % w, i / w); z[i] = surface.Raster!.Sample(p) - ground.Raster!.Sample(p); }
            for (int r = 1; r < h - 1; r++)
                for (int col = 1; col < w - 1; col++)
                {
                    int i = r * w + col;
                    if (!(z[i] > 2.2) || z[i] > 25) continue;
                    double bend = Math.Max(Math.Abs(z[i - 1] + z[i + 1] - 2 * z[i]), Math.Abs(z[i - w] + z[i + w] - 2 * z[i]));
                    mask.Cells[i] = bend < 0.35;
                }
            var known = mask.Like();
            foreach (int i in package.Index.Query(core.Grow(Edge))) if (package.Features[i].Polygon is { } p) known.Fill(p);
            known = known.Dilate(3);
            var solid = mask.Erode(1).Dilate(1);
            for (int i = 0; i < solid.Cells.Length; i++) solid.Cells[i] &= !known.Cells[i];
            var found = new List<(Polygon, double)>();
            foreach (var blob in solid.Blobs().Where(b => b.Count is >= 30 and < 8000))
            {
                var points = blob.Select(i => solid.At(i % w, i / w)).ToArray();
                var rect = new Polygon([points]).MinimumRect();
                double filled = blob.Count / ((rect.Length + 1) * (rect.Width + 1)), rough = Statistics.Median(blob.Select(i => Math.Abs(z[i - 1] + z[i + 1] + z[i - w] + z[i + w] - 4 * z[i])));
                if (filled < 0.72 || rect.Width < 4 || rough > 0.12 || !core.Contains(rect.Centre)) continue;
                P2 u = rect.Axis * (rect.Length / 2 + 0.5), v = rect.Axis.Right * (rect.Width / 2 + 0.5);
                if (OnRoad(c, rect.Centre)) continue;
                var shape = new Polygon([[rect.Centre - u - v, rect.Centre + u - v, rect.Centre + u + v, rect.Centre - u + v]]);
                double Above(P2 p) => surface.Raster!.Sample(p) - ground.Raster!.Sample(p);
                // A crown can be as smooth as a roof, but it has neither flat faces nor walls that drop to the ground.
                if (Roofs.Fit(shape, Above, 1) is not { Residual: < 0.12 }) continue;
                var outside = shape.SampleEdge(1).Select(p => p + (p - shape.Centroid).Unit * 1.8).Select(Above).ToArray();
                if (outside.Count(o => o < 1) < 0.75 * outside.Length) continue;
                found.Add((shape, Statistics.Median(blob.Select(i => z[i]))));
            }
            return found;
        })];
    }

    private static IEnumerable<Measurement> Invented(CheckContext c, Layer package)
    {
        foreach (var frame in c.Tops)
        {
            var mask = Mask.Over(frame.Bounds, Math.Max(frame.Step, 0.5));
            for (int i = 0; i < mask.Cells.Length; i++)
                if (frame.Pixel(mask.At(i % mask.Width, i / mask.Width)) is >= 0 and var k) mask.Cells[i] = frame.Class[k] == Classes.Building;
            foreach (int i in package.Index.Query(frame.Bounds))
                if (package.Features[i].Polygon is { } p)
                {
                    var known = mask.Like().Fill(p).Dilate((int)(2 / mask.Step));
                    for (int k = 0; k < known.Cells.Length; k++) mask.Cells[k] &= !known.Cells[k];
                }
            foreach (var blob in mask.Blobs().Where(b => b.Count * mask.Step * mask.Step > 12))
            {
                var at = blob.Select(i => mask.At(i % mask.Width, i / mask.Width)).Aggregate((a, b) => a + b) * (1.0 / blob.Count);
                if (!frame.Bounds.Grow(-5).Contains(at)) continue;
                var subject = c.Place(new Subject { Theme = "buildings", Kind = "building", Id = FormattableString.Invariant($"drawn:{at.X:0},{at.Y:0}"), Position = at, Extent = Math.Sqrt(blob.Count) * mask.Step });
                yield return new Measurement { Subject = subject, Quantity = "presence", Unit = "", Tolerance = 0.5 }.Add(c.FromPackage("buildings", 0)).Add(new Reading(Stage.Capture, "capture", 1, 0.1));
            }
        }
    }
}
