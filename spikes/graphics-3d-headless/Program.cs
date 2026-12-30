using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using GameEngine.Core;
using GameEngine.Core.Effects;
using GameEngine.Core.Systems;
using Graphics3DSpike;
using Headless3D;
using JoltPhysicsSharp;
using SkiaSharp;

if (SoftwareGpu.Restart(args) is { } exit) return exit;
if (args.FirstOrDefault() == "compare") { Compare(args[1], args[2]); return 0; }
string mode = args.FirstOrDefault() ?? "all", folder = args.ElementAtOrDefault(1) ?? "out";
Directory.CreateDirectory(folder);
long began = Stopwatch.GetTimestamp();
if (mode == "physics") { Physics(); return 0; }
if (mode == "again") { Again(); return 0; }
var gpu = new Gpu();
var renderer = new Renderer(gpu);
Console.WriteLine($"{gpu.AdapterName}: ready in {Since(began):0} ms, {Environment.ProcessorCount} processors");
if (mode is "all" or "sheet") foreach (string model in new[] { "plane", "house", "key" }) Sheet(Load(model), Path.Combine(folder, $"sheet-{model}.png"));
if (mode is "all" or "valley") Valley();
if (mode is "all" or "play") Play();
if (mode is "all" or "bench") Bench();
if (mode is "all") Physics();
return 0;

static double Since(long from) => Stopwatch.GetElapsedTime(from).TotalMilliseconds;
static Model Load(string name) => Model.Read(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "models", name + ".json")));

