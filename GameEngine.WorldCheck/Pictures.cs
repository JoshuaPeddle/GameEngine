using System.Globalization;
using SkiaSharp;

namespace GameEngine.WorldCheck;

// Side by side pictures of one place: the evidence, the package and what the game draws, all with the same outlines on top.
public sealed class Pictures(CheckContext c)
{
    private const int Side = 420;
    private static readonly SKColor PackageLine = new(0, 214, 255), EvidenceLine = new(255, 145, 0);
    private readonly ModelRenderer _model = new(c.Package);
    private static readonly SKTypeface Face = SKTypeface.FromFamilyName("Helvetica") ?? SKTypeface.Default;

    public static SKColor ColourOf(byte cls) => cls switch
    {
        Classes.Ground => new(196, 208, 176), Classes.Road => new(98, 98, 104), Classes.Paint => SKColors.White, Classes.Kerb => new(176, 176, 176), Classes.Parking => new(140, 140, 150), Classes.Building => new(176, 92, 74),
        Classes.Tree => new(74, 124, 70), Classes.Water => new(92, 142, 196), Classes.Pole => new(240, 220, 60), Classes.Sign => new(230, 60, 160), Classes.Barrier => new(150, 110, 60), Classes.Airfield => new(120, 116, 110), Classes.Other => new(210, 120, 220), _ => SKColors.Black
    };

    public void Save(Finding f, string path)
    {
        var at = new P2(f.X, f.Y);
        double span = f.Theme switch { "buildings" => 50, "roads" or "junctions" => 70, _ => 60 };
        var evidence = c.Others("image").Concat(c.Others("intensity")).Concat(c.Others("surface_height")).Concat(c.Others("terrain")).Where(l => l.Raster?.Spacing <= 2 && l.Covers(at)).ToArray();
        var best = evidence.FirstOrDefault(l => l.Id == f.Evidence) ?? evidence.FirstOrDefault();
        var panels = new List<(string Title, Action<SKCanvas> Draw)>();
        if (best is not null) panels.Add(($"Evidence: {best.Id} ({best.Info.Date})", canvas => { DrawRaster(canvas, best, at, span); Outlines(canvas, at, span); }));
        panels.Add(("What the package says", canvas => { DrawModel(canvas, at, span); Outlines(canvas, at, span); }));
        var frame = c.Tops.Where(t => t.ColourPath is not null && t.Bounds.Grow(-span / 3).Contains(at)).OrderBy(t => t.TreesHidden == (f.Theme != "trees") ? 0 : 1).ThenBy(t => (t.Centre - at).Length).FirstOrDefault();
        if (frame is not null) panels.Add(("What the game draws", canvas => { DrawColour(canvas, frame, at, span); Outlines(canvas, at, span); }));
        if ((Section(f, at) ?? RoadSection(f, at)) is { } section) panels.Add(section);

        using var surface = SKSurface.Create(new SKImageInfo(panels.Count * (Side + 8) - 8, Side + 26));
        surface.Canvas.Clear(SKColors.White);
        using var font = new SKFont(Face, 14);
        using var ink = new SKPaint { Color = new SKColor(40, 40, 40), IsAntialias = true };
        for (int i = 0; i < panels.Count; i++)
        {
            surface.Canvas.Save();
            surface.Canvas.Translate(i * (Side + 8), 0);
            surface.Canvas.DrawText(panels[i].Title, 2, 16, SKTextAlign.Left, font, ink);
            surface.Canvas.Translate(0, 26);
            surface.Canvas.ClipRect(new SKRect(0, 0, Side, Side));
            panels[i].Draw(surface.Canvas);
            surface.Canvas.Restore();
        }
        using var image = surface.Snapshot();
        using var file = File.Create(path);
        image.Encode(SKEncodedImageFormat.Jpeg, 85).SaveTo(file);
    }

    private static SKPoint On(P2 p, P2 at, double span) => new((float)((p.X - at.X + span / 2) / span * Side), (float)((at.Y + span / 2 - p.Y) / span * Side));
    private static P2 From(int col, int row, P2 at, double span) => new(at.X - span / 2 + (col + 0.5) * span / Side, at.Y + span / 2 - (row + 0.5) * span / Side);

