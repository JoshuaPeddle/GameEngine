using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using GameEngine.Runner.Avalonia;
using Graphics3DSpike;
using SkiaSharp;
using WebGpuSharp;

string mode = args.FirstOrDefault() ?? "window";
string Option(string name, string fallback) => Array.IndexOf(args, "--" + name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
int Number(string name, int fallback) => int.Parse(Option(name, fallback.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);

var gpu = new Gpu();
Console.Error.WriteLine($"{gpu.AdapterName}, surface sharing {gpu.CanShareSurfaces}, timestamps {gpu.HasTimestamps}");
string model = Path.Combine(AppContext.BaseDirectory, "assets", "ToyCar.glb");
if (!File.Exists(model)) { Console.Error.WriteLine("Run fetch-assets.sh first."); return 1; }
double east = Number("east", 5000) * 1000.0;
var origin = new Double3(east, 0, 0);
int width = Number("width", 1920), height = Number("height", 1080);
var renderer = new Renderer(gpu, TextureFormat.BGRA8Unorm, model, (uint)Number("msaa", 4)) { Origin = origin };
Console.Error.WriteLine($"Loaded in {renderer.LoadMilliseconds:0} ms, {renderer.Trees} trees, world origin {east / 1000:0} km east");

Camera Pick(string name, float time) => name switch
{
    "chase" => Drive.Chase(origin, renderer),
    "aerial" => Drive.Aerial(origin, renderer),
    "orbit" => Drive.Orbit(origin, renderer, time),
    _ => Drive.Hero(origin, renderer)
};

switch (mode)
{
    case "shot": Shot(Option("out", "shot.png")); break;
    case "bench": Bench(); break;
    case "precision": Precision(Option("out", ".")); break;
    case "record": Record(); break;
    case "compose": Compose(Option("out", "compose.png")); break;
    case "share": Share(Option("out", "share.png")); break;
    case "window": return Window();
    default: Console.Error.WriteLine("Modes: window, shot, bench, precision, share, compose, record"); return 2;
}
gpu.ThrowOnError();
return 0;

Texture Target() => gpu.Texture(width, height, TextureFormat.BGRA8Unorm, TextureUsage.RenderAttachment | TextureUsage.CopySrc);

byte[] Capture(Texture target, TextureView view, Camera camera, float time)
{
    renderer.Render(view, width, height, camera, time);
    return gpu.ReadTexture(target, width, height, 4);
}

void Save(byte[] pixels, string path)
{
    using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
    System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
    using var file = File.Create(path);
    bitmap.Encode(file, path.EndsWith(".jpg", StringComparison.Ordinal) ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 90);
}

void Shot(string path)
{
    var target = Target();
    float time = Number("time", 0);
    Drive.PlaceCars(renderer, time);
    Save(Capture(target, target.CreateView(), Pick(Option("camera", "hero"), Number("progress", 0) / 100f), time), path);
    Console.WriteLine($"{path}: {renderer.Triangles:N0} triangles, {renderer.DrawCalls} draws");
}

void Bench()
{
    int frames = Number("frames", 300);
    foreach (string size in Option("sizes", "1920x1080,2560x1664,3840x2160").Split(','))
    {
        (width, height) = (int.Parse(size.Split('x')[0], CultureInfo.InvariantCulture), int.Parse(size.Split('x')[1], CultureInfo.InvariantCulture));
        var target = Target();
        var view = target.CreateView();
        foreach (string name in Option("cameras", "hero,chase,aerial").Split(','))
        {
            var times = new List<PassTimes>();
            var encode = new List<double>();
            for (int i = 0; i < frames + 30; i++)
            {
                float time = i / 60f;
                Drive.PlaceCars(renderer, time);
                long began = Stopwatch.GetTimestamp();
                renderer.Render(view, width, height, Pick(name, 0), time, measure: true);
                double cpu = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                var pass = renderer.ReadTimes();
                if (i < 30) continue;
                times.Add(pass);
                encode.Add(cpu);
            }
            double P(IEnumerable<double> values, double p) { var sorted = values.Order().ToArray(); return sorted[(int)((sorted.Length - 1) * p)]; }
            Console.WriteLine($"{size} {name}: GPU median {P(times.Select(t => t.Total), .5):0.00} ms, p95 {P(times.Select(t => t.Total), .95):0.00}, p99 {P(times.Select(t => t.Total), .99):0.00} " +
                $"(sky {P(times.Select(t => t.Sky), .5):0.00}, shadow {P(times.Select(t => t.Shadow), .5):0.00}, main {P(times.Select(t => t.Main), .5):0.00}, post {P(times.Select(t => t.Post), .5):0.00}); " +
                $"CPU encode median {P(encode, .5):0.00} ms, p99 {P(encode, .99):0.00}; {renderer.Triangles:N0} triangles, {renderer.DrawCalls} draws");
        }
        target.Destroy();
    }
    Console.WriteLine($"Process memory {Process.GetCurrentProcess().WorkingSet64 / 1048576} MB");
}

// Repeats the vertex shader's 32-bit arithmetic with the car and camera moved away from the content origin,
// and compares each projected point with the same sum in 64-bit.
void Precision(string folder)
{
    Drive.PlaceCars(renderer, 0);
    var camera = Drive.Hero(new Double3(0, 0, 0), renderer);
    var car = renderer.Cars[0];
    float scale = height / 2f / MathF.Tan(camera.FieldOfView / 2);
    var forward = System.Numerics.Vector3.Normalize(camera.Direction);
    var random = new Random(1);
    var points = Enumerable.Range(0, 20000).Select(_ => new System.Numerics.Vector3((float)(random.NextDouble() - 0.5) * 2, (float)random.NextDouble() * 1.3f, (float)(random.NextDouble() - 0.5) * 4.3f)).ToArray();
    foreach (double km in new[] { 0.0, 1, 4, 20, 50, 100, 1000, 5000 })
    {
        double worst = 0, sum = 0;
        double shift = km * 1000 + 0.123;
        float carX = (float)(car.X + shift), eyeX = (float)(camera.Position.X + shift);
        foreach (var p in points)
        {
            float shaderX = (carX + p.X) - eyeX;
            double exactX = car.X + (double)p.X - camera.Position.X;
            float depth = MathF.Max(0.5f, System.Numerics.Vector3.Dot(new System.Numerics.Vector3((float)exactX, car.Y + p.Y - (float)camera.Position.Y, car.Z + p.Z - (float)camera.Position.Z), forward));
            double pixels = Math.Abs(shaderX - exactX) * scale / depth;
            worst = Math.Max(worst, pixels);
            sum += pixels * pixels;
        }
        Console.WriteLine($"Car and camera {km:0} km from the content origin: error up to {worst:0.00} px, RMS {Math.Sqrt(sum / points.Length):0.00} px at {width}x{height}");
    }
    var target = Target();
    var view = target.CreateView();
    byte[] At(double metres, bool naive)
    {
        origin = new Double3(metres, 0, 0);
        (renderer.Origin, renderer.NaivePrecision) = (origin, naive);
        Drive.PlaceCars(renderer, 0);
        return Capture(target, view, Pick("hero", 0), 0);
    }
    Save(At(5_000_000, false), Path.Combine(folder, "precision-relative.jpg"));
    Save(At(5_000_000, true), Path.Combine(folder, "precision-naive.jpg"));
}

void Record()
{
    int fps = Number("fps", 30), seconds = Number("seconds", 20);
    var target = Target();
    var view = target.CreateView();
    using var output = Console.OpenStandardOutput();
    using var compositor = Array.IndexOf(args, "--hud") >= 0 ? new OffscreenCompositor(gpu, width, height, $"{east / 1000:0} km from the world origin") : null;
    var pixels = new byte[width * height * 4];
    for (int i = 0; i < fps * seconds; i++)
    {
        float time = (float)i / fps, progress = time / seconds;
        Drive.PlaceCars(renderer, time);
        var camera = Pick(Option("camera", "orbit"), progress);
        if (compositor is null) { output.Write(Capture(target, view, camera, time)); continue; }
        compositor.Frame(shared => renderer.Render(shared, width, height, camera, time), 1.0 / fps);
        compositor.Read(pixels);
        output.Write(pixels);
    }
}

void Compose(string path)
{
    int frames = Number("frames", 600);
    using var compositor = new OffscreenCompositor(gpu, width, height, $"{width}x{height}, {east / 1000:0} km from the world origin");
    var intervals = new List<double>();
    long last = 0;
    for (int i = 0; i < frames; i++)
    {
        float time = i / 60f;
        Drive.PlaceCars(renderer, time);
        compositor.Frame(shared => renderer.Render(shared, width, height, Drive.Chase(origin, renderer), time), 1 / 60.0);
        if (i % 3 == 2) compositor.Finish();
        long now = Stopwatch.GetTimestamp();
        if (i % 3 == 2) { if (i > 60) intervals.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds / 3); last = now; }
    }
    intervals.Sort();
    Console.WriteLine($"{width}x{height} 3D, shared surface and 2D scene composed by Skia: median {intervals[intervals.Count / 2]:0.00} ms a frame, p95 {intervals[(int)(intervals.Count * .95)]:0.00}, max {intervals[^1]:0.00} (three-frame averages, not display synchronised)");
    var pixels = new byte[width * height * 4];
    compositor.Read(pixels);
    Save(pixels, path);
}

void Share(string path)
{
    Drive.PlaceCars(renderer, 0);
    nint surface = Apple.CreateSurface(width, height), sharedEvent = Apple.CreateSharedEvent();
    nint memory = DawnNative.ImportSurface(gpu.Device, surface), fence = DawnNative.ImportEvent(gpu.Device, sharedEvent);
    var texture = DawnNative.CreateTexture(memory);
    var view = texture.CreateView();
    for (ulong frame = 1; frame <= 5; frame++)
    {
        DawnNative.Begin(memory, texture, fence, frame - 1, frame > 1);
        renderer.Render(view, width, height, Pick("hero", 0), 0);
        var (rendered, value) = DawnNative.End(memory, texture);
        if (!Apple.Wait(rendered, value, 2000)) throw new TimeoutException("The renderer never signalled its fence.");
        Console.WriteLine($"Frame {frame}: Dawn signalled value {value}");
        Apple.Signal(sharedEvent, frame);
    }
    byte[] shared = Apple.ReadSurface(surface, width, height);
    var target = Target();
    byte[] direct = Capture(target, target.CreateView(), Pick("hero", 0), 0);
    Console.WriteLine($"Shared surface matches a direct render: {shared.AsSpan().SequenceEqual(direct)}");
    Save(shared, path);
}

int Window()
{
    Spike.Options = (gpu, renderer, origin, Number("seconds", 12), Option("out", ""));
    AppBuilder.Configure<Spike>().UsePlatformDetect().LogToTrace().StartWithClassicDesktopLifetime([]);
    return Spike.ExitCode;
}

internal sealed class Spike : Application
{
    public static (Gpu Gpu, Renderer Renderer, Double3 Origin, int Seconds, string Snapshot) Options;
    public static int ExitCode;

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        var view = new Scene3DView(Options.Gpu, Options.Renderer, Options.Origin);
        var game = new GameView { AudioEnabled = false, SceneFactory = () => new Hud(() => view.Status), DrawBoundary = (canvas, begin) => { if (begin) canvas.SaveLayer(); else canvas.Restore(); } };
        var root = new Grid { Children = { view, game } };
        desktop.MainWindow = new Avalonia.Controls.Window { Title = "GameEngine 3D spike", Width = 1280, Height = 800, Content = root };
        game.AttachedToVisualTree += (_, _) => GameView.Current?.Post(engine => { engine.RenderOptions.DrawFps = false; engine.RenderOptions.Effects = Hud.Transparent; });
        if (Options.Seconds > 0) DispatcherTimer.RunOnce(async () =>
        {
            Report(view);
            if (Options.Snapshot.Length > 0)
            {
                var visual = ElementComposition.GetElementVisual(root)!;
                var bitmap = await visual.Compositor.CreateCompositionVisualSnapshot(visual, 2);
                bitmap.Save(Options.Snapshot, PngBitmapEncoderOptions.Default);
            }
            desktop.Shutdown();
        }, TimeSpan.FromSeconds(Options.Seconds));
        base.OnFrameworkInitializationCompleted();
    }

    private static void Report(Scene3DView view)
    {
        if (view.Failure is not null || view.Intervals.Count < 200) { ExitCode = 1; Console.WriteLine("The window did not render."); return; }
        double[] intervals = view.Intervals.Skip(60).Order().ToArray(), cpu = view.CpuTimes.Skip(60).Order().ToArray();
        double P(double[] values, double p) => values[(int)((values.Length - 1) * p)];
        Console.WriteLine($"Window {view.PixelSize.Width}x{view.PixelSize.Height}: {intervals.Length} frames, interval mean {intervals.Average():0.00} ms, median {P(intervals, .5):0.00}, p95 {P(intervals, .95):0.00}, p99 {P(intervals, .99):0.00}, max {intervals[^1]:0.00}; " +
            $"UI thread work median {P(cpu, .5):0.00} ms, p99 {P(cpu, .99):0.00}; {view.Skipped} frames skipped for want of a free image");
    }
}
