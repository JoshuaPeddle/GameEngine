using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using WebGpuSharp;
using GpuBuffer = WebGpuSharp.Buffer;

namespace Graphics3DSpike;

public sealed class Gpu
{
    private static readonly FeatureName[] SharingFeatures = [(FeatureName)DawnNative.FeatureSharedTextureMemoryIOSurface, (FeatureName)DawnNative.FeatureSharedFenceMTLSharedEvent];

    // Dawn's numbers for sharing an Android hardware buffer and for fences that are file descriptors.
    private static readonly FeatureName[] BufferFeatures = [(FeatureName)0x5001e, (FeatureName)0x50027];

    // One for the whole program: in WebGPUSharp 0.6.0 each instance starts a task that never ends and keeps it alive.
    private static Instance? _instance;
    public Instance Instance { get; }
    public bool CanShareBuffers { get; }
    public Device Device { get; }
    public Queue Queue { get; }
    public string AdapterName { get; }
    public bool HasTimestamps { get; }
    public bool CanShareSurfaces { get; }
    public List<string> Errors { get; } = [];
    public Adapter Adapter { get; }
    public event Action<string>? Lost;

    public Gpu(Func<Instance, Surface?>? createSurface = null)
    {
        Instance = _instance ??= WebGPU.CreateInstance(new InstanceDescriptor { RequiredFeatures = [InstanceFeatureName.TimedWaitAny] })
            ?? throw new InvalidOperationException("WebGPU is not available.");
        var adapter = Adapter = Instance.RequestAdapterSync(new RequestAdapterOptions { CompatibleSurface = createSurface?.Invoke(Instance)!, PowerPreference = PowerPreference.HighPerformance });
        var info = adapter.GetInfo();
        AdapterName = $"{info.Device} ({info.BackendType})";
        HasTimestamps = adapter.HasFeature(FeatureName.TimestampQuery);
        CanShareSurfaces = SharingFeatures.All(adapter.HasFeature);
        CanShareBuffers = OperatingSystem.IsAndroid() && BufferFeatures.All(adapter.HasFeature);
        var features = new List<FeatureName>();
        if (CanShareBuffers) features.AddRange(BufferFeatures);
        if (HasTimestamps) features.Add(FeatureName.TimestampQuery);
        if (CanShareSurfaces) features.AddRange(SharingFeatures);
        Device = adapter.RequestDeviceSync(new DeviceDescriptor
        {
            RequiredFeatures = features.ToArray(),
            DeviceLostCallback = (_, reason, message) =>
            {
                if (reason == DeviceLostReason.Destroyed) return;
                string text = $"Device lost, {reason}: {Encoding.UTF8.GetString(message)}";
                Lost?.Invoke(text);
                lock (Errors) Errors.Add(text);
                Console.Error.WriteLine(text);
            },
            UncapturedErrorCallback = (_, type, message) =>
            {
                string text = $"{type}: {Encoding.UTF8.GetString(message)}";
                lock (Errors) Errors.Add(text);
                Console.Error.WriteLine(text);
            }
        });
        Queue = Device.GetQueue();
    }

    [DllImport("webgpu_dawn")] private static extern void wgpuDeviceDestroy(nuint device);
    public void Destroy() => wgpuDeviceDestroy((nuint)WebGpuSharp.Marshalling.WebGPUMarshal.GetHandle(Device));

    public void ThrowOnError()
    {
        lock (Errors)
            if (Errors.Count > 0) throw new InvalidOperationException(Errors[0]);
    }

    public ShaderModule Shader(params string[] names)
    {
        var code = new StringBuilder();
        foreach (string name in names)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new FileNotFoundException(name);
            code.AppendLine(new StreamReader(stream).ReadToEnd());
        }
        var module = Device.CreateShaderModuleWGSL(names[^1], new ShaderModuleWGSLDescriptor { Code = code.ToString() });
        ThrowOnError();
        return module;
    }

    public GpuBuffer Buffer<T>(ReadOnlySpan<T> data, BufferUsage usage) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(data);
        var buffer = Device.CreateBuffer(new BufferDescriptor { Size = (ulong)((bytes.Length + 3) & ~3), Usage = usage | BufferUsage.CopyDst });
        Queue.WriteBuffer(buffer, 0, data);
        return buffer;
    }

    public GpuBuffer Buffer(int size, BufferUsage usage) => Device.CreateBuffer(new BufferDescriptor { Size = (ulong)size, Usage = usage });

    public Texture Texture(int width, int height, TextureFormat format, TextureUsage usage, int mips = 1, int samples = 1, int layers = 1) =>
        Device.CreateTexture(new TextureDescriptor
        {
            Size = new Extent3D((uint)width, (uint)height, (uint)layers), Format = format, Usage = usage, MipLevelCount = (uint)mips, SampleCount = (uint)samples
        });

    public BindGroup Group(BindGroupLayout layout, params (uint Binding, object Resource)[] entries)
    {
        var list = new BindGroupEntry[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            var (binding, resource) = entries[i];
            list[i] = resource switch
            {
                GpuBuffer buffer => new BindGroupEntry { Binding = binding, Buffer = buffer },
                TextureView view => new BindGroupEntry { Binding = binding, TextureView = view },
                Sampler sampler => new BindGroupEntry { Binding = binding, Sampler = sampler },
                Texture texture => new BindGroupEntry { Binding = binding, TextureView = texture.CreateView() },
                _ => throw new ArgumentException(resource.GetType().Name)
            };
        }
        return Device.CreateBindGroup(new BindGroupDescriptor { Layout = layout, Entries = list });
    }

    public ComputePipeline Compute(ShaderModule module, string entry) =>
        Device.CreateComputePipelineSync(new ComputePipelineDescriptor { Compute = new ComputeState { Module = module, EntryPoint = entry } });

    public void Submit(CommandEncoder encoder) => Queue.Submit(encoder.Finish());

    public byte[] Read(GpuBuffer buffer, int size)
    {
        buffer.MapSync(MapMode.Read, 0, (nuint)size);
        var bytes = new byte[size];
        buffer.GetConstMappedRange<byte>(0, (nuint)size, span => span.CopyTo(bytes));
        buffer.Unmap();
        return bytes;
    }

    public byte[] ReadTexture(Texture texture, int width, int height, int bytesPerPixel)
    {
        int stride = (width * bytesPerPixel + 255) & ~255;
        var buffer = Buffer(stride * height, BufferUsage.CopyDst | BufferUsage.MapRead);
        var encoder = Device.CreateCommandEncoder();
        encoder.CopyTextureToBuffer(new TexelCopyTextureInfo { Texture = texture },
            new TexelCopyBufferInfo { Buffer = buffer, Layout = new TexelCopyBufferLayout { BytesPerRow = (uint)stride, RowsPerImage = (uint)height } },
            new Extent3D((uint)width, (uint)height));
        Submit(encoder);
        byte[] padded = Read(buffer, stride * height);
        buffer.Destroy();
        var result = new byte[width * height * bytesPerPixel];
        for (int y = 0; y < height; y++) System.Buffer.BlockCopy(padded, y * stride, result, y * width * bytesPerPixel, width * bytesPerPixel);
        return result;
    }
}
