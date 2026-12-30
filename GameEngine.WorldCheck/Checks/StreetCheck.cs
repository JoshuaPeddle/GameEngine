using GameEngine.WorldCheck.Measuring;
using SkiaSharp;

namespace GameEngine.WorldCheck.Checks;

public sealed class StreetCheck : IWorldCheck
{
    public string Theme => "views";

    public static IEnumerable<(Layer Layer, Feature Photo, string Id)> Photos(CheckContext c) =>
        c.Others("photos").SelectMany(l => l.Features.Where(f => double.IsFinite(f.Number("heading")) && double.IsFinite(f.Number("hfov"))).Select(f => (l, f, $"photo-{l.Id}-{f.Index}")));

    public static IEnumerable<CaptureRequest> Requests(CheckContext c)
    {
        foreach (var (layer, f, id) in Photos(c))
            if (Size(layer, f) is { } s)
                yield return new CaptureRequest
                {
                    Id = id, Kind = "view", Position = [f.Point.X, f.Point.Y, f.Number("z") is var z && double.IsFinite(z) ? z : "ground+1.6"], Heading = f.Number("heading"), Pitch = f.Number("pitch", 0), Roll = f.Number("roll", 0),
                    Hfov = f.Number("hfov"), Pixels = new[] { 4 * PhotoMatch.Width, 4 * (PhotoMatch.Width * s.Height / s.Width) }, Hide = [Classes.Other], Stratum = "photo"
                };
    }

    private static SKSizeI? Size(Layer layer, Feature f)
    {
        string path = Path.Combine(layer.Folder, f.Text("file"));
        if (!File.Exists(path)) return null;
        using var codec = SKCodec.Create(path);
        return codec?.Info.Size;
    }

    public IEnumerable<Measurement> Run(CheckContext c)
    {
        if (!Photos(c).Any()) yield break;
        var model = new ModelRenderer(c.Package);
        foreach (var (layer, f, id) in Photos(c))
        {
            using var photo = SKBitmap.Decode(Path.Combine(layer.Folder, f.Text("file")));
            if (photo is null) { c.Notes.Add($"{id}: the photo cannot be read."); continue; }
            var camera = new Camera(f.Point, f.Number("z") is var z && double.IsFinite(z) ? z : c.Ground(f.Point) + 1.6, f.Number("heading"), f.Number("pitch", 0), f.Number("roll", 0), f.Number("hfov"), PhotoMatch.Width, PhotoMatch.Width * photo.Height / photo.Width);
            if (camera.Z - c.Ground(f.Point) > 40)
            {
                c.Notes.Add($"{id}: taken from the air, so there is no skyline to measure. It is only used as a picture pair for a reader.");
                continue;
            }
            var match = new PhotoMatch(photo, model.View(camera), camera, Masks(f));
            var pose = match.Pose;
            c.Notes.Add(FormattableString.Invariant($"{id}: best fit after moving the camera {pose.East:0.0} m east, {pose.North:0.0} m north, {pose.Up:0.0} m up and turning it {pose.Heading:0.0} degrees; edges then differ by {pose.Residual:0.0} pixels of {PhotoMatch.Width}, {pose.Before:0.0} before. ") +
                        (pose.Trusted ? "Used." : "Too uncertain, so nothing was measured in it."));
            if (!pose.Trusted) continue;
            var corrected = match.Corrected;
            var expected = model.View(corrected);
            foreach (var m in Compare(c, layer, f, id, match.Skyline, expected, c.Views.GetValueOrDefault(id) is { } seen ? Reprojected(seen, corrected) : null)) yield return m;
        }
    }

    private static Polygon[] Masks(Feature f) => f.Properties.TryGetValue("mask", out var m) && m.ValueKind == System.Text.Json.JsonValueKind.Array
        ? [.. m.EnumerateArray().Select(s => new Polygon([[.. s.EnumerateArray().Select(p => new P2(p[0].GetDouble(), p[1].GetDouble()))]]))] : [];

