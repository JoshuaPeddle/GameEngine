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

public sealed record Settings(float Scale = 1, float LayerScale = 1, uint Samples = 4, int Shadow = 1024, bool Early = true, bool Hint = true, bool TwoD = true, bool Skip = false, bool Shared = true);

// One thread, one loop: wait for the screen, tick the engine, paint 2D and record 3D from that same tick, show both at once.
public sealed class Loop
{
    private readonly Engine _engine;
    private readonly ProofScene _scene;
    private readonly Action<string> _log;
    private readonly Dictionary<string, List<double>> _steps = [];
    private readonly List<double> _intervals = [];
    private Gpu? _gpu;
    private Extent? _extent;
    private Renderer? _renderer;
    private TextureFormat _format;
    private LayerSheet? _sheet;
    private RenderSnapshot? _snapshot;
    private readonly Action<SKCanvas> _paint;
    private (int Width, int Height) _size;
    private volatile bool _running, _lost;
    private volatile string? _wanted;
    private volatile Extent? _resized;
    private Settings _settings = new();
    private Thread? _thread;
    private long _asked, _at;
    private bool _ready, _painting;
    private int _picture, _painted;
    private double _waited;
    private readonly List<double> _counted = [];
    private int _loseAt, _failAt;
    private long _touch, _touched;
    private int _skipped;
    private double _interval;
    private Hint? _hint;

    public Loop(IAssetSource assets, Action<string> log)
    {
        _log = log;
        _engine = new Engine(audioEnabled: false, assetSource: assets);
        _scene = new ProofScene();
        _scene.Tapped += tap => { log("TAP " + tap); _touched = Interlocked.Exchange(ref _touch, 0); };
        _engine.ChangeScene(_scene);
        _paint = canvas => _engine.Systems.Get<RenderSystem>().DrawEntitiesToCanvas(canvas, _snapshot!, new SKRect(0, 0, _sheet!.Width, _sheet.Height));
        _engine.LifecycleChanged += change => log($"LIFE {change} at tick {_scene.Ticks}");
    }

    public Engine Engine => _engine;
    public event Action? GaveUp;

    public void Do(string what) => _wanted = what;

    // Measures how long it takes from here until the next picture is handed to the screen.
    public void Expect() => _asked = Stopwatch.GetTimestamp();

    public void Begin(nint window, int width, int height, Action release)
    {
        End();
        _running = true;
        _resized = new Extent(width, height);
        _thread = new Thread(() =>
        {
            try
            {
                int failures = 0;
                while (_running)
                {
                    long began = Stopwatch.GetTimestamp();
                    try
                    {
                        if (!Run(window)) break;
                        continue;
                    }
                    catch (Exception problem) { _log("FAULT " + problem); }
                    // Anything unexpected gets a new start on a new device, but a fault that keeps coming back is told, not looped.
                    failures = Stopwatch.GetElapsedTime(began).TotalSeconds > 10 ? 1 : failures + 1;
                    if (failures > 2 || _engine.IsFaulted) { _log("GIVING UP"); GaveUp?.Invoke(); break; }
                }
            }
            finally { release(); }
        }) { Name = "frames" };
        _thread.Start();
    }

    // A turned screen keeps its window, and a window can hold only one GPU surface, so only the size changes.
    public bool Showing => _thread is { IsAlive: true };

    public void Resize(int width, int height)
    {
        _resized = new Extent(width, height);
        Expect();
    }

