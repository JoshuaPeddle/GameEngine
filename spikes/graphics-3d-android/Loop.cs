using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using GameEngine.Core;
using GameEngine.Core.Systems;
using Graphics3DSpike;
using Headless3D;
using SkiaSharp;
using WebGpuSharp;
using WebGpuSharp.FFI;
using WebGpuSharp.Marshalling;
using Texture = WebGpuSharp.Texture;

namespace Proof3D;

public sealed record Settings(float Scale = 1, float LayerScale = 1, uint Samples = 4, int Shadow = 1024);

// One thread, one loop: wait for the screen, tick the engine, paint 2D and record 3D from that same tick, show both at once.
public sealed class Loop
{
    private readonly Engine _engine;
    private readonly ProofScene _scene;
    private readonly Action<string> _log;
    private readonly Dictionary<string, List<double>> _steps = [];
    private readonly List<double> _intervals = [];
    private Gpu? _gpu;
    private Renderer? _renderer;
    private TextureFormat _format;
    private LayerSheet? _sheet;
    private RenderSnapshot? _snapshot;
    private readonly Action<SKCanvas> _paint;
    private (int Width, int Height) _size;
    private volatile bool _running, _lost;
    private volatile string? _wanted;
    private Settings _settings = new();
    private Thread? _thread;
    private long _asked;

    public Loop(IAssetSource assets, Action<string> log)
    {
        _log = log;
        _engine = new Engine(audioEnabled: false, assetSource: assets);
        _scene = new ProofScene();
        _scene.Tapped += tap => log("TAP " + tap);
        _engine.ChangeScene(_scene);
        _paint = canvas => _engine.Systems.Get<RenderSystem>().DrawEntitiesToCanvas(canvas, _snapshot!, new SKRect(0, 0, _sheet!.Width, _sheet.Height));
        _engine.LifecycleChanged += change => log($"LIFE {change} at tick {_scene.Ticks}");
    }

    public Engine Engine => _engine;

    public void Do(string what) => _wanted = what;

    // Measures how long it takes from here until the next picture is handed to the screen.
    public void Expect() => _asked = Stopwatch.GetTimestamp();

    public void Begin(nint window, int width, int height, Action release)
    {
        End();
        _running = true;
        _thread = new Thread(() =>
        {
            try { while (_running && Run(window, width, height)) { } }
            catch (Exception problem) { _log("FAULT " + problem); }
            finally { release(); }
        }) { Name = "frames" };
        _thread.Start();
    }

    public void End()
    {
        _running = false;
        _thread?.Join();
        _thread = null;
    }

    private static unsafe Surface MakeSurface(Instance instance, nint window)
    {
        var source = new SurfaceSourceAndroidNativeWindowFFI { Chain = new ChainedStruct { SType = SType.SurfaceSourceAndroidNativeWindow }, Window = (void*)window };
        return instance.CreateSurface(new SurfaceDescriptor(ref source)) ?? throw new InvalidOperationException("Vulkan could not use this screen.");
    }

    [StructLayout(LayoutKind.Sequential)] private unsafe struct Text { public byte* Data; public nuint Length; }
    [DllImport("webgpu_dawn")] private static extern void wgpuDeviceForceLoss(nuint device, int reason, Text message);
    [DllImport("webgpu_dawn")] private static extern void wgpuDeviceDestroy(nuint device);

    // Returns true to go again with a new device.
    private unsafe bool Run(nint window, int width, int height)
    {
        long began = Stopwatch.GetTimestamp();
        Surface? surface = null;
        bool fresh = _gpu is null;
        if (_gpu is null)
        {
            _lost = false;
            _gpu = new Gpu(instance => surface = MakeSurface(instance, window));
            _gpu.Lost += _ => _lost = true;
            _format = surface!.GetCapabilities(_gpu.Adapter)!.Formats[0];
        }
        else surface = MakeSurface(_gpu.Instance, window);
        var gpu = _gpu;
        surface.Configure(new SurfaceConfiguration { Device = gpu.Device, Format = _format, Usage = TextureUsage.RenderAttachment, Width = (uint)width, Height = (uint)height, PresentMode = PresentMode.Fifo });
        _renderer ??= new Renderer(gpu, _settings.Samples, _settings.Shadow, _format);
        _size = default;
        _log($"READY {gpu.AdapterName}, {_format}, {width}x{height}, {(fresh ? "new" : "kept")} device in {Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms, tick {_scene.Ticks}, objects {WebGpuSafeHandle.GetTotalActiveHandles()}");
        long last = Stopwatch.GetTimestamp(), report = last;
        try
        {
            while (_running)
            {
                if (_wanted is { } wanted) { _wanted = null; Obey(wanted); }
                var current = surface.GetCurrentTexture();
                if (_lost) { _log("LOST"); break; }
                if (current.Texture is null || current.Status is SurfaceGetCurrentTextureStatus.Outdated or SurfaceGetCurrentTextureStatus.Lost)
                {
                    if (current.Texture is not null) Lifetime.Free(current.Texture);
                    Thread.Sleep(4);
                    continue;
                }
                long now = Stopwatch.GetTimestamp();
                double interval = Stopwatch.GetElapsedTime(last, now).TotalSeconds;
                last = now;
                Frame(current.Texture, width, height, interval);
                surface.Present();
                Lifetime.Free(current.Texture);
                _engine.NotifyFirstPresent();
                if (_asked != 0) { _log($"SHOWN {Stopwatch.GetElapsedTime(_asked).TotalMilliseconds:0} ms after asking, tick {_scene.Ticks}"); _asked = 0; }
                _intervals.Add(interval * 1000);
                if (Stopwatch.GetElapsedTime(report).TotalSeconds < 10) continue;
                report = Stopwatch.GetTimestamp();
                Report();
            }
        }
        finally
        {
            if (!_lost) gpu.Queue.OnSubmittedWorkSync();
            surface.Unconfigure();
            Lifetime.Free(surface);
            _intervals.Clear();
            foreach (var list in _steps.Values) list.Clear();
            if (_lost)
            {
                _sheet?.Dispose();
                _sheet = null;
                _renderer!.Dispose();
                wgpuDeviceDestroy((nuint)WebGPUMarshal.GetHandle(gpu.Device));
                (_renderer, _gpu) = (null, null);
                Expect();
            }
        }
        return _lost;
    }

