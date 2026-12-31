namespace GameEngine.WorldCheck;

public sealed record BuildingModel(int Index, Polygon Footprint, double Base, double Height, double Eave, string Roof, double Ridge)
{
    private readonly RoofFrame _frame = RoofFrame.Of(Footprint.MinimumRect(), P2.FromBearing(Ridge));

    // What a roof needs of its building at every point, and the angles in it are slow to work out.
    private readonly record struct RoofFrame(P2 Centre, P2 Axis, double HalfAcross, double HalfAlong)
    {
        public static RoofFrame Of(OrientedRect rect, P2 axis)
        {
            bool along = Lines.AngleBetween(axis.Bearing, rect.Axis.Bearing, 180) < 45;
            return new RoofFrame(rect.Centre, axis, Math.Max(0.5, (along ? rect.Width : rect.Length) / 2), (along ? rect.Length : rect.Width) / 2);
        }
    }

    public double RidgeOffset { get; init; }
    public IReadOnlyList<BuildingModel> Parts { get; init; } = [];

    public static BuildingModel From(Feature f, Func<P2, double> ground)
    {
        double height = f.Number("height", 5), eave = f.Number("eave", height);
        string roof = f.Text("roof", "flat");
        return new BuildingModel(f.Index, f.Polygon!, f.Number("base") is var b && double.IsFinite(b) ? b : ground(f.Polygon!.Centroid), height, Math.Min(eave, height), roof, f.Number("ridge", f.Polygon!.MinimumRect().Axis.Bearing)) { RidgeOffset = f.Number("ridge_off", 0), Parts = PartsOf(f, ground) };
    }

    // Large buildings may come in parts, each with its own height above the same base.
    private static BuildingModel[] PartsOf(Feature f, Func<P2, double> ground)
    {
        if (!f.Properties.TryGetValue("parts", out var parts) || parts.ValueKind != System.Text.Json.JsonValueKind.Array) return [];
        double floor = f.Number("base") is var b && double.IsFinite(b) ? b : ground(f.Polygon!.Centroid);
        return [.. parts.EnumerateArray().Select(p =>
        {
            double Number(string name, double fallback) => p.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : fallback;
            var outline = new Polygon([.. p.GetProperty("outline").EnumerateArray().Select(r => r.EnumerateArray().Select(q => new P2(q[0].GetDouble(), q[1].GetDouble())).ToArray())]);
            double height = Number("height", 5);
            return new BuildingModel(f.Index, outline, floor, height, Math.Min(Number("eave", height), height), p.TryGetProperty("roof", out var roof) ? roof.GetString()! : "flat", Number("ridge", 0)) { RidgeOffset = Number("ridge_off", 0) };
        })];
    }

    public double Top => Base + (Parts.Count > 0 ? Parts.Max(p => p.Height) : Height);

    public double RoofAt(P2 p)
    {
        if (Parts.Count > 0 && Parts.Where(q => q.Footprint.Contains(p)).Select(q => (double?)q.RoofAt(p)).Max() is { } part) return part;
        double rise = Height - Eave;
        if (Roof == "flat" || rise <= 0) return Base + Height;
        var (centre, axis, halfAcross, halfAlong) = _frame;
        double v = (p - centre).Dot(axis.Right), u = (p - centre).Dot(axis);
        return Base + Eave + rise * Math.Clamp(Roof switch
        {
            "gable" => Math.Clamp(RidgeOffset, -0.8 * halfAcross, 0.8 * halfAcross) is var off && v > off ? (halfAcross - v) / (halfAcross - off) : (halfAcross + v) / (halfAcross + off),
            "shed" => 0.5 + v / (2 * halfAcross),
            _ => Math.Min(halfAcross - Math.Abs(v), halfAlong - Math.Abs(u)) / halfAcross
        }, 0, 1);
    }
}

public sealed record Camera(P2 At, double Z, double Heading, double Pitch, double Roll, double Hfov, int Width, int Height)
{
    public double Focal => Width / 2.0 / Math.Tan(Hfov * Math.PI / 360);