    private sealed record Extent(int Width, int Height);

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
    private bool Run(nint window)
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
        int width = 0, height = 0;
        void Fit(Extent size)
        {
            Discard();
            (width, height) = (size.Width, size.Height);
            surface.Configure(new SurfaceConfiguration { Device = gpu.Device, Format = _format, Usage = TextureUsage.RenderAttachment, Width = (uint)width, Height = (uint)height, PresentMode = PresentMode.Fifo });
            _log($"SIZE {width}x{height}");
        }
        Fit(_resized ?? _extent!);
        (_extent, _resized) = (new Extent(width, height), null);
        _renderer ??= new Renderer(gpu, _settings.Samples, _settings.Shadow, _format);
        _size = default;
        _log($"READY {gpu.AdapterName}, {_format}, {width}x{height}, {(fresh ? "new" : "kept")} device in {Stopwatch.GetElapsedTime(began).TotalMilliseconds:0} ms, tick {_scene.Ticks}, objects {WebGpuSafeHandle.GetTotalActiveHandles()}");
        long last = Stopwatch.GetTimestamp(), report = last;
        try
        {
            while (_running)
            {
                if (_wanted is { } wanted) { _wanted = null; Obey(wanted); }
                if (_resized is { } resized) { (_extent, _resized) = (resized, null); Fit(resized); }
                _at = Stopwatch.GetTimestamp();
                if (_settings.Early && !_ready) Prepare(width, height);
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
                if (_touched != 0) { _log($"TOUCH at {_touched} handed over at {Java.Lang.JavaSystem.NanoTime()} tick {_scene.Ticks}"); _touched = 0; }
                Lifetime.Free(current.Texture);
                _engine.NotifyFirstPresent();
                if (_asked != 0) { _log($"SHOWN {Stopwatch.GetElapsedTime(_asked).TotalMilliseconds:0} ms after asking, tick {_scene.Ticks}"); _asked = 0; }
                _intervals.Add(interval * 1000);
                _counted.Add(interval * 1000);
                if (Stopwatch.GetElapsedTime(report).TotalSeconds < 10) continue;
                report = Stopwatch.GetTimestamp();
                Report();
            }
        }
        // A device can be lost inside any call, and the news of it may come a moment after the call has failed.
        catch (InvalidOperationException) when (SpinWait.SpinUntil(() => _lost, 200)) { _log("LOST in a frame"); }
        catch { _lost = true; throw; }
        finally
        {
            try { Discard(); }
            catch (InvalidOperationException problem) when (_lost) { _log("DROPPED " + problem.Message); }
            (_loseAt, _failAt) = (0, 0);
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
                Destroy(gpu.Device);
                (_renderer, _gpu) = (null, null);
                if (_asked == 0) Expect();
            }
        }
        return _lost;
    }

    private static void Destroy(Device device) => wgpuDeviceDestroy((nuint)WebGPUMarshal.GetHandle(device));

    // Drops a frame that was prepared and will not be shown.
    private void Discard()
    {
        Settle();
        _ready = false;
    }

    // Waits for a picture that is still being painted and will not be shown.
    private void Settle()
    {
        if (!_painting) return;
        (_painting, _painted) = (false, 0);
        try { _sheet!.Wait(); }
        finally { _engine.ReleaseRenderSnapshot(); }
    }

    // What the 2D layer would look like, as one number.
    private static int Look(RenderSnapshot snapshot)
    {
        var look = new HashCode();
        look.Add(snapshot.ActiveCamera);
        foreach (ref readonly var entry in snapshot.Entries)
        {
            look.Add(entry.Layer);
            look.Add(entry.Transform.Position);
            look.Add(entry.Transform.Scale);
            look.Add(entry.Transform.Rotation);
            if (entry.Animation is { } animation) { look.Add(animation.Texture); look.Add(animation.SourceRect); look.Add(animation.ShouldDraw); }
            if (entry.Text is { } text) { look.Add(text.Text); look.Add(text.Size); look.Add(text.Paint.Color); look.Add(text.ShouldDraw); }
        }
        return look.ToHashCode() | 1;
    }

    private void Step(string name)
    {
        long now = Stopwatch.GetTimestamp();
        Note(name, (now - _at) * 1000.0 / Stopwatch.Frequency);
        _at = now;
    }

    private void Note(string name, double value)
    {
        if (!_steps.TryGetValue(name, out var list)) _steps[name] = list = [];
        list.Add(value);
    }

    // Moves the game on and starts painting its 2D layer. Both layers of the coming frame belong to this tick.
    private void Prepare(int width, int height)
    {
        int w = (int)(width * _settings.LayerScale), h = (int)(height * _settings.LayerScale);
        Settle();
        if ((width, height) != _size || _sheet is null || _sheet.Width != w || _sheet.Shared != (_settings.Shared && _gpu!.CanShareBuffers))
        {
            _size = (width, height);
            _scene.Aspect = (float)width / height;
            _engine.SizeChanged(width, height);
            _gpu!.Queue.OnSubmittedWorkSync();
            _sheet?.Dispose();
            _sheet = new LayerSheet(_gpu, _renderer!, w, h, _settings.Shared);
            _painted = 0;
            _renderer!.ChooseLayer = Choose;
            _hint?.Dispose();
            _hint = new Hint(16_000_000, Android.OS.Process.MyTid(), _sheet.Thread);
        }
        int ticks = Math.Clamp((int)Math.Round(_interval * 60), 1, 4);
        for (int i = 0; i < ticks; i++) _engine.Tick(1 / 60.0);
        if (_settings.TwoD)
        {
            _snapshot = _engine.GetRenderSnapshot();
            _picture = _settings.Skip ? Look(_snapshot) : 0;
            if (_picture != 0 && _picture == _painted) { _engine.ReleaseRenderSnapshot(); _skipped++; }
            else { _sheet.Start(_paint); _painting = true; }
        }
        _ready = true;
        Step("tick");
    }

    // Places in a frame where a test can take the device away or raise another kind of fault.
    private unsafe void At(int place)
    {
        if (_loseAt == place) { _loseAt = 0; _log($"LOSE at {place}"); wgpuDeviceForceLoss((nuint)WebGPUMarshal.GetHandle(_gpu!.Device), 1, default); }
        if (_failAt == place) { _failAt = 0; _log($"FAIL at {place}"); throw new ArithmeticException("A fault made for a test."); }
    }

    // The moment of a touch, on the clock that Android's own times use.
    public void Touch(long nanoseconds) => Volatile.Write(ref _touch, nanoseconds);

    private Renderer.Front? Choose()
    {
        At(2);
        if (!_settings.TwoD) return null;
        long from = Stopwatch.GetTimestamp();
        if (_painting)
        {
            _sheet!.Wait();
            _engine.ReleaseRenderSnapshot();
            (_painting, _painted) = (false, _picture);
            _sheet.Accept();
            At(3);
            Note("(beside: paint 2D", _sheet.PaintMilliseconds);
            Note("lock and unlock)", _sheet.LockMilliseconds);
        }
        _waited = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
        return _sheet!.Front;
    }

    private void Frame(Texture screen, int width, int height, double interval)
    {
        _interval = interval;
        Step("wait for screen");
        long start = _at;
        if (!_ready) Prepare(width, height);
        _ready = false;
        var view = screen.CreateView();
        var encoder = _gpu!.Device.CreateCommandEncoder();
        _waited = 0;
        At(1);
        _renderer!.Draw(encoder, _scene.World, _scene.World.Camera, view, width, height, _settings.Scale);
        long recorded = Stopwatch.GetTimestamp();
        Note("record 3D", (recorded - _at) * 1000.0 / Stopwatch.Frequency - _waited);
        Note("wait for 2D", _waited);
        _at = recorded;
        At(4);
        _gpu.Submit(encoder);
        At(5);
        _sheet!.Submitted();
        Lifetime.Free(view);
        Step("submit");
        double all = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Note("all after the screen", all);
        if (_settings.Hint) _hint!.Report((long)((all + _sheet.PaintMilliseconds) * 1e6));
        if (_engine.Fault is { } fault) throw new InvalidOperationException(fault.ToString());
        lock (_gpu.Errors) if (!_lost && _gpu.Errors.Count > 0) throw new InvalidOperationException(_gpu.Errors[0]);
    }

    private static double Part(List<double> sorted, double part) => sorted.Count == 0 ? 0 : sorted[(int)((sorted.Count - 1) * part)];

    private void Report()
    {
        _intervals.Sort();
        int late = _intervals.Count(i => i > 25);
        string N(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);
        _log($"FRAMES {_intervals.Count} at scale {_settings.Scale}, layer {_settings.LayerScale}: interval median {N(Part(_intervals, 0.5))}, p95 {N(Part(_intervals, 0.95))}, p99 {N(Part(_intervals, 0.99))}, max {N(Part(_intervals, 1))} ms, late {late}; {_renderer!.Triangles} triangles, {_renderer.Draws} draws, objects {WebGpuSafeHandle.GetTotalActiveHandles()}, managed {GC.GetTotalMemory(false) >> 20} MB, collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}, tick {_scene.Ticks}");
        _log("STEPS median/p99 ms: " + string.Join(", ", _steps.Select(s => { s.Value.Sort(); return $"{s.Key} {N(Part(s.Value, 0.5))}/{N(Part(s.Value, 0.99))}"; })));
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
            case "loss": Expect(); if (words.Length > 1) _loseAt = (int)Value(); else wgpuDeviceForceLoss((nuint)WebGPUMarshal.GetHandle(_gpu!.Device), 1, default); break;
            case "fail": Expect(); _failAt = (int)Value(); break;
            case "more": _scene.Add((int)Value()); break;
            case "less": _scene.World.Things.RemoveAll(t => t.Name == "more"); break;
            case "heavy": _scene.Heavy = Value() > 0; break;
            case "zero": _counted.Clear(); _skipped = 0; break;
            case "count":
                _counted.Sort();
                double minutes = _counted.Sum() / 60000;
                _log(string.Create(CultureInfo.InvariantCulture, $"TOTAL {minutes:0.00} min, {_counted.Count} frames, median {Part(_counted, 0.5):0.0}, p95 {Part(_counted, 0.95):0.0}, p99 {Part(_counted, 0.99):0.0}, longest {Part(_counted, 1):0.0} ms, late a minute {_counted.Count(i => i > 25) / minutes:0.0}, over 33 ms a minute {_counted.Count(i => i > 33.4) / minutes:0.0}, skipped {_skipped}; {_settings}"));
                break;
            case "2d": _settings = _settings with { TwoD = Value() > 0 }; break;
            case "skip": _settings = _settings with { Skip = Value() > 0 }; break;
            case "shared": _settings = _settings with { Shared = Value() > 0 }; break;
            case "calm": _scene.Calm = Value() > 0; break;
            case "priority":
                foreach (int thread in new[] { Android.OS.Process.MyTid(), _sheet!.Thread }) Android.OS.Process.SetThreadPriority(thread, Value() > 0 ? Android.OS.ThreadPriority.Display : Android.OS.ThreadPriority.Default);
                break;
            case "early": _settings = _settings with { Early = Value() > 0 }; break;
            case "hint": _settings = _settings with { Hint = Value() > 0 }; break;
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