    private void Frame(Texture screen, int width, int height, double interval)
    {
        var renderer = _renderer!;
        long at = Stopwatch.GetTimestamp(), start = at;
        void Step(string name)
        {
            long now = Stopwatch.GetTimestamp();
            if (!_steps.TryGetValue(name, out var list)) _steps[name] = list = [];
            list.Add((now - at) * 1000.0 / Stopwatch.Frequency);
            at = now;
        }

        int w = (int)(width * _settings.LayerScale), h = (int)(height * _settings.LayerScale);
        if ((width, height) != _size || _sheet is null || _sheet.Width != w)
        {
            _size = (width, height);
            _scene.Aspect = (float)width / height;
            _engine.SizeChanged(width, height);
            _gpu!.Queue.OnSubmittedWorkSync();
            _sheet?.Dispose();
            _sheet = new LayerSheet(_gpu, renderer, w, h);
        }
        int ticks = Math.Clamp((int)Math.Round(interval * 60), 1, 4);
        for (int i = 0; i < ticks; i++) _engine.Tick(1 / 60.0);
        Step("tick");

        // The snapshot does not change, so 2D is painted beside the recording of 3D and still belongs to this tick.
        _snapshot = _engine.GetRenderSnapshot();
        _sheet.Start(_paint);
        Step("start 2D");

        renderer.Layer = _sheet.Front;
        var view = screen.CreateView();
        var encoder = _gpu!.Device.CreateCommandEncoder();
        renderer.Draw(encoder, _scene.World, _scene.World.Camera, view, width, height, _settings.Scale);
        Step("record 3D");
        _sheet.Wait();
        _engine.ReleaseRenderSnapshot();
        Step("wait for 2D");
        _sheet.Lend();
        Step("lend 2D");
        _gpu.Submit(encoder);
        _sheet.TakeBack();
        Lifetime.Free(view);
        Step("submit");
        void Note(string name, double value)
        {
            if (!_steps.TryGetValue(name, out var list)) _steps[name] = list = [];
            list.Add(value);
        }
        Note("(beside: paint", _sheet.PaintMilliseconds);
        Note("lock and unlock)", _sheet.LockMilliseconds);
        if (!_steps.TryGetValue("all", out var all)) _steps["all"] = all = [];
        all.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        if (_engine.Fault is { } fault) throw new InvalidOperationException(fault.ToString());
        lock (_gpu.Errors) if (!_lost && _gpu.Errors.Count > 0) throw new InvalidOperationException(_gpu.Errors[0]);
    }

    private static double At(List<double> sorted, double part) => sorted.Count == 0 ? 0 : sorted[(int)((sorted.Count - 1) * part)];

    private void Report()
    {
        _intervals.Sort();
        int late = _intervals.Count(i => i > 25);
        string N(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
        _log($"FRAMES {_intervals.Count} at scale {_settings.Scale}, layer {_settings.LayerScale}: interval median {N(At(_intervals, 0.5))}, p95 {N(At(_intervals, 0.95))}, p99 {N(At(_intervals, 0.99))}, max {N(At(_intervals, 1))} ms, late {late}; {_renderer!.Triangles} triangles, {_renderer.Draws} draws, objects {WebGpuSafeHandle.GetTotalActiveHandles()}, managed {GC.GetTotalMemory(false) >> 20} MB, collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}, tick {_scene.Ticks}");
        _log("STEPS median/p99 ms: " + string.Join(", ", _steps.Select(s => { s.Value.Sort(); return $"{s.Key} {N(At(s.Value, 0.5))}/{N(At(s.Value, 0.99))}"; })));
        _intervals.Clear();
        foreach (var list in _steps.Values) list.Clear();
    }

    private unsafe void Obey(string wanted)
    {
        string[] words = wanted.Split('=');
        float Value() => float.Parse(words[1], CultureInfo.InvariantCulture);
        _log($"DO {wanted} at tick {_scene.Ticks}");
        switch (words[0])
        {
            case "loss": Expect(); wgpuDeviceForceLoss((nuint)WebGPUMarshal.GetHandle(_gpu!.Device), 1, default); break;
            case "scale": _settings = _settings with { Scale = Value() }; break;
            case "layer": _settings = _settings with { LayerScale = Value() }; break;
            case "marks": foreach (var (in3D, in2D) in _scene.MarkPlaces()) _log($"MARK 3D {in3D.X:0.0000} {in3D.Y:0.0000} 2D {in2D.X:0.0000} {in2D.Y:0.0000} aspect {_scene.Aspect:0.0000}"); break;
            case "pause": _engine.SetRunning(false); break;
            case "resume": _engine.SetRunning(true); break;
            case "collect": GC.Collect(2, GCCollectionMode.Aggressive, true, true); GC.WaitForPendingFinalizers(); GC.Collect(2, GCCollectionMode.Aggressive, true, true); break;
            default: _log("Unknown: " + wanted); break;
        }
    }
}