static SKBitmap Bitmap(Picture picture)
{
    var bitmap = new SKBitmap(new SKImageInfo(picture.Width, picture.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
    System.Runtime.InteropServices.Marshal.Copy(picture.Pixels, 0, bitmap.GetPixels(), picture.Pixels.Length);
    return bitmap;
}

static void Compare(string left, string right)
{
    foreach (string path in Directory.GetFiles(left, "*.png").Order())
    {
        using var a = SKBitmap.Decode(path);
        using var b = SKBitmap.Decode(Path.Combine(right, Path.GetFileName(path)));
        byte[] x = a.Bytes, y = b.Bytes;
        long sum = 0;
        int far = 0;
        for (int i = 0; i < x.Length; i += 4)
        {
            int worst = Math.Max(Math.Abs(x[i] - y[i]), Math.Max(Math.Abs(x[i + 1] - y[i + 1]), Math.Abs(x[i + 2] - y[i + 2])));
            sum += worst;
            if (worst > 8) far++;
        }
        Console.WriteLine($"{Path.GetFileName(path)}: mean difference {4.0 * sum / x.Length:0.00} of 255, {400.0 * far / x.Length:0.00} % of pixels differ by more than 8");
    }
}

static double Dark(Picture picture)
{
    int dark = 0;
    for (int i = 0; i < picture.Pixels.Length; i += 4) if (picture.Pixels[i] + picture.Pixels[i + 1] + picture.Pixels[i + 2] < 60) dark++;
    return 400.0 * dark / picture.Pixels.Length;
}

static void Save(SKBitmap bitmap, string path)
{
    using var file = File.Create(path);
    bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
}

// One picture, several labelled views.
static void Compose(IReadOnlyList<(string Label, Picture Picture)> views, int columns, string path)
{
    int w = views[0].Picture.Width, h = views[0].Picture.Height, rows = (views.Count + columns - 1) / columns;
    using var sheet = new SKBitmap(new SKImageInfo(w * columns, h * rows, SKColorType.Rgba8888, SKAlphaType.Opaque));
    using var canvas = new SKCanvas(sheet);
    using var font = new SKFont(SKTypeface.Default, 15);
    using var ink = new SKPaint { Color = SKColors.White, IsAntialias = true };
    using var back = new SKPaint { Color = new SKColor(0, 0, 0, 150) };
    for (int i = 0; i < views.Count; i++)
    {
        float x = i % columns * w, y = i / columns * h;
        using var one = Bitmap(views[i].Picture);
        canvas.DrawBitmap(one, x, y, SKSamplingOptions.Default);
        canvas.DrawRect(x, y, font.MeasureText(views[i].Label) + 12, 22, back);
        canvas.DrawText(views[i].Label, x + 6, y + 16, SKTextAlign.Left, font, ink);
    }
    canvas.Flush();
    Save(sheet, path);
}

void Sheet(Model model, string path)
{
    long start = Stopwatch.GetTimestamp();
    var size = model.Max - model.Min;
    var world = new World3D { Sky = Sky.Studio };
    world.Ground(MathF.Max(40, size.Length() * 8), "#aeb4ba");
    var thing = world.Place(model.Name, model, new Vector3(0, -MathF.Min(model.Min.Y, 0), 0));
    var person = new Model("person 1.75 m", [new Part("capsule", [0.5f, 1.45f, 0.5f], [0, 0.725f, 0], Color: "#4f79b8"), new Part("sphere", [0.3f, 0.32f, 0.3f], [0, 1.59f, 0], Color: "#e6b48f")]);
    world.Place("person", person, new Vector3(model.Max.X + 0.8f, 0, 0));
    var (min, max) = thing.Bounds();
    var middle = (min + max) / 2;
    float reach = MathF.Max(size.Length(), 1.2f) * 1.45f;
    Camera3D From(float x, float y, float z) => new(middle + Vector3.Normalize(new Vector3(x, y, z)) * reach, middle, 45);
    const int W = 320, H = 240;
    Picture Shot(Camera3D camera, Look look = Look.Lit) => renderer.Render(world, camera, W, H, look, shadowReach: reach * 2, depthReach: reach * 2);
    Compose(
    [
        ($"{model.Name} {size.X:0.##} x {size.Y:0.##} x {size.Z:0.##} m", Shot(From(-1, 0.7f, -1.2f))), ("front", Shot(From(0, 0.12f, -1))), ("right side", Shot(From(1, 0.12f, 0))),
        ("back", Shot(From(0, 0.12f, 1))), ("top", Shot(From(0, 1, 0.0001f))), ("faces: red is inside out", Shot(From(-1, 0.7f, -1.2f), Look.Faces))
    ], 3, path);
    Console.WriteLine($"{path}: {model.Triangles} triangles, 6 views in {Since(start):0} ms{(model.Findings.Count == 0 ? "" : "; " + string.Join(" ", model.Findings))}");
}

World3D BuildValley(out Thing plane)
{
    var world = new World3D { Sky = Sky.Clear, Fog = new Fog(110, 480) };
    float Height(float x, float z) => 14 * MathF.Sin(x * 0.017f) * MathF.Cos(z * 0.013f) + 26 * MathF.Min(1, x * x * 0.00006f) + 3 * MathF.Sin(z * 0.05f + x * 0.03f);
    world.Ground(900, "#7fae5c", 0, Height, 18);
    Model tree = Load("tree"), house = Load("house"), hoop = Load("hoop");
    var random = new Random(7);
    float Any(float span) => (random.NextSingle() - 0.5f) * span;
    void Stand(string name, Model model, float x, float z, float heading) => world.Place(name, model, new Vector3(x, world.GroundAt(x, z) - 0.4f, z), heading);
    for (int i = 0; i < 240; i++) Stand($"tree {i}", tree, Any(500), Any(700), Any(360));
    for (int i = 0; i < 34; i++) Stand($"house {i}", house, Any(260), Any(600), Any(360));
    for (int i = 0; i < 10; i++) world.Place($"ring {i + 1}", hoop, new Vector3(30 * MathF.Sin(i * 0.9f), 38 + 5 * MathF.Cos(i), 150 - i * 55), 20 * MathF.Cos(i), floats: true);
    plane = world.Place("plane", Load("plane"), new Vector3(2, 41, 212), floats: true);
    (plane.Roll, plane.Scale) = (-18, 1.6f);
    return world;
}

void Valley()
{
    long start = Stopwatch.GetTimestamp();
    var world = BuildValley(out var plane);
    var chase = new Camera3D(plane.At + new Vector3(0, 4, 13), plane.At + new Vector3(0, 1, -20));
    var top = new Camera3D(new Vector3(0, 620, 0), Vector3.Zero, 70);
    const int W = 480, H = 270;
    var haze = world.Fog;
    world.Fog = null;
    var above = renderer.Render(world, top, W, H, shadowReach: 700);
    world.Fog = haze;
    var named = renderer.Render(world, chase, W, H, Look.Things, depthReach: 400);
    Compose(
    [
        ("behind the plane", renderer.Render(world, chase, W, H)), ("top, without haze", above),
        ("things", named), ("depth, black at 400 m", renderer.Render(world, chase, W, H, Look.Depth, depthReach: 400))
    ], 2, Path.Combine(folder, "valley.png"));
    var seen = Enumerable.Range(0, W * H).GroupBy(i => (int)named.Data![i * 2]).Where(g => g.Key > 0).ToDictionary(g => world.Things[g.Key - 1].Name, g => (Pixels: g.Count(), Near: g.Min(i => named.Data![i * 2 + 1])));
    Console.WriteLine($"valley.png: {world.Things.Count} things, {named.Triangles:N0} triangles, {named.Draws} draws, 4 views in {Since(start):0} ms");
    Console.WriteLine("on screen: " + string.Join(", ", seen.Where(s => s.Key.StartsWith('r') || s.Key == "plane").Select(s => $"{s.Key} {s.Value.Pixels} px at {s.Value.Near:0} m")));
    foreach (string finding in world.Check().Take(6)) Console.WriteLine("  " + finding);

    var broken = new World3D();
    broken.Ground(20, "#888888");
    broken.Place("crate", new Model("crate", [new Part("mesh", [1, 1, 1], Points: [[0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1]], Faces: [[0, 1, 2], [0, 2, 3], [0, 3, 1], [1, 3, 2]])]), new Vector3(0, 1.4f, 0));
    broken.Place("rock", Load("key"), new Vector3(3, -4, 0));
    broken.Place("wall a", Load("wall"), new Vector3(6, 0, 0), solid: true);
    broken.Place("wall b", Load("wall"), new Vector3(7, 0, 0), solid: true);
    Console.WriteLine("planted mistakes:");
    foreach (string finding in broken.Check()) Console.WriteLine("  " + finding);
}

// The engine's own capture draws the frame; the 3D picture is one of its background layers.
void Play()
{
    double dark = 0;
    Scene3D.Painter = (world, canvas, size) =>
    {
        var scale = canvas.TotalMatrix;
        var drawn = renderer.Render(world, world.Camera, (int)MathF.Round(size.Width * scale.ScaleX), (int)MathF.Round(size.Height * scale.ScaleY));
        dark = Dark(drawn);
        using var picture = Bitmap(drawn);
        canvas.DrawBitmap(picture, SKRect.Create(size), SKSamplingOptions.Default);
    };
    var scene = new CourtyardScene();
    using var engine = new Engine(audioEnabled: false, assetSource: new FileAssetSource(AppContext.BaseDirectory));
    engine.SizeChanged(scene.VirtualWidth, scene.VirtualHeight);
    engine.ChangeScene(scene);
    engine.Tick(0);
    engine.NotifyFirstPresent();
    void Hold(GeKeys key, int ticks)
    {
        engine.Systems.Get<InputSystem>().KeyDown(key);
        for (int i = 0; i < ticks; i++) engine.Tick(1 / 60.0);
        engine.Systems.Get<InputSystem>().KeyUp(key);
    }
    void Shoot(string name)
    {
        long start = Stopwatch.GetTimestamp();
        File.WriteAllBytes(Path.Combine(folder, name), SceneCapture.Render(engine, 640, 360, 1 / 60.0));
        Console.WriteLine($"{name}: {scene.World.Things.Count} things, eye {scene.World.Camera.At}, {dark:0} % nearly black, one tick and one picture in {Since(start):0} ms");
    }
    Shoot("play-1.png");
    Hold(GeKeys.W, 80);
    Hold(GeKeys.A, 45);
    Hold(GeKeys.W, 80);
    Hold(GeKeys.D, 45);
    Hold(GeKeys.W, 110);
    Shoot("play-2.png");
    Hold(GeKeys.W, 40);
    Shoot("play-3.png");
}

// Starts over with a new device many times, as an app does when it loses one, and watches the memory.
void Again()
{
    var valley = BuildValley(out var plane);
    var chase = new Camera3D(plane.At + new Vector3(0, 4, 13), plane.At + new Vector3(0, 1, -20));
    for (int i = 0; i <= 120; i++)
    {
        var one = new Gpu();
        using (var drawing = new Renderer(one, 1, 256)) drawing.Render(valley, chase, 160, 90);
        one.Destroy();
        Lifetime.Free(one);
        if (i % 20 != 0) continue;
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        Console.WriteLine($"{i} new devices: {Process.GetCurrentProcess().WorkingSet64 >> 20} MB, {WebGpuSharp.WebGpuSafeHandle.GetTotalActiveHandles()} objects");
    }
}

void Bench()
{
    var valley = BuildValley(out var plane);
    var chase = new Camera3D(plane.At + new Vector3(0, 4, 13), plane.At + new Vector3(0, 1, -20));
    foreach (var (w, h) in new[] { (320, 240), (640, 360), (1280, 720) })
        foreach (var look in new[] { Look.Lit, Look.Things })
        {
            var times = new List<double>();
            for (int i = 0; i < 12; i++) { long start = Stopwatch.GetTimestamp(); renderer.Render(valley, chase, w, h, look); times.Add(Since(start)); }
            times.Sort();
            Console.WriteLine($"bench {w}x{h} {look}: median {times[6].ToString("0", CultureInfo.InvariantCulture)} ms, slowest {times[^1]:0} ms");
        }
    var tree = Load("tree");
    var random = new Random(1);
    for (int i = 0; i < 20000; i++) valley.Place("tree", tree, new Vector3((random.NextSingle() - 0.5f) * 800, 0, (random.NextSingle() - 0.5f) * 800));
    for (int i = 0; i < 4; i++)
    {
        long start = Stopwatch.GetTimestamp();
        var picture = renderer.Render(valley, chase, 640, 360);
        Console.WriteLine($"bench 640x360 with {picture.Triangles:N0} triangles: {Since(start):0} ms");
    }
    Console.WriteLine($"memory {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MB at most");
}

void Physics()
{
    if (!Foundation.Init(false)) throw new InvalidOperationException("Jolt did not start.");
    ObjectLayer still = 0, moving = 1;
    BroadPhaseLayer stillPhase = 0, movingPhase = 1;
    var pairs = new ObjectLayerPairFilterTable(2);
    pairs.EnableCollision(still, moving);
    pairs.EnableCollision(moving, moving);
    var phases = new BroadPhaseLayerInterfaceTable(2, 2);
    phases.MapObjectToBroadPhaseLayer(still, stillPhase);
    phases.MapObjectToBroadPhaseLayer(moving, movingPhase);
    string Run()
    {
        using var system = new JoltPhysicsSharp.PhysicsSystem(new PhysicsSystemSettings { MaxBodies = 1024, MaxBodyPairs = 1024, MaxContactConstraints = 1024, ObjectLayerPairFilter = pairs, BroadPhaseLayerInterface = phases, ObjectVsBroadPhaseLayerFilter = new ObjectVsBroadPhaseLayerFilterTable(phases, 2, pairs, 2) });
        using var scratch = TempAllocator.CreateDefault();
        using var jobs = new JobSystemThreadPool();
        var bodies = system.BodyInterface;
        using var floor = new BodyCreationSettings(new BoxShape(new Vector3(50, 1, 50)), new Vector3(0, -1, 0), Quaternion.Identity, MotionType.Static, still);
        bodies.CreateAndAddBody(floor, Activation.DontActivate);
        var boxes = Enumerable.Range(0, 200).Select(i =>
        {
            using var box = new BodyCreationSettings(new BoxShape(new Vector3(0.5f)), new Vector3(i % 5 * 1.02f, 0.6f + i / 5 * 1.05f, i % 3 * 0.3f), Quaternion.Identity, MotionType.Dynamic, moving);
            return bodies.CreateAndAddBody(box, Activation.Activate);
        }).ToArray();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < 300; i++) system.Update(1 / 60f, 1, scratch, jobs);
        double spent = Since(start) / 300;
        var hash = new HashCode();
        foreach (var box in boxes) hash.Add(bodies.GetPosition(box));
        var total = boxes.Aggregate(Vector3.Zero, (sum, box) => sum + bodies.GetPosition(box));
        Console.WriteLine($"physics: 200 boxes, {spent:0.00} ms a tick, sum of positions {total.X:R} {total.Y:R} {total.Z:R}");
        return $"{total.X:R} {total.Y:R} {total.Z:R}";
    }
    Console.WriteLine(Run() == Run() ? "physics: two runs ended the same" : "physics: two runs differ");
}
