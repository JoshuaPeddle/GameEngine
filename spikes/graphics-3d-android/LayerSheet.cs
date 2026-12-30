using System.Diagnostics;
using System.Runtime.InteropServices;
using Graphics3DSpike;
using Headless3D;
using SkiaSharp;
using WebGpuSharp;
using WebGpuSharp.FFI;
using WebGpuSharp.Marshalling;

namespace Proof3D;

// The 2D layer as a picture that the processor and the GPU share: Skia paints into it on a second thread and the
// GPU reads the same memory. Four of them take turns, and a fence says when the GPU has finished with one.
// Where a phone cannot share pictures, Skia paints into ordinary memory and the frame's thread copies it.
public sealed unsafe class LayerSheet : IDisposable
{
    private const int Count = 4, Ok = 1, General = 1;
    private const uint AndroidBuffer = 0x5001d, LayoutBegin = 0x50027, LayoutEnd = 0x50028, FenceExport = 0x5002d;
    private const ulong ReadOften = 3, WriteOften = 3 << 4, Sampled = 1 << 8;

    [StructLayout(LayoutKind.Sequential)] private struct Description { public uint Width, Height, Layers, Format; public ulong Usage; public uint Stride, Reserved; public ulong Reserved1; }
    [StructLayout(LayoutKind.Sequential)] private struct Chain { public Chain* Next; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] private struct Import { public Chain* Next; public byte* Label; public nuint Length; }
    [StructLayout(LayoutKind.Sequential)] private struct ImportBuffer { public Chain Chain; public nint Handle; }
    [StructLayout(LayoutKind.Sequential)] private struct Layouts { public Chain Chain; public int Old, New; }
    [StructLayout(LayoutKind.Sequential)] private struct Begin { public Chain* Next; public uint Concurrent, Initialized; public nuint FenceCount; public nint* Fences; public nuint ValueCount; public ulong* Values; }
    [StructLayout(LayoutKind.Sequential)] private struct End { public Chain* Next; public uint Initialized; public nuint FenceCount; public nint* Fences; public nuint ValueCount; public ulong* Values; }
    [StructLayout(LayoutKind.Sequential)] private struct FenceInfo { public Chain* Next; public uint Type; }
    [StructLayout(LayoutKind.Sequential)] private struct FenceFile { public Chain Chain; public int File; }

    [DllImport("nativewindow")] private static extern int AHardwareBuffer_allocate(Description* description, nint* buffer);
    [DllImport("nativewindow")] private static extern void AHardwareBuffer_describe(nint buffer, Description* description);
    [DllImport("nativewindow")] private static extern int AHardwareBuffer_lock(nint buffer, ulong usage, int fence, void* rectangle, void** memory);
    [DllImport("nativewindow")] private static extern int AHardwareBuffer_unlock(nint buffer, int* fence);
    [DllImport("nativewindow")] private static extern void AHardwareBuffer_release(nint buffer);
    [DllImport("c")] private static extern int dup(int file);
    [DllImport("c")] private static extern int close(int file);
    [DllImport("webgpu_dawn")] private static extern nint wgpuDeviceImportSharedTextureMemory(nuint device, Import* descriptor);
    [DllImport("webgpu_dawn")] private static extern nuint wgpuSharedTextureMemoryCreateTexture(nint memory, void* descriptor);
    [DllImport("webgpu_dawn")] private static extern int wgpuSharedTextureMemoryBeginAccess(nint memory, nuint texture, Begin* descriptor);
    [DllImport("webgpu_dawn")] private static extern int wgpuSharedTextureMemoryEndAccess(nint memory, nuint texture, End* state);
    [DllImport("webgpu_dawn")] private static extern void wgpuSharedTextureMemoryEndAccessStateFreeMembers(End state);
    [DllImport("webgpu_dawn")] private static extern void wgpuSharedFenceExportInfo(nint fence, FenceInfo* info);
    [DllImport("webgpu_dawn")] private static extern void wgpuSharedTextureMemoryRelease(nint memory);

    private sealed class Slot
    {
        public SKBitmap? Plain;
        public nint Buffer, Memory;
        public int Stride, Fence = -1, Old = General, New = General;
        public required Texture Texture;
        public required Renderer.Front Front;
    }

    private readonly Renderer _renderer;
    private readonly List<Slot> _slots = [];
    private readonly System.Threading.Thread _painter;
    private readonly SemaphoreSlim _wanted = new(0), _done = new(0);
    private Exception? _problem;
    private bool _closing;
    private readonly Gpu _gpu;
    private Slot _slot;
    private Slot? _shown, _fresh;
    private int _next;
    private Action<SKCanvas>? _paint;

    public int Thread { get; private set; }
    public int Width { get; }
    public int Height { get; }
    public double PaintMilliseconds { get; private set; }
    public double LockMilliseconds { get; private set; }
    public bool Shared { get; }
    public bool Any => _shown is not null;
    public Renderer.Front Front => (_fresh ?? _shown)!.Front;