    private static void Blit(SKCanvas canvas, Func<int, int, SKColor> colour)
    {
        var pixels = new SKColor[Side * Side];
        Parallel.For(0, Side, r => { for (int k = 0; k < Side; k++) pixels[r * Side + k] = colour(k, r); });
        using var bitmap = new SKBitmap(new SKImageInfo(Side, Side)) { Pixels = pixels };
        canvas.DrawBitmap(bitmap, 0, 0, SKSamplingOptions.Default);
    }

    private void DrawRaster(SKCanvas canvas, Layer layer, P2 at, double span)
    {
        var raster = layer.Raster!;
        if (raster.Colour) { Blit(canvas, (k, r) => raster.ColourAt(From(k, r, at, span))); return; }
        bool heights = layer.Theme is "surface_height" or "terrain";
        var ground = c.Others("terrain").FirstOrDefault(l => l.Raster?.Spacing <= 2 && l.Covers(at))?.Raster;
        if (!heights)
        {
            var sample = Enumerable.Range(0, 900).Select(i => raster.Sample(From(i % 30 * Side / 30, i / 30 * Side / 30, at, span))).ToArray();
            double low = Statistics.Quantile(sample, 0.02), high = Math.Max(low + 1e-6, Statistics.Quantile(sample, 0.98));
            Blit(canvas, (k, r) => Grey((raster.Sample(From(k, r, at, span)) - low) / (high - low)));
            return;
        }
        Blit(canvas, (k, r) =>
        {
            var p = From(k, r, at, span);
            double dx = (raster.Sample(p + new P2(0.7, 0)) - raster.Sample(p - new P2(0.7, 0))) / 1.4, dy = (raster.Sample(p + new P2(0, 0.7)) - raster.Sample(p - new P2(0, 0.7))) / 1.4;
            if (layer.Theme == "terrain") (dx, dy) = (dx * 8, dy * 8);
            double light = Math.Clamp((0.62 + 0.5 * dx - 0.5 * dy) / Math.Sqrt(1 + dx * dx + dy * dy), 0.15, 1);
            double above = layer.Theme == "surface_height" && ground is not null ? raster.Sample(p) - ground.Sample(p) : 0;
            return double.IsFinite(light) ? Tint(above, light) : SKColors.Black;
        });
    }

    private static SKColor Grey(double v) => double.IsFinite(v) ? new((byte)(255 * Math.Clamp(v, 0, 1)), (byte)(255 * Math.Clamp(v, 0, 1)), (byte)(255 * Math.Clamp(v, 0, 1))) : SKColors.Black;

    private static SKColor Tint(double above, double light)
    {
        double t = Math.Clamp(above / 8, 0, 1);
        (double r, double g, double b) = above < 1 ? (0.86, 0.86, 0.84) : (0.55 + 0.45 * t, 0.72 - 0.42 * t, 0.62 - 0.4 * t);
        return new SKColor((byte)(255 * Math.Min(1, r * light * 1.3)), (byte)(255 * Math.Min(1, g * light * 1.3)), (byte)(255 * Math.Min(1, b * light * 1.3)));
    }

    private void DrawModel(SKCanvas canvas, P2 at, double span)
    {
        var frame = _model.Top("p", at, span, Side);
        Blit(canvas, (k, r) => ColourOf(frame.Class[r * Side + k]));
    }