    private ((double X, double Y, double Z) Right, (double X, double Y, double Z) Up, (double X, double Y, double Z) Forward) Axes()
    {
        double h = Heading * Math.PI / 180, p = Pitch * Math.PI / 180, r = Roll * Math.PI / 180;
        var f = (X: Math.Sin(h) * Math.Cos(p), Y: Math.Cos(h) * Math.Cos(p), Z: Math.Sin(p));
        var right = (X: Math.Cos(h), Y: -Math.Sin(h), Z: 0.0);
        var up = (X: right.Y * f.Z - right.Z * f.Y, Y: right.Z * f.X - right.X * f.Z, Z: right.X * f.Y - right.Y * f.X);
        double c = Math.Cos(r), s = Math.Sin(r);
        return ((right.X * c - up.X * s, right.Y * c - up.Y * s, right.Z * c - up.Z * s), (up.X * c + right.X * s, up.Y * c + right.Y * s, up.Z * c + right.Z * s), f);
    }

    // Copies made with other angles carry the cache along, so it remembers what it was made for.
    // One reference, because many threads draw with the same camera.
    private Tuple<double, double, double, ((double X, double Y, double Z) Right, (double X, double Y, double Z) Up, (double X, double Y, double Z) Forward)>? _cache;

    private ((double X, double Y, double Z) Right, (double X, double Y, double Z) Up, (double X, double Y, double Z) Forward) A
    {
        get
        {
            if (_cache is not { } k || k.Item1 != Heading || k.Item2 != Pitch || k.Item3 != Roll) _cache = k = Tuple.Create(Heading, Pitch, Roll, Axes());
            return k.Item4;
        }
    }

    public (double Col, double Row, double Depth) Project(P2 p, double z)
    {
        double x = p.X - At.X, y = p.Y - At.Y, h = z - Z;
        double depth = x * A.Forward.X + y * A.Forward.Y + h * A.Forward.Z;
        double right = x * A.Right.X + y * A.Right.Y + h * A.Right.Z, up = x * A.Up.X + y * A.Up.Y + h * A.Up.Z;
        double focal = Focal;
        return (Width / 2.0 + focal * right / depth, Height / 2.0 - focal * up / depth, depth);
    }

    // Direction per metre along the optical axis.
    public (double X, double Y, double Z) Ray(double col, double row)
    {
        double focal = Focal, a = (col - Width / 2.0) / focal, b = (Height / 2.0 - row) / focal;
        return (A.Forward.X + a * A.Right.X + b * A.Up.X, A.Forward.Y + a * A.Right.Y + b * A.Up.Y, A.Forward.Z + a * A.Right.Z + b * A.Up.Z);
    }
}

public sealed class ViewFrame(Camera camera, byte[] cls, float[] depth)
{
    public Camera Camera => camera;
    public byte[] Class => cls;
    public float[] Depth => depth;
}

// Draws a data set in plain class colours. It shows what the package says, next to what the game draws and what the evidence says.
public sealed class ModelRenderer
{
    private readonly LayerSet _set;
    private readonly RoadNet _net;
    private readonly BuildingModel[] _buildings;
    private readonly SpatialIndex _buildingIndex;
    private readonly (Feature F, double Level)[] _water;
    private readonly SpatialIndex _waterIndex;
    private readonly (byte Class, Polygon Shape)[] _areas;
    private readonly SpatialIndex _areaIndex;
    private readonly Feature[] _trees, _poles;
    private readonly SpatialIndex _treeIndex, _poleIndex;
    private readonly Raster[] _terrain, _canopy;

    public ModelRenderer(LayerSet set)
    {
        _set = set;
        _net = new RoadNet(set.First("roads"));
        _terrain = [.. set.Of("terrain").Select(l => l.Raster!).OrderBy(r => r.Spacing)];
        _canopy = [.. set.Of("canopy").Where(l => l.Raster is not null).Select(l => l.Raster!).OrderBy(r => r.Spacing)];
        _buildings = [.. (set.First("buildings")?.Features ?? []).Where(f => f.Polygon is not null).Select(f => BuildingModel.From(f, Ground))];
        _buildingIndex = new SpatialIndex(_buildings.Select(b => b.Footprint.Bounds));
        _water = [.. (set.First("water")?.Features ?? []).Where(f => f.Polygon is not null).Select(f => (f, f.Number("level", Ground(f.Centre))))];
        _waterIndex = new SpatialIndex(_water.Select(w => w.F.Bounds), 200);
        _areas = [.. Shapes("parking", Classes.Parking), .. Shapes("airfield", Classes.Airfield), .. Shapes("sidewalks", Classes.Kerb), .. Shapes("road_surface", Classes.Road)];
        _areaIndex = new SpatialIndex(_areas.Select(a => a.Shape.Bounds), 100);
        _trees = [.. (set.First("trees")?.Features ?? []).Where(f => f.Polygon is null)];
        _treeIndex = new SpatialIndex(_trees.Select(t => t.Bounds));
        _poles = [.. set.First("poles")?.Features ?? []];
        _poleIndex = new SpatialIndex(_poles.Select(t => t.Bounds));
    }

