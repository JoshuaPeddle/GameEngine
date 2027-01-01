using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using WebGpuSharp;
using WebGpuSharp.FFI;
using static WebGpuSharp.FFI.WebGPU_FFI;

namespace GameEngine.Graphics3D.Gpu;

/// <summary>The device went away, as drivers may do at any time. Everything on it must be made again.</summary>
internal sealed class DeviceLostException(string reason) : Exception($"The GPU was lost: {reason}");

/// <summary>
/// A GPU, used through Dawn's C functions alone. It starts no thread, and callbacks come only while events are asked for.
/// Only the methods that say "Now" wait without giving the thread back, which a browser does not allow.
/// </summary>
internal sealed class GpuDevice : IDisposable
{
    // One for the program, because every device made from it keeps it alive.
    private static Held<InstanceHandle>? s_instance;
    private readonly GpuEvents _events;
    private readonly Held<DeviceHandle> _device;
    private readonly Held<QueueHandle> _queue;

    public string Name { get; }
    public DeviceHandle Device => _device.Handle;

    private unsafe GpuDevice(string name, GpuEvents events, DeviceHandle device)
    {
        (Name, _events) = (name, events);
        _device = new(device);
        _queue = new(DeviceGetQueue(device));
    }

    public static async Task<GpuDevice> StartAsync()
    {
        using var adapter = Hold(await Until(AskForAdapter()));
        var events = new GpuEvents();
        return new GpuDevice(Describe(adapter.Handle), events, await Until(AskForDevice(adapter.Handle, events)));
    }

    public unsafe void Dispose()
    {
        DeviceDestroy(Device);
        InstanceProcessEvents(Instance());
        _queue.Dispose();
        _device.Dispose();
    }

    [DllImport("webgpu_dawn", EntryPoint = "wgpuDeviceForceLoss")] private static extern void ForceLoss(DeviceHandle device, DeviceLostReason reason, StringViewFFI message);
    internal void ForceLoss() => ForceLoss(Device, DeviceLostReason.Unknown, Literal("asked for by a test"u8));

    /// <summary>Throws what went wrong since the last call. The GPU reports mistakes later than the call that made them.</summary>
    public void ThrowOnError()
    {
        PumpEvents();
        if (_events.Lost is { } lost) throw new DeviceLostException(lost);
        if (_events.Errors.Count == 0) return;
        string first = _events.Errors[0];
        _events.Errors.Clear();
        throw new InvalidOperationException($"The GPU refused a call: {first}");
    }

    public unsafe Held<BufferHandle> Buffer(int bytes, BufferUsage usage)
    {
        var descriptor = new BufferDescriptorFFI { Size = (ulong)((bytes + 3) & ~3), Usage = usage | BufferUsage.CopyDst };
        return new(DeviceCreateBuffer(Device, &descriptor));
    }

    public unsafe void Write<T>(Held<BufferHandle> buffer, ReadOnlySpan<T> data) where T : unmanaged
    {
        fixed (T* first = data) QueueWriteBuffer(_queue.Handle, buffer.Handle, 0, first, (nuint)(data.Length * sizeof(T)));
    }

    public unsafe Held<TextureHandle> Texture(int width, int height, TextureFormat format, TextureUsage usage, uint samples = 1)
    {
        var descriptor = new TextureDescriptorFFI
        {
            Usage = usage, Dimension = TextureDimension.D2, Size = new Extent3D((uint)width, (uint)height, 1), Format = format, MipLevelCount = 1, SampleCount = samples
        };
        return new(DeviceCreateTexture(Device, &descriptor));
    }

    public static unsafe Held<TextureViewHandle> View(Held<TextureHandle> texture) => new(TextureCreateView(texture.Handle, null));

    public unsafe void Submit(Held<CommandEncoderHandle> encoder)
    {
        using var commands = new Held<CommandBufferHandle>(CommandEncoderFinish(encoder.Handle, null));
        var handle = commands.Handle;
        QueueSubmit(_queue.Handle, 1, &handle);
    }

    /// <summary>A copy of a texture on its way back from the GPU.</summary>
    public sealed record Reading(Held<BufferHandle> Buffer, Task<bool> Ready, int Width, int Height, int Stride);

    public unsafe Reading BeginRead(Held<TextureHandle> texture, int width, int height)
    {
        int stride = (width * 4 + 255) & ~255;
        var buffer = Buffer(stride * height, BufferUsage.MapRead);
        using (var encoder = new Held<CommandEncoderHandle>(DeviceCreateCommandEncoder(Device, null)))
        {
            var from = new TexelCopyTextureInfoFFI { Texture = texture.Handle, Aspect = TextureAspect.All };
            var to = new TexelCopyBufferInfoFFI { Buffer = buffer.Handle, Layout = new TexelCopyBufferLayout { BytesPerRow = (uint)stride, RowsPerImage = (uint)height } };
            var size = new Extent3D((uint)width, (uint)height, 1);
            CommandEncoderCopyTextureToBuffer(encoder.Handle, &from, &to, &size);
            Submit(encoder);
        }
        var (ready, pin) = Promise<bool>();
        BufferMapAsync(buffer.Handle, MapMode.Read, 0, (nuint)(stride * height), new() { Mode = CallbackMode.AllowProcessEvents, Callback = GpuCallbacks.Mapped, Userdata1 = (void*)pin });
        return new Reading(buffer, ready, width, height, stride);
    }

