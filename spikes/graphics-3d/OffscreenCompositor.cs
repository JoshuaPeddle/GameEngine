using GameEngine.Core;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace Graphics3DSpike;

// Avalonia 12.2.2 imports an IOSurface with exactly this sequence (SkiaMetalExternalObjectsFeature
// and metal.mm). Repeating it on a separate Metal device and queue tests the sharing path and the
// 2D overlay on a Mac whose display is off, where Avalonia cannot start its render timer.
public sealed class OffscreenCompositor : IDisposable
{
    private readonly nint _device, _queue;
    private readonly GRContext _context;
    private readonly SKSurface _output;
    private readonly Engine _engine;
    private readonly int _width, _height;
    private readonly Dictionary<nint, nint> _imported = [];
    private readonly nint[] _surfaces = new nint[3], _memories = new nint[3], _fences = new nint[3], _events = new nint[3], _importedEvents = new nint[3], _textures = new nint[3];
    private readonly WebGpuSharp.Texture[] _targets = new WebGpuSharp.Texture[3];
    private readonly WebGpuSharp.TextureView[] _views = new WebGpuSharp.TextureView[3];
    private readonly ulong[] _values = new ulong[3];
    private int _next;

    public OffscreenCompositor(Gpu gpu, int width, int height, string status)
    {
        (_width, _height) = (width, height);
        (_device, _queue) = Apple.CreateDevice();
        _context = GRContext.CreateMetal(new GRMtlBackendContext { DeviceHandle = _device, QueueHandle = _queue });
        _output = SKSurface.Create(_context, true, new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        for (int i = 0; i < 3; i++)
        {
            _surfaces[i] = Apple.CreateSurface(width, height);
            _memories[i] = DawnNative.ImportSurface(gpu.Device, _surfaces[i]);
            _targets[i] = DawnNative.CreateTexture(_memories[i]);
            _views[i] = _targets[i].CreateView();
            _events[i] = Apple.CreateSharedEvent();
            _importedEvents[i] = Apple.ImportEvent(_device, _events[i]);
            _fences[i] = DawnNative.ImportEvent(gpu.Device, _events[i]);
            _textures[i] = Apple.ImportSurface(_device, _surfaces[i], width, height);
        }
        _engine = new Engine(null, false);
        _engine.RenderOptions.DrawFps = false;
        _engine.RenderOptions.Effects = Hud.Transparent;
        _engine.ChangeScene(new Hud(() => status));
    }

    public SKSurface Frame(Action<WebGpuSharp.TextureView> render, double delta)
    {
        int i = _next;
        _next = (_next + 1) % 3;
        DawnNative.Begin(_memories[i], _targets[i], _fences[i], _values[i], _values[i] > 0);
        render(_views[i]);
        var (handle, value) = DawnNative.End(_memories[i], _targets[i]);
        if (!_imported.TryGetValue(handle, out nint rendered)) _imported[handle] = rendered = Apple.ImportEvent(_device, handle);

        _context.Flush(true, false);
        Apple.SubmitEvent(_queue, rendered, value, signal: false);
        using (var target = new GRBackendRenderTarget(_width, _height, new GRMtlTextureInfo(_textures[i])))
        using (var surface = SKSurface.Create(_context, target, GRSurfaceOrigin.TopLeft, SKColorType.Bgra8888))
        using (var image = surface.Snapshot())
        {
            _context.Flush();
            Apple.SubmitEvent(_queue, _importedEvents[i], ++_values[i], signal: true);
            _output.Canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        }

        _engine.Tick(delta);
        if (_engine.Fault is { } fault) throw new InvalidOperationException(fault.ToString());
        var canvas = _output.Canvas;
        canvas.SaveLayer();
        _engine.Systems.TryGet<RenderSystem>()?.DrawEntitiesToCanvas(canvas, _engine.GetRenderSnapshot(), new SKRect(0, 0, _width, _height));
        canvas.Restore();
        _engine.NotifyFirstPresent();
        _context.Flush(true, false);
        return _output;
    }

    public void Finish() => _context.Flush(true, true);

    public void Read(byte[] pixels)
    {
        var info = new SKImageInfo(_width, _height, SKColorType.Bgra8888, SKAlphaType.Premul);
        unsafe
        {
            fixed (byte* p = pixels)
                if (!_output.ReadPixels(info, (nint)p, _width * 4, 0, 0)) throw new InvalidOperationException("Cannot read the composed frame.");
        }
    }

    public void Dispose()
    {
        Finish();
        _engine.Dispose();
        _output.Dispose();
        _context.Dispose();
        for (int i = 0; i < 3; i++)
        {
            _targets[i].Destroy();
            DawnNative.ReleaseFence(_fences[i]);
            DawnNative.ReleaseMemory(_memories[i]);
            Apple.Release(_textures[i]);
            Apple.Release(_importedEvents[i]);
            Apple.Release(_events[i]);
            Apple.CFRelease(_surfaces[i]);
        }
        foreach (nint imported in _imported.Values) Apple.Release(imported);
        Apple.Release(_queue);
        Apple.Release(_device);
    }
}