    private IEnumerable<(byte, Polygon)> Shapes(string theme, byte cls) => (_set.First(theme)?.Features ?? []).Where(f => f.Polygon is not null).Select(f => (cls, f.Polygon!));

    public double Ground(P2 p)
    {
        foreach (var t in _terrain) if (t.Sample(p) is var z && double.IsFinite(z)) return z;
        return 0;
    }

    private double Canopy(P2 p)
    {
        foreach (var t in _canopy) if (t.Nearest(p) is var z && double.IsFinite(z)) return z;
        return 0;
    }

    private (byte Class, double Height, uint Object) Floor(P2 p)
    {
        double z = Ground(p);
        if (_net.Nearest(p, 16) is { } road && road.Distance <= Half(road.Road)) return (Classes.Road, z + 0.04, Classes.ObjectId(Classes.Road, road.Road.Index));
        foreach (int i in _areaIndex.Query(Box.Around(p, 0.01))) if (_areas[i].Shape.Contains(p)) return (_areas[i].Class, z + 0.02, 0);
        foreach (int i in _waterIndex.Query(Box.Around(p, 0.01))) if (_water[i].F.Polygon!.Contains(p)) return (Classes.Water, _water[i].Level, Classes.ObjectId(Classes.Water, _water[i].F.Index));
        return (Classes.Ground, z, 0);
    }

    private static double Half(Road r) => (double.IsFinite(r.Width) ? r.Width : 6) / 2;

    public CaptureFrame Top(string id, P2 centre, double size, int pixels, bool trees = true)
    {
        int n = pixels * pixels;
        var (classes, heights, objects) = (new byte[n], new float[n], new uint[n]);
        double step = size / pixels;
        var box = Box.Around(centre, size / 2);
        P2 At(int i) => new(box.X0 + (i % pixels + 0.5) * step, box.Y1 - (i / pixels + 0.5) * step);
        Parallel.For(0, pixels, r =>
        {
            for (int c = 0; c < pixels; c++)
            {
                int i = r * pixels + c;
                var p = At(i);
                classes[i] = Classes.Ground;
                heights[i] = (float)Ground(p);
                if (trees && Canopy(p) is > 2 and var h) (classes[i], heights[i]) = (Classes.Tree, heights[i] + (float)h);
            }
        });
        void Paint(Box area, Func<P2, (byte, double, uint)?> draw, bool always = false)
        {
            int c0 = Math.Max(0, (int)((area.X0 - box.X0) / step)), c1 = Math.Min(pixels - 1, (int)((area.X1 - box.X0) / step)), r0 = Math.Max(0, (int)((box.Y1 - area.Y1) / step)), r1 = Math.Min(pixels - 1, (int)((box.Y1 - area.Y0) / step));
            for (int r = r0; r <= r1; r++)
                for (int c = c0; c <= c1; c++)
                {
                    int i = r * pixels + c;
                    if (draw(At(i)) is not { } hit || !always && hit.Item2 < heights[i]) continue;
                    (classes[i], heights[i], objects[i]) = (hit.Item1, (float)hit.Item2, hit.Item3);
                }
        }
        foreach (int i in _waterIndex.Query(box)) { var w = _water[i]; Paint(w.F.Bounds, p => w.F.Polygon!.Contains(p) ? (Classes.Water, w.Level, Classes.ObjectId(Classes.Water, w.F.Index)) : null, true); }
        foreach (int i in _areaIndex.Query(box)) { var a = _areas[i]; Paint(a.Shape.Bounds, p => a.Shape.Contains(p) ? (a.Class, Ground(p) + 0.02, 0u) : null, true); }
        foreach (var road in _net.Roads.OrderBy(r => RoadNet.Traffic(r.Class)))
        {
            double half = Half(road);
            if (!Box.Of(road.Line).Grow(half).Overlaps(box)) continue;
            uint id0 = Classes.ObjectId(Classes.Road, road.Index);
            for (int k = 1; k < road.Line.Length; k++)
            {
                var (a, b) = (road.Line[k - 1], road.Line[k]);
                Paint(Box.Of([a, b]).Grow(half), p => (Lines.Nearest(p, a, b) - p).Length <= half ? (Classes.Road, Ground(p) + 0.04, id0) : null, true);
            }
        }
        foreach (int i in _buildingIndex.Query(box)) { var b = _buildings[i]; Paint(b.Footprint.Bounds, p => b.Footprint.Contains(p) ? (Classes.Building, b.RoofAt(p), Classes.ObjectId(Classes.Building, b.Index)) : null); }
        if (trees)
            foreach (int i in _treeIndex.Query(box.Grow(8)))
            {
                var t = _trees[i];
                double radius = t.Number("crown", 2), z = Ground(t.Point), h = t.Number("height", 8);
                Paint(Box.Around(t.Point, radius), p => (p - t.Point).Length is var d && d <= radius ? (Classes.Tree, z + h * (1 - 0.4 * d / radius), Classes.ObjectId(Classes.Tree, t.Index)) : null);
            }
        foreach (int i in _poleIndex.Query(box)) { var t = _poles[i]; double z = Ground(t.Point) + t.Number("height", 9); Paint(Box.Around(t.Point, 0.25), _ => (Classes.Pole, z, Classes.ObjectId(Classes.Pole, t.Index))); }
        return new CaptureFrame(classes, heights, objects) { Id = id, Centre = centre, Size = size, Width = pixels, Height = pixels, TreesHidden = !trees };
    }