    public async Task<byte[]> ReadAsync(Reading reading)
    {
        using (reading.Buffer) return Copy(reading, await Until(reading.Ready));
    }

    [UnsupportedOSPlatform("browser")]
    public byte[] ReadNow(Reading reading)
    {
        using (reading.Buffer)
        {
            var wait = new SpinWait();
            for (PumpEvents(); !reading.Ready.IsCompleted; PumpEvents()) wait.SpinOnce();
            return Copy(reading, reading.Ready.Result);
        }
    }

    private unsafe byte[] Copy(Reading reading, bool mapped)
    {
        ThrowOnError();
        if (!mapped) throw new InvalidOperationException("The GPU did not hand back the picture.");
        byte* from = (byte*)BufferGetConstMappedRange(reading.Buffer.Handle, 0, (nuint)(reading.Stride * reading.Height));
        var pixels = new byte[reading.Width * reading.Height * 4];
        int row = reading.Width * 4;
        for (int y = 0; y < reading.Height; y++) new ReadOnlySpan<byte>(from + y * reading.Stride, row).CopyTo(pixels.AsSpan(y * row));
        BufferUnmap(reading.Buffer.Handle);
        return pixels;
    }

    /// <summary>The bytes of a "..."u8 literal. Anything else could move while the GPU reads it.</summary>
    public static unsafe StringViewFFI Literal(ReadOnlySpan<byte> text) => new() { Data = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(text)), Length = (nuint)text.Length };

    private static void PumpEvents() => InstanceProcessEvents(Instance());

    private static async Task<T> Until<T>(Task<T> reply)
    {
        for (PumpEvents(); !reply.IsCompleted; PumpEvents()) await Task.Delay(1);
        return await reply;
    }

    private static unsafe Held<AdapterHandle> Hold(AdapterHandle handle) => new(handle);

    private static unsafe InstanceHandle Instance()
    {
        try { return (s_instance ??= new(CreateInstance(null))).Handle; }
        catch (DllNotFoundException missing)
        {
            string? library = MissingLibrary(missing.Message);
            throw new GraphicsUnavailableException(library is null
                ? "The graphics library could not be loaded."
                : $"The graphics library could not be loaded, because this machine has no {library}. On Ubuntu, install the packages libc++1 and libunwind-18.", missing);
        }
    }

    // .NET lists every place it looked in. What is not our own library is what the system lacks.
    internal static string? MissingLibrary(string message) =>
        Regex.Match(message, @"^(?!\S*webgpu_dawn)(lib\S+\.so\S*): cannot open", RegexOptions.Multiline) is { Success: true } found ? found.Groups[1].Value : null;

    private static unsafe Task<AdapterHandle> AskForAdapter()
    {
        var (reply, pin) = Promise<AdapterHandle>();
        var options = new RequestAdapterOptionsFFI { FeatureLevel = FeatureLevel.Core, PowerPreference = PowerPreference.HighPerformance };
        InstanceRequestAdapter(Instance(), &options, new() { Mode = CallbackMode.AllowProcessEvents, Callback = GpuCallbacks.Adapter, Userdata1 = (void*)pin });
        return reply;
    }

    private static unsafe Task<DeviceHandle> AskForDevice(AdapterHandle adapter, GpuEvents events)
    {
        var (reply, pin) = Promise<DeviceHandle>();
        void* listener = (void*)GCHandle.ToIntPtr(GCHandle.Alloc(events));
        var descriptor = new DeviceDescriptorFFI
        {
            DeviceLostCallbackInfo = new() { Mode = CallbackMode.AllowProcessEvents, Callback = GpuCallbacks.Lost, Userdata1 = listener },
            UncapturedErrorCallbackInfo = new() { Callback = GpuCallbacks.Error, Userdata1 = listener }
        };
        AdapterRequestDevice(adapter, &descriptor, new() { Mode = CallbackMode.AllowProcessEvents, Callback = GpuCallbacks.Device, Userdata1 = (void*)pin });
        return reply;
    }

    private static unsafe string Describe(AdapterHandle adapter)
    {
        AdapterInfoFFI info = default;
        if (AdapterGetInfo(adapter, &info) != Status.Success) return "unknown";
        string name = $"{Read(info.Device)} ({info.BackendType})";
        AdapterInfoFreeMembers(info);
        return name;
    }

    private static (Task<T> Reply, nint Pin) Promise<T>()
    {
        var source = new TaskCompletionSource<T>();
        return (source.Task, GCHandle.ToIntPtr(GCHandle.Alloc(source)));
    }

    internal static unsafe string Read(StringViewFFI text) => text.Data is null ? "" : Encoding.UTF8.GetString(text.Data, (int)text.Length);
}
