using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using WebGpuSharp;

namespace Graphics3DSpike;

public sealed class Scene3DView : Control
{
    private readonly Gpu _gpu;
    private readonly Renderer _renderer;
    private readonly Double3 _origin;
    private readonly List<SharedImage> _images = [];
    private readonly Dictionary<nint, ICompositionImportedGpuSemaphore> _events = [];
    private readonly Stopwatch _clock = new();
    private Compositor? _compositor;
    private CompositionDrawingSurface? _surface;
    private CompositionSurfaceVisual? _visual;
    private ICompositionGpuInterop? _interop;
    private long _last;

    public List<double> Intervals { get; } = [];
    public List<double> CpuTimes { get; } = [];
    public int Skipped { get; private set; }
    public string Status { get; private set; } = "";
    public PixelSize PixelSize { get; private set; }
    public float Time => (float)_clock.Elapsed.TotalSeconds;
    public Exception? Failure { get; private set; }

    public Scene3DView(Gpu gpu, Renderer renderer, Double3 origin)
    {
        (_gpu, _renderer, _origin) = (gpu, renderer, origin);
        IsHitTestVisible = false;
    }

    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        try
        {
            _compositor = ElementComposition.GetElementVisual(this)!.Compositor;
            _surface = _compositor.CreateDrawingSurface();
            _visual = _compositor.CreateSurfaceVisual();
            _visual.Surface = _surface;
            ElementComposition.SetElementChildVisual(this, _visual);
            _interop = await _compositor.TryGetCompositionGpuInterop() ?? throw new NotSupportedException("This Avalonia backend has no GPU interop.");
            if (!_interop.SupportedImageHandleTypes.Contains(KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef)) throw new NotSupportedException("IOSurface import is not available.");
            Console.Error.WriteLine($"Avalonia interop: images [{string.Join(", ", _interop.SupportedImageHandleTypes)}], semaphores [{string.Join(", ", _interop.SupportedSemaphoreTypes)}]");
            _clock.Start();
            _compositor.RequestCompositionUpdate(Update);
        }
        catch (Exception failure)
        {
            Failure = failure;
            Console.Error.WriteLine(failure);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _compositor = null;
        foreach (var image in _images) _ = image.DisposeAsync();
        _images.Clear();
        foreach (var (handle, semaphore) in _events)
        {
            _ = semaphore.DisposeAsync();
            Apple.Release(handle);
        }
        _events.Clear();
        _surface?.Dispose();
    }

    private void Update()
    {
        if (_compositor is null || Failure is not null) return;
        try
        {
            _gpu.ThrowOnError();
            if (_images.FirstOrDefault(image => image.Fault is not null) is { } broken) throw broken.Fault!;
            long now = Stopwatch.GetTimestamp();
            if (_last != 0) Intervals.Add(Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds);
            _last = now;
            if (Intervals.Count % 30 == 29) Status = $"{1000 / Intervals.TakeLast(30).Average():0} fps, {PixelSize.Width}x{PixelSize.Height}, {_origin.X / 1000:0} km from the origin";
            var source = this.GetPresentationSource();
            if (source is not null && Bounds.Width >= 1)
            {
                _visual!.Size = new Avalonia.Vector(Bounds.Width, Bounds.Height);
                PixelSize = PixelSize.FromSize(Bounds.Size, source.RenderScaling);
                Draw(PixelSize);
                CpuTimes.Add(Stopwatch.GetElapsedTime(now).TotalMilliseconds);
            }
            _compositor.RequestCompositionUpdate(Update);
        }
        catch (Exception failure)
        {
            Failure = failure;
            Console.Error.WriteLine(failure);
        }
    }

    private void Draw(PixelSize size)
    {
        foreach (var stale in _images.Where(image => image.Size != size && image.Free).ToArray())
        {
            _images.Remove(stale);
            _ = stale.DisposeAsync();
        }
        var target = _images.FirstOrDefault(image => image.Size == size && image.Free);
        if (target is null)
        {
            if (_images.Count >= 4) { Skipped++; return; }
            _images.Add(target = new SharedImage(_gpu, _interop!, size));
        }
        Drive.PlaceCars(_renderer, Time);
        target.Begin();
        _renderer.Render(target.View, size.Width, size.Height, Drive.Chase(_origin, _renderer), Time);
        var (handle, value) = target.End();
        if (!_events.TryGetValue(handle, out var rendered))
        {
            Apple.Retain(handle);
            _events[handle] = rendered = _interop!.ImportSemaphore(new PlatformHandle(handle, KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent));
        }
        target.Present(_surface!, rendered, value);
    }
}

internal sealed class SharedImage : IAsyncDisposable
{
    private readonly Gpu _gpu;
    private readonly nint _surface, _memory, _event, _fence;
    private readonly Texture _texture;
    private readonly ICompositionImportedGpuImage _image;
    private readonly ICompositionImportedGpuSemaphore _released;
    private ulong _value;
    private Task _present = Task.CompletedTask;

    public PixelSize Size { get; }
    public TextureView View { get; }
    public bool Free => _present.IsCompletedSuccessfully;
    public Exception? Fault => _present.Exception?.GetBaseException();

    public SharedImage(Gpu gpu, ICompositionGpuInterop interop, PixelSize size)
    {
        _gpu = gpu;
        Size = size;
        _surface = Apple.CreateSurface(size.Width, size.Height);
        _memory = DawnNative.ImportSurface(gpu.Device, _surface);
        _texture = DawnNative.CreateTexture(_memory);
        View = _texture.CreateView();
        _event = Apple.CreateSharedEvent();
        _fence = DawnNative.ImportEvent(gpu.Device, _event);
        _image = interop.ImportImage(new PlatformHandle(_surface, KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef),
            new PlatformGraphicsExternalImageProperties { Width = size.Width, Height = size.Height, Format = PlatformGraphicsExternalImageFormat.B8G8R8A8UNorm, TopLeftOrigin = true });
        _released = interop.ImportSemaphore(new PlatformHandle(_event, KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent));
        gpu.ThrowOnError();
    }

    public void Begin() => DawnNative.Begin(_memory, _texture, _fence, _value, _value > 0);

    public (nint Event, ulong Value) End() => DawnNative.End(_memory, _texture);

    public void Present(CompositionDrawingSurface surface, ICompositionImportedGpuSemaphore rendered, ulong value) =>
        _present = surface.UpdateWithTimelineSemaphoresAsync(_image, rendered, value, _released, ++_value);

    public async ValueTask DisposeAsync()
    {
        try { await _present; } catch (Exception failure) { Console.Error.WriteLine(failure.Message); }
        await _image.DisposeAsync();
        await _released.DisposeAsync();
        _texture.Destroy();
        DawnNative.ReleaseFence(_fence);
        DawnNative.ReleaseMemory(_memory);
        Apple.Release(_event);
        Apple.CFRelease(_surface);
    }
}