    public ViewFrame View(Camera camera)
    {
        double far = Math.Max(6000, 40 * (camera.Z - Ground(camera.At)));
        int w = camera.Width, h = camera.Height;
        var cls = new byte[w * h];
        var depth = new float[w * h];
        Array.Fill(depth, float.NaN);
        double lowest = Ground(camera.At) - 300;
        Parallel.For(0, h, row =>
        {
            for (int col = 0; col < w; col++)
            {
                var (dx, dy, dz) = camera.Ray(col + 0.5, row + 0.5);
                double before = 0;
                for (double t = 1; t < far; before = t, t += Math.Max(0.4, t * 0.012))
                {
                    double z = camera.Z + dz * t;
                    if (z < lowest || dz > 0 && z > camera.Z + 250 && z > lowest + 700) break;
                    var p = new P2(camera.At.X + dx * t, camera.At.Y + dy * t);
                    double trees = t > 12 ? Canopy(p) : 0;
                    if (trees < 2) trees = 0;
                    if (z > Ground(p) + trees) continue;
                    (double lo, double hi) = (before, t);
                    for (int k = 0; k < 6; k++)
                    {
                        double mid = (lo + hi) / 2;
                        var q = new P2(camera.At.X + dx * mid, camera.At.Y + dy * mid);
                        if (camera.Z + dz * mid > Ground(q) + (trees > 0 ? Canopy(q) : 0)) lo = mid; else hi = mid;
                    }
                    p = new P2(camera.At.X + dx * hi, camera.At.Y + dy * hi);
                    cls[row * w + col] = trees > 0 ? Classes.Tree : t < 400 ? Floor(p).Class : Classes.Ground;
                    depth[row * w + col] = (float)hi;
                    break;
                }
            }
        });

        void Draw(IEnumerable<(P2 P, double Z)> corners, byte kind, Func<(double X, double Y, double Z), double?> hit)
        {
            double c0 = double.MaxValue, c1 = double.MinValue, r0 = double.MaxValue, r1 = double.MinValue;
            bool behind = false, front = false;
            foreach (var (p, z) in corners)
            {
                var (col, row, d) = camera.Project(p, z);
                if (d < 0.5) { behind = true; continue; }
                front = true;
                (c0, c1, r0, r1) = (Math.Min(c0, col), Math.Max(c1, col), Math.Min(r0, row), Math.Max(r1, row));
            }
            if (!front) return;
            if (behind) (c0, c1, r0, r1) = (0, w, 0, h);
            for (int row = Math.Max(0, (int)r0 - 1); row <= Math.Min(h - 1, (int)r1 + 1); row++)
                for (int col = Math.Max(0, (int)c0 - 1); col <= Math.Min(w - 1, (int)c1 + 1); col++)
                {
                    int i = row * w + col;
                    if (hit(camera.Ray(col + 0.5, row + 0.5)) is { } d && d > 0.3 && !(d >= depth[i])) (cls[i], depth[i]) = (kind, (float)d);
                }
        }

        var near = Box.Around(camera.At, Math.Clamp(far / 4, 1200, 4000));
        foreach (var b in _buildingIndex.Query(near).Select(i => _buildings[i]).Where(b => InFront(camera, b.Footprint.Centroid, 40)))
        {
            var ring = b.Footprint.Rings[0];
            Draw(ring.SelectMany(p => new[] { (p, b.Base - 1), (p, b.Top) }), Classes.Building, ray => HitBuilding(camera, ray, b, ring));
        }
        foreach (int i in _treeIndex.Query(Box.Around(camera.At, 800)))
        {
            var t = _trees[i];
            if (!InFront(camera, t.Point, 5) || (t.Point - camera.At).Length < 2) continue;
            double z = Ground(t.Point), high = t.Number("height", 8), radius = t.Number("crown", 2), distance = camera.Project(t.Point, z + high / 2).Depth;
            var side = P2.FromBearing(camera.Heading).Right * radius;
            Draw([(t.Point - side, z), (t.Point + side, z + high)], Classes.Tree, ray =>
            {
                double x = (camera.At.X + ray.X * distance - t.Point.X) * side.X / radius + (camera.At.Y + ray.Y * distance - t.Point.Y) * side.Y / radius, up = camera.Z + ray.Z * distance - z;
                double wide = radius * Math.Sqrt(Math.Max(0, 1 - Math.Pow((up - high * 0.55) / (high * 0.45), 2)));
                return Math.Abs(x) <= Math.Max(wide, up > 0 && up < high * 0.5 ? 0.15 : 0) ? distance : null;
            });
        }
        foreach (int i in _poleIndex.Query(Box.Around(camera.At, 300)))
        {
            var t = _poles[i];
            if (!InFront(camera, t.Point, 1)) continue;
            double z = Ground(t.Point), high = t.Number("height", 9), distance = camera.Project(t.Point, z + high / 2).Depth;
            var side = P2.FromBearing(camera.Heading).Right;
            Draw([(t.Point - side * 0.2, z), (t.Point + side * 0.2, z + high)], Classes.Pole, ray =>
            {
                double x = (camera.At.X + ray.X * distance - t.Point.X) * side.X + (camera.At.Y + ray.Y * distance - t.Point.Y) * side.Y, up = camera.Z + ray.Z * distance - z;
                return Math.Abs(x) <= Math.Max(0.15, 0.5 * distance / camera.Focal) && up >= 0 && up <= high ? distance : null;
            });
        }
        return new ViewFrame(camera, cls, depth);
    }