    private static void DrawColour(SKCanvas canvas, CaptureFrame frame, P2 at, double span)
    {
        using var picture = SKBitmap.Decode(frame.ColourPath);
        if (picture is null) return;
        double scale = picture.Width / frame.Size;
        var from = new SKRect((float)((at.X - span / 2 - frame.Centre.X + frame.Size / 2) * scale), (float)((frame.Centre.Y + frame.Size / 2 - at.Y - span / 2) * scale), 0, 0);
        from.Right = from.Left + (float)(span * scale);
        from.Bottom = from.Top + (float)(span * scale);
        canvas.Clear(SKColors.Gray);
        using var image = SKImage.FromBitmap(picture);
        canvas.DrawImage(image, from, new SKRect(0, 0, Side, Side), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    private void Outlines(SKCanvas canvas, P2 at, double span)
    {
        var box = Box.Around(at, span * 0.75);
        using var pen = new SKPaint { Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f, IsAntialias = true };
        void Shape(Polygon p, P2 shift, SKColor colour)
        {
            pen.Color = colour;
            using var path = new SKPathBuilder();
            foreach (var ring in p.Rings) { path.MoveTo(On(ring[0] - shift, at, span)); foreach (var q in ring.Skip(1)) path.LineTo(On(q - shift, at, span)); path.Close(); }
            using var shape = path.Detach();
            canvas.DrawPath(shape, pen);
        }
        foreach (var layer in c.Others("buildings").Concat(c.Others("water")).Concat(c.Others("road_surface")))
            foreach (int i in layer.Index.Query(box)) if (layer.Features[i].Polygon is { } p) Shape(p, c.Shift(layer), EvidenceLine);
        foreach (string theme in new[] { "buildings", "water" })
            if (c.Package.First(theme) is { } own)
                foreach (int i in own.Index.Query(box)) if (own.Features[i].Polygon is { } p) Shape(p, default, PackageLine);
        pen.Color = PackageLine;
        foreach (var road in c.Net.Roads.Where(r => double.IsFinite(r.Width) && Box.Of(r.Line).Overlaps(box)))
            foreach (int side in new[] { -1, 1 })
                for (int i = 1; i < road.Line.Length; i++)
                {
                    var n = (road.Line[i] - road.Line[i - 1]).Unit.Right * (side * road.Width / 2);
                    canvas.DrawLine(On(road.Line[i - 1] + n, at, span), On(road.Line[i] + n, at, span), pen);
                }
        pen.Color = new SKColor(255, 0, 90);
        pen.StrokeWidth = 2;
        canvas.DrawCircle(Side / 2f, Side / 2f, 9, pen);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var back = new SKPaint { Color = SKColors.White.WithAlpha(210) };
        using var font = new SKFont(Face, 12);
        float bar = (float)(10 / span * Side);
        canvas.DrawRect(6, Side - 26, bar + 44, 20, back);
        canvas.DrawRect(10, Side - 13, bar, 3, ink);
        canvas.DrawText("10 m", bar + 16, Side - 11, SKTextAlign.Left, font, ink);
    }

    // The photo, what the package holds and what the game draws from the stated camera place.
    public void SavePhotoPair(Layer layer, Feature f, string id, string path)
    {
        using var photo = SKBitmap.Decode(Path.Combine(layer.Folder, f.Text("file")));
        if (photo is null) return;
        const int Wide = 960;
        int high = Wide * photo.Height / photo.Width;
        var camera = new Camera(f.Point, f.Number("z") is var z && double.IsFinite(z) ? z : c.Ground(f.Point) + 1.6, f.Number("heading"), f.Number("pitch", 0), f.Number("roll", 0), f.Number("hfov"), Wide, high);
        var view = _model.View(camera);
        using var model = new SKBitmap(new SKImageInfo(Wide, high)) { Pixels = [.. view.Class.Select((k, i) => k == Classes.None ? new SKColor(190, 210, 230) : Shade(ColourOf(k), view.Depth[i]))] };
        using var drawn = c.ViewPictures.GetValueOrDefault(id) is { } file ? SKBitmap.Decode(file) : null;
        var panels = new[] { ($"Photo ({f.Text("date", "date unknown")})", photo), ("What the package says", model), ("What the game draws", drawn) }.Where(p => p.Item2 is not null).ToArray();
        using var surface = SKSurface.Create(new SKImageInfo(Wide, panels.Length * (high + 26)));
        surface.Canvas.Clear(SKColors.White);
        using var font = new SKFont(Face, 14);
        using var ink = new SKPaint { Color = new SKColor(40, 40, 40), IsAntialias = true };
        for (int i = 0; i < panels.Length; i++)
        {
            float top = i * (high + 26);
            surface.Canvas.DrawText(panels[i].Item1, 2, top + 17, SKTextAlign.Left, font, ink);
            using var picture = SKImage.FromBitmap(panels[i].Item2);
            surface.Canvas.DrawImage(picture, new SKRect(0, top + 24, Wide, top + 24 + high), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
        using var image = surface.Snapshot();
        using var target = File.Create(path);
        image.Encode(SKEncodedImageFormat.Jpeg, 85).SaveTo(target);
    }

    private static SKColor Shade(SKColor k, float depth)
    {
        double light = 0.8 + 0.2 * Math.Sin(depth / 25), haze = Math.Clamp(depth / 6000, 0, 0.7);
        byte Mix(byte v, byte sky) => (byte)(v * light * (1 - haze) + sky * haze);
        return new SKColor(Mix(k.Red, 190), Mix(k.Green, 210), Mix(k.Blue, 230));
    }

    // Heights along a line across a building: the evidence as dots, the package roof as a line.
    private (string, Action<SKCanvas>)? Section(Finding f, P2 at)
    {
        if (f.Theme != "buildings" || c.Package.First("buildings") is not { } own) return null;
        var hit = own.Index.Query(Box.Around(at, 0.1)).Select(i => own.Features[i]).FirstOrDefault(b => b.Polygon is not null && (b.Centre - at).Length < 0.2);
        var layer = c.Others("surface_height").FirstOrDefault(l => l.Raster?.Spacing <= 1.5 && l.Covers(at));
        if (hit is null || layer is null) return null;
        var b = BuildingModel.From(hit, c.Ground);
        var axis = P2.FromBearing(b.Ridge).Right;
        double reach = Math.Max(8, hit.Polygon!.MinimumRect().Length * 0.75);
        var real = new List<(double S, double Z)>();
        for (double s = -reach; s <= reach; s += 0.5) for (double t = -1; t <= 1; t++) real.Add((s, layer.Raster!.Sample(at + axis * s + axis.Right * t)));
        var stored = Enumerable.Range(0, 400).Select(i => -reach + i * 2 * reach / 399).Select(s => (S: s, Z: at + axis * s is var p && hit.Polygon!.Contains(p) ? b.RoofAt(p) : c.Ground(p))).ToArray();
        double low = Math.Min(b.Base, real.Where(r => double.IsFinite(r.Z)).Select(r => r.Z).DefaultIfEmpty(b.Base).Min()) - 1, high = Math.Max(b.Top, Statistics.Quantile(real.Select(r => r.Z), 0.98)) + 1.5;
        double scale = Math.Min((Side - 40) / (2 * reach), (Side - 40) / (high - low));
        SKPoint On(double s, double z) => new((float)(Side / 2.0 + s * scale), (float)(Side - 20 - (z - low) * scale));
        return ("Cut across the ridge: lidar dots, package line", canvas =>
        {
            canvas.Clear(new SKColor(246, 246, 243));
            using var grid = new SKPaint { Color = new SKColor(215, 215, 210), StrokeWidth = 1 };
            using var ink = new SKPaint { Color = new SKColor(90, 90, 90), IsAntialias = true };
            using var font = new SKFont(Face, 11);
            for (double z = Math.Ceiling(low); z < high; z += 2) { canvas.DrawLine(On(-reach, z), On(reach, z), grid); canvas.DrawText((z - b.Base).ToString("0", CultureInfo.InvariantCulture) + " m", 4, On(0, z).Y - 2, SKTextAlign.Left, font, ink); }
            using var pen = new SKPaint { Color = new SKColor(0, 150, 190), StrokeWidth = 2.5f, IsAntialias = true };
            for (int i = 1; i < stored.Length; i++) canvas.DrawLine(On(stored[i - 1].S, stored[i - 1].Z), On(stored[i].S, stored[i].Z), pen);
            using var dot = new SKPaint { Color = EvidenceLine, IsAntialias = true };
            foreach (var (s, z) in real.Where(r => double.IsFinite(r.Z) && r.Z < high)) canvas.DrawCircle(On(s, z), 2.4f, dot);
        });
    }

    // The middle height profile across a road, raised twenty times, with the bed found in it and the width the package gives.
    private (string, Action<SKCanvas>)? RoadSection(Finding f, P2 at)
    {
        if (f.Theme != "roads" || f.Quantity is "presence" or "surface" || c.Others("terrain").FirstOrDefault(l => l.Raster?.Spacing <= 1 && l.Covers(at)) is not { } layer || c.Net.Nearest(at, 2) is not { } hit) return null;
        var stations = Checks.RoadCheck.StretchOf(c, f.Subject);
        if (stations.Count < 8) return null;
        var profile = Enumerable.Range(0, 69).Select(i => -17 + i * 0.5).Select(o => (O: o, Z: Statistics.Median(stations.Select(s => layer.Raster!.Sample(s.Point + s.Direction.Right * o) - layer.Raster.Sample(s.Point))))).ToArray();
        var bed = Measuring.Profiles.Bed(stations, layer.Raster!);
        double middle = Statistics.Median(profile.Select(p => p.Z)), scale = (Side - 20) / 34.0;
        SKPoint On(double o, double z) => new((float)(Side / 2.0 + o * scale), (float)Math.Clamp(Side / 2.0 - (z - middle) * scale * 20, 20, Side - 20));
        return ("Cut across the road, heights x20", canvas =>
        {
            canvas.Clear(new SKColor(246, 246, 243));
            using var band = new SKPaint { Color = PackageLine.WithAlpha(60) };
            canvas.DrawRect(On(-hit.Road.Width / 2, 0).X, 30, (float)(hit.Road.Width * scale), Side - 70, band);
            using var ink = new SKPaint { Color = new SKColor(60, 60, 60), IsAntialias = true };
            using var font = new SKFont(Face, 12);
            if (bed is { } b)
            {
                using var real = new SKPaint { Color = EvidenceLine, StrokeWidth = 2, IsAntialias = true };
                foreach (double e in new[] { -b.Edges.Left, b.Edges.Right }) canvas.DrawLine(On(e, 0).X, 30, On(e, 0).X, Side - 40, real);
                canvas.DrawText(FormattableString.Invariant($"road bed in {layer.Id}: {b.Edges.Width:0.0} m, middle {b.Edges.Offset:+0.0;-0.0} m, {(b.Kerbed ? "kerbs" : "shoulders")}"), 8, Side - 8, SKTextAlign.Left, font, real);
            }
            canvas.DrawText(FormattableString.Invariant($"package road: {hit.Road.Width:0.0} m"), 8, Side - 24, SKTextAlign.Left, font, ink);
            using var pen = new SKPaint { Color = new SKColor(40, 40, 40), StrokeWidth = 2, IsAntialias = true };
            for (int i = 1; i < profile.Length; i++) if (double.IsFinite(profile[i].Z + profile[i - 1].Z)) canvas.DrawLine(On(profile[i - 1].O, profile[i - 1].Z), On(profile[i].O, profile[i].Z), pen);
        });
    }

    public void SaveHeatMap(Report report, string path)
    {
        const int Wide = 1100;
        var area = c.Area;
        double scale = Wide / area.Width;
        int high = Math.Max(1, (int)(area.Height * scale));
        SKPoint On(P2 p) => new((float)((p.X - area.X0) * scale), (float)((area.Y1 - p.Y) * scale));
        using var surface = SKSurface.Create(new SKImageInfo(Wide, high));
        var canvas = surface.Canvas;
        canvas.Clear(new SKColor(247, 247, 244));
        const double Cell = 100;
        var cells = report.Findings.GroupBy(f => ((int)Math.Floor(f.X / Cell), (int)Math.Floor(f.Y / Cell))).Select(g => (g.Key, Heat: g.Sum(f => f.Notice))).ToArray();
        double top = Statistics.Quantile(cells.Select(k => k.Heat), 0.97);
        using var fill = new SKPaint();
        foreach (var (key, heat) in cells)
        {
            double t = Math.Clamp(Math.Sqrt(heat / Math.Max(top, 1e-9)), 0, 1);
            fill.Color = new SKColor((byte)(253 - 75 * t), (byte)(224 - 200 * t), (byte)(190 - 160 * t));
            var a = On(new P2(key.Item1 * Cell, (key.Item2 + 1) * Cell));
            canvas.DrawRect(a.X, a.Y, (float)(Cell * scale) + 0.5f, (float)(Cell * scale) + 0.5f, fill);
        }
        using var pen = new SKPaint { Color = new SKColor(70, 70, 75), StrokeWidth = 0.8f, IsAntialias = true };
        foreach (var r in c.Net.Roads.Where(r => r.Driven)) for (int i = 1; i < r.Line.Length; i++) canvas.DrawLine(On(r.Line[i - 1]), On(r.Line[i]), pen);
        using var ink = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var badge = new SKPaint { Color = new SKColor(20, 20, 30), IsAntialias = true };
        using var font = new SKFont(Face, 12);
        foreach (var (f, i) in report.Worst(10).Select((f, i) => (f, i)))
        {
            var p = On(new P2(f.X, f.Y));
            canvas.DrawCircle(p, 9, badge);
            canvas.DrawText($"{i + 1}", p.X, p.Y + 4.5f, SKTextAlign.Center, font, ink);
        }
        using var image = surface.Snapshot();
        using var file = File.Create(path);
        image.Encode(SKEncodedImageFormat.Png, 90).SaveTo(file);
    }
}