    // Moves the captured picture to the corrected pose instead of asking the game again.
    private static ViewFrame Reprojected(ViewFrame v, Camera to)
    {
        var cls = new byte[to.Width * to.Height];
        var depth = new float[cls.Length];
        Array.Fill(depth, float.NaN);
        for (int i = 0; i < v.Class.Length; i++)
        {
            if (v.Class[i] == Classes.None || !float.IsFinite(v.Depth[i])) continue;
            var ray = v.Camera.Ray(i % v.Camera.Width + 0.5, i / v.Camera.Width + 0.5);
            var (x, y, d) = to.Project(v.Camera.At + new P2(ray.X, ray.Y) * v.Depth[i], v.Camera.Z + ray.Z * v.Depth[i]);
            if (d < 0.5 || x < 0 || y < 0 || x >= to.Width || y >= to.Height) continue;
            int k = (int)y * to.Width + (int)x;
            if (!(d >= depth[k])) (cls[k], depth[k]) = (v.Class[i], (float)d);
        }
        return new ViewFrame(to, cls, depth);
    }

    private static IEnumerable<Measurement> Compare(CheckContext c, Layer layer, Feature f, string id, int[] real, ViewFrame package, ViewFrame? drawn)
    {
        const int Bins = 32;
        var camera = package.Camera;
        int w = camera.Width, h = camera.Height, bin = w / Bins;
        var own = PhotoMatch.SkylineOf(package.Class, w, h);
        var game = drawn is null ? null : PhotoMatch.SkylineOf(drawn.Class, w, h);
        double Degrees(double row) => Math.Atan2(h / 2.0 - row, camera.Focal) * 180 / Math.PI + camera.Pitch;
        for (int b = 1; b < Bins - 1; b++)
        {
            var columns = Enumerable.Range(b * bin, bin).Where(x => real[x] > 0 && real[x] < h && own[x] < h).ToArray();
            if (columns.Length < bin * 0.7) continue;
            double photo = Statistics.Median(columns.Select(x => (double)real[x])), spread = Statistics.Spread([.. columns.Select(x => (double)real[x])]);
            int column = columns[columns.Length / 2], pixel = Math.Min(h - 1, own[column] + 1) * w + column;
            byte cls = package.Class[pixel];
            var ray = camera.Ray(column + 0.5, own[column] + 1.5);
            double reach = float.IsFinite(package.Depth[pixel]) ? package.Depth[pixel] : 300;
            var at = camera.At + new P2(ray.X, ray.Y) * reach;
            var subject = new Subject { Theme = "views", Kind = $"skyline of {Classes.Names[cls]}", Id = $"{id}/{b}", Position = at, Extent = 12, RoadDistance = Math.Min(reach, 400), Traffic = 0.6, Street = $"seen from {f.Point.X:0}, {f.Point.Y:0}" };
            // Lining up is never perfect, so a corner a few columns away counts as the same corner.
            double Closest(int[] line) => Enumerable.Range(-6, 13).Select(o => Statistics.Median(columns.Where(x => x + o >= 0 && x + o < w).Select(x => (double)line[x + o]))).MinBy(v => Math.Abs(v - photo));
            double perDegree = Math.Tan(Math.PI / 180) * Math.Min(reach, 400), one = Degrees(photo) - Degrees(photo + 1);
            var m = new Measurement { Subject = subject, Quantity = "skyline", Unit = "degrees", Tolerance = 1.5, VisiblePerUnit = perDegree }
                .Add(c.FromPackage("buildings", Degrees(Closest(own)), one)).Add(c.Read(layer, "height", Degrees(photo), Math.Max(1.5 * one, spread * one), feature: f));
            if (game is not null) m.Add(new Reading(Stage.Capture, "capture", Degrees(Closest(game)), 1.5 * one));
            yield return m;
        }
    }
}