    private static bool InFront(Camera camera, P2 p, double margin) => (p - camera.At).Dot(P2.FromBearing(camera.Heading)) > -margin;

    private static double? HitBuilding(Camera camera, (double X, double Y, double Z) ray, BuildingModel b, P2[] ring)
    {
        double best = double.MaxValue;
        var d = new P2(ray.X, ray.Y);
        double enter = double.MaxValue, leave = double.MinValue;
        for (int i = 0; i < ring.Length; i++)
        {
            P2 a = ring[i], e = ring[(i + 1) % ring.Length] - a;
            double cross = d.Cross(e);
            if (Math.Abs(cross) < 1e-9) continue;
            double t = (a - camera.At).Cross(e) / cross, s = (a - camera.At).Cross(d) / cross;
            if (t <= 0 || s < 0 || s > 1) continue;
            (enter, leave) = (Math.Min(enter, t), Math.Max(leave, t));
            double z = camera.Z + ray.Z * t;
            if (z >= b.Base - 1 && z <= b.RoofAt(a + e * s) && t < best) best = t;
        }
        if (leave <= enter) return best < double.MaxValue ? best : null;
        const int Steps = 24;
        double previous = enter;
        for (int k = 1; k <= Steps && previous < best; k++)
        {
            double t = enter + (leave - enter) * k / Steps;
            var p = camera.At + d * t;
            if (camera.Z + ray.Z * t <= b.RoofAt(p) && camera.Z + ray.Z * previous > b.RoofAt(camera.At + d * previous) && b.Footprint.Contains(p)) { best = Math.Min(best, t); break; }
            previous = t;
        }
        return best < double.MaxValue ? best : null;
    }
}