    public LayerSheet(Gpu gpu, Renderer renderer, int width, int height, bool shared)
    {
        (_gpu, _renderer, Width, Height, Shared) = (gpu, renderer, width, height, shared && gpu.CanShareBuffers);
        if (!Shared)
        {
            var texture = gpu.Texture(width, height, TextureFormat.RGBA8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst);
            _slots.Add(new Slot { Texture = texture, Front = renderer.MakeFront(texture), Plain = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)) });
        }
        for (int i = 0; i < Count && Shared; i++)
        {
            var wanted = new Description { Width = (uint)width, Height = (uint)height, Layers = 1, Format = 1, Usage = ReadOften | WriteOften | Sampled };
            nint buffer;
            if (AHardwareBuffer_allocate(&wanted, &buffer) != 0) throw new InvalidOperationException("Android gave no shared picture.");
            AHardwareBuffer_describe(buffer, &wanted);
            var chain = new ImportBuffer { Chain = { Type = AndroidBuffer }, Handle = buffer };
            var import = new Import { Next = &chain.Chain, Length = nuint.MaxValue };
            nint memory = wgpuDeviceImportSharedTextureMemory((nuint)WebGPUMarshal.GetHandle(gpu.Device), &import);
            var texture = new TextureHandle(wgpuSharedTextureMemoryCreateTexture(memory, null)).ToSafeHandle() ?? throw new InvalidOperationException("Dawn could not use the shared picture.");
            _slots.Add(new Slot { Buffer = buffer, Memory = memory, Stride = (int)wanted.Stride * 4, Texture = texture, Front = renderer.MakeFront(texture) });
        }
        gpu.ThrowOnError();
        _slot = _slots[0];
        _painter = new System.Threading.Thread(Run) { Name = "2D", IsBackground = true };
        _painter.Start();
        _done.Wait();
    }

    private void Run()
    {
        Thread = Android.OS.Process.MyTid();
        _done.Release();
        while (true)
        {
            _wanted.Wait();
            if (_closing) return;
            try { Work(); }
            catch (Exception problem) { _problem = problem; }
            _done.Release();
        }
    }

    public void Start(Action<SKCanvas> paint)
    {
        _slot = _slots[_next];
        _next = (_next + 1) % _slots.Count;
        _paint = paint;
        _wanted.Release();
    }

    private void Work()
    {
        long at = Stopwatch.GetTimestamp();
        if (_slot.Plain is { } plain)
        {
            using (var canvas = new SKCanvas(plain)) _paint!(canvas);
            PaintMilliseconds = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
            return;
        }
        void* pixels;
        int fence = _slot.Fence;
        _slot.Fence = -1;
        if (AHardwareBuffer_lock(_slot.Buffer, ReadOften | WriteOften, fence, null, &pixels) != 0) throw new InvalidOperationException("The shared picture could not be locked.");
        double locking = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
        at = Stopwatch.GetTimestamp();
        using (var surface = SKSurface.Create(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Premul), (nint)pixels, _slot.Stride)) _paint!(surface.Canvas);
        PaintMilliseconds = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
        at = Stopwatch.GetTimestamp();
        AHardwareBuffer_unlock(_slot.Buffer, null);
        LockMilliseconds = locking + Stopwatch.GetElapsedTime(at).TotalMilliseconds;
    }

    // False when the picture is not finished in time.
    public bool Wait(int milliseconds = Timeout.Infinite)
    {
        if (!_done.Wait(milliseconds)) return false;
        if (_problem is not null) throw new InvalidOperationException("Painting 2D failed.", _problem);
        return true;
    }

    // The picture just painted is the one to show from this frame on.
    public void Accept()
    {
        _fresh = _slot;
        if (_slot.Plain is { } plain)
        {
            _gpu.Queue.WriteTexture(new TexelCopyTextureInfo { Texture = _slot.Texture }, (ReadOnlySpan<byte>)plain.GetPixelSpan(), new TexelCopyBufferLayout { BytesPerRow = (uint)plain.RowBytes, RowsPerImage = (uint)Height }, new Extent3D((uint)Width, (uint)Height));
            return;
        }
        var layouts = new Layouts { Chain = { Type = LayoutBegin }, Old = _slot.Old, New = _slot.New };
        var begin = new Begin { Next = &layouts.Chain, Initialized = 1 };
        if (wgpuSharedTextureMemoryBeginAccess(_slot.Memory, (nuint)WebGPUMarshal.GetHandle(_slot.Texture), &begin) != Ok) throw new InvalidOperationException("The GPU did not accept the shared picture.");
    }

    // After the frame is submitted, the picture before this one goes back to the processor.
    public void Submitted()
    {
        if (_fresh is null) return;
        if (_shown is { Plain: null } old) TakeBack(old);
        (_shown, _fresh) = (_fresh, null);
    }

    private static void TakeBack(Slot slot)
    {
        var layouts = new Layouts { Chain = { Type = LayoutEnd } };
        var end = new End { Next = &layouts.Chain };
        // This fails only when the device is lost, and then there is nothing to wait for.
        if (wgpuSharedTextureMemoryEndAccess(slot.Memory, (nuint)WebGPUMarshal.GetHandle(slot.Texture), &end) != Ok) return;
        (slot.Old, slot.New) = (layouts.Old, layouts.New);
        if (end.FenceCount > 0)
        {
            var file = new FenceFile { Chain = { Type = FenceExport }, File = -1 };
            var info = new FenceInfo { Next = &file.Chain };
            wgpuSharedFenceExportInfo(end.Fences[0], &info);
            slot.Fence = file.File < 0 ? -1 : dup(file.File);
        }
        wgpuSharedTextureMemoryEndAccessStateFreeMembers(end);
    }

    public void Dispose()
    {
        _closing = true;
        _wanted.Release();
        _painter.Join();
        foreach (var lent in new[] { _shown, _fresh }) if (lent is { Plain: null }) TakeBack(lent);
        foreach (var slot in _slots)
        {
            slot.Plain?.Dispose();
            _renderer.DropFront(slot.Front);
            slot.Texture.Destroy();
            Lifetime.Free(slot.Texture);
            if (slot.Memory != 0) wgpuSharedTextureMemoryRelease(slot.Memory);
            if (slot.Buffer != 0) AHardwareBuffer_release(slot.Buffer);
            if (slot.Fence >= 0) close(slot.Fence);
        }
        _slots.Clear();
    }
}
