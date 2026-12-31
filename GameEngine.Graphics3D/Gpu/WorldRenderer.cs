using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WebGpuSharp;
using WebGpuSharp.FFI;
using static WebGpuSharp.FFI.WebGPU_FFI;

namespace GameEngine.Graphics3D.Gpu;

/// <summary>Records the drawing of a world. Everything it makes on the GPU it also releases.</summary>
internal sealed class WorldRenderer : IDisposable
{
    public const TextureFormat Color = TextureFormat.RGBA8Unorm;
    private const TextureFormat Depth = TextureFormat.Depth32Float;
    private const uint Samples = 4;
    private const int ShadowSize = 2048;
    private const float Near = 0.05f, Far = 1500;

    [InlineArray(WorldPicture.MostLamps * 2)] private struct Lights { private Vector4 _first; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Frame
    {
        public Matrix4x4 View, Shadow;
        public Vector4 Eye, Sun, SunColor, SkyTop, Horizon, Settings, Right, Up, Ahead;
        public Lights Lamps;
    }

    private readonly record struct Instance(Matrix4x4 Placing, Vector4 Tint);
    private readonly record struct Batch(Model Model, uint First, uint Count);

    private sealed record Targets(int Width, int Height, Held<TextureHandle> Depth, Held<TextureViewHandle> DepthView, Held<TextureHandle> Many, Held<TextureViewHandle> ManyView) : IDisposable
    {
        public void Dispose()
        {
            foreach (IDisposable one in new IDisposable[] { DepthView, ManyView, Depth, Many }) one.Dispose();
        }
    }

    private readonly GpuDevice _gpu;
    private readonly List<IDisposable> _made = [];
    private readonly Held<BufferHandle> _frame;
    private readonly Held<TextureViewHandle> _shadowMap;
    private readonly Held<BindGroupHandle> _frameGroup, _shadowGroup;
    private readonly Held<RenderPipelineHandle> _scene, _sky, _shadow;
    private readonly Dictionary<Model, Held<BufferHandle>> _meshes = [];
    private readonly Dictionary<Model, List<PlacedThing>> _groups = [];
    private readonly List<Batch> _batches = [];
    private Instance[] _instances = new Instance[64];
    private Held<BufferHandle>? _instanceBuffer;
    private int _instanceRoom;
    private Targets? _targets;

    public int Draws => _batches.Count;
    public long Triangles { get; private set; }

    public unsafe WorldRenderer(GpuDevice gpu)
    {
        _gpu = gpu;
        _frame = Keep(gpu.Buffer(sizeof(Frame), BufferUsage.Uniform));
        _shadowMap = Keep(GpuDevice.View(Keep(gpu.Texture(ShadowSize, ShadowSize, Depth, TextureUsage.RenderAttachment | TextureUsage.TextureBinding))));
        var sampling = new SamplerDescriptorFFI
        {
            AddressModeU = AddressMode.ClampToEdge, AddressModeV = AddressMode.ClampToEdge, AddressModeW = AddressMode.ClampToEdge,
            MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear, MipmapFilter = MipmapFilterMode.Nearest, LodMaxClamp = 32, Compare = CompareFunction.LessEqual, MaxAnisotropy = 1
        };
        var compare = Keep(new Held<SamplerHandle>(DeviceCreateSampler(gpu.Device, &sampling)));
        var module = Keep(Shader(gpu));

        BindGroupLayoutEntry uniform = new() { Binding = 0, Visibility = ShaderStage.Vertex | ShaderStage.Fragment, Buffer = new() { Type = BufferBindingType.Uniform } };
        var frameLayout = Keep(Layout(
            uniform,
            new() { Binding = 1, Visibility = ShaderStage.Fragment, Texture = new() { SampleType = TextureSampleType.Depth, ViewDimension = TextureViewDimension.D2 } },
            new() { Binding = 2, Visibility = ShaderStage.Fragment, Sampler = new() { Type = SamplerBindingType.Comparison } }));
        var shadowLayout = Keep(Layout(uniform));
        BindGroupEntryFFI frame = new() { Binding = 0, Buffer = _frame.Handle, Size = (ulong)sizeof(Frame) };
        _frameGroup = Keep(Group(frameLayout, frame, new() { Binding = 1, TextureView = _shadowMap.Handle }, new() { Binding = 2, Sampler = compare.Handle }));
        _shadowGroup = Keep(Group(shadowLayout, frame));

        _scene = Keep(Pipeline(module, frameLayout, "sceneVertex"u8, "sceneFragment"u8, meshes: true));
        _sky = Keep(Pipeline(module, frameLayout, "skyVertex"u8, "skyFragment"u8, meshes: false));
        _shadow = Keep(Pipeline(module, shadowLayout, "shadowVertex"u8, default, meshes: true));
        gpu.ThrowOnError();
    }

    public void Dispose()
    {
        _targets?.Dispose();
        _instanceBuffer?.Dispose();
        foreach (var mesh in _meshes.Values) mesh.Dispose();
        _made.Reverse();
        foreach (var one in _made) one.Dispose();
    }

    /// <summary>Records one picture of the world into a texture of the given size.</summary>
    public unsafe void Draw(Held<CommandEncoderHandle> encoder, WorldPicture world, in Camera3D camera, Held<TextureViewHandle> output, int width, int height)
    {
        Describe(world, camera, (float)width / height);
        Gather(world);
        if (_targets is null || _targets.Width != width || _targets.Height != height)
        {
            _targets?.Dispose();
            var depth = _gpu.Texture(width, height, Depth, TextureUsage.RenderAttachment, Samples);
            var many = _gpu.Texture(width, height, Color, TextureUsage.RenderAttachment, Samples);
            _targets = new Targets(width, height, depth, GpuDevice.View(depth), many, GpuDevice.View(many));
        }
        if (world.Sun is not null)
        {
            var map = DepthTarget(_shadowMap, StoreOp.Store);
            var shadows = new RenderPassDescriptorFFI { ColorAttachments = null, DepthStencilAttachment = &map };
            using var pass = new Held<RenderPassEncoderHandle>(CommandEncoderBeginRenderPass(encoder.Handle, &shadows));
            Meshes(pass.Handle, _shadow, _shadowGroup);
            RenderPassEncoderEnd(pass.Handle);
        }
        var picture = new RenderPassColorAttachmentFFI { View = _targets.ManyView.Handle, DepthSlice = DEPTH_SLICE_UNDEFINED, ResolveTarget = output.Handle, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Discard, ClearValue = new Color(0, 0, 0, 1) };
        var depths = DepthTarget(_targets.DepthView, StoreOp.Discard);
        var main = new RenderPassDescriptorFFI { ColorAttachmentCount = 1, ColorAttachments = &picture, DepthStencilAttachment = &depths };
        using var scene = new Held<RenderPassEncoderHandle>(CommandEncoderBeginRenderPass(encoder.Handle, &main));
        Meshes(scene.Handle, _scene, _frameGroup);
        RenderPassEncoderSetPipeline(scene.Handle, _sky.Handle);
        RenderPassEncoderSetBindGroup(scene.Handle, 0, _frameGroup.Handle, 0, null);
        RenderPassEncoderDraw(scene.Handle, 3, 1, 0, 0);
        RenderPassEncoderEnd(scene.Handle);
    }

    private static RenderPassDepthStencilAttachmentFFI DepthTarget(Held<TextureViewHandle> view, StoreOp store) =>
        new() { View = view.Handle, DepthLoadOp = LoadOp.Clear, DepthStoreOp = store, DepthClearValue = 1 };

    private void Describe(WorldPicture world, in Camera3D camera, float aspect)
    {
        var (right, up, ahead) = camera.Axes();
        float tangent = MathF.Tan(camera.View * MathF.PI / 360);
        var sun = world.Sun is { } s ? Angles.Towards(s.Heading, s.Height) : Vector3.UnitY;
        float reach = world.Sun?.ShadowReach ?? 1, across = reach * 1.4f, texel = across / ShadowSize;
        // Moved in whole steps of the shadow map, so that shadows do not shimmer when the camera moves.
        var turned = Matrix4x4.CreateLookAt(sun, Vector3.Zero, MathF.Abs(sun.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY);
        var centre = Vector3.Transform(camera.At + ahead * (reach * 0.5f), turned);
        turned *= Matrix4x4.CreateTranslation(-MathF.Round(centre.X * (1 / texel)) * texel, -MathF.Round(centre.Y * (1 / texel)) * texel, -centre.Z);
        var frame = new Frame
        {
            View = Matrix4x4.CreateLookAt(camera.At, camera.Target, up) * Matrix4x4.CreatePerspectiveFieldOfView(camera.View * MathF.PI / 180, aspect, Near, Far),
            Shadow = turned * Matrix4x4.CreateOrthographic(across, across, -200, 200),
            Eye = new Vector4(camera.At, 1),
            Sun = new Vector4(sun, texel * 1.5f),
            SunColor = new Vector4(new Vector3(1, 0.95f, 0.86f) * (world.Sun?.Strength ?? 0), world.Sun is null ? 0 : 1),
            SkyTop = Linear(world.Sky.Top),
            Horizon = Linear(world.Sky.Horizon),
            Settings = new Vector4(world.Sky.Ambient, world.Fog?.Start ?? 0, world.Fog is { } fog ? 1 / MathF.Max(fog.End - fog.Start, 0.001f) : 0, world.Lamps.Length),
            Right = new Vector4(right * (tangent * aspect), 0), Up = new Vector4(up * tangent, 0), Ahead = new Vector4(ahead, 0)
        };
        for (int i = 0; i < world.Lamps.Length; i++)
            (frame.Lamps[i * 2], frame.Lamps[i * 2 + 1]) = (new Vector4(world.Lamps[i].At, world.Lamps[i].Reach), new Vector4(Linear(world.Lamps[i].Light), 0));
        _gpu.Write(_frame, MemoryMarshal.CreateReadOnlySpan(ref frame, 1));
    }

    private static Vector4 Linear(string color) => new(Linear(Angles.Color(color)), 0);
    private static Vector3 Linear(Vector3 c) => new(MathF.Pow(c.X, 2.2f), MathF.Pow(c.Y, 2.2f), MathF.Pow(c.Z, 2.2f));

    // Things with the same model are drawn at once.
    private void Gather(WorldPicture world)
    {
        foreach (var group in _groups.Values) group.Clear();
        foreach (var thing in world.Things)
        {
            if (!_groups.TryGetValue(thing.Model, out var group)) _groups[thing.Model] = group = [];
            group.Add(thing);
        }
        if (_instances.Length < world.Things.Length) _instances = new Instance[world.Things.Length * 2];
        _batches.Clear();
        Triangles = 0;
        int count = 0;
        foreach (var (model, group) in _groups)
        {
            if (group.Count == 0) { Forget(model); continue; }
            _batches.Add(new Batch(model, (uint)count, (uint)group.Count));
            Triangles += (long)model.Triangles * group.Count;
            foreach (var thing in group) _instances[count++] = new Instance(thing.Placing, new Vector4(thing.Tint, thing.Checker));
        }
        if (count == 0) return;
        if (_instanceBuffer is null || _instanceRoom < count)
        {
            _instanceBuffer?.Dispose();
            _instanceRoom = Math.Max(64, count * 3 / 2);
            _instanceBuffer = _gpu.Buffer(_instanceRoom * Unsafe.SizeOf<Instance>(), BufferUsage.Vertex);
        }
        _gpu.Write(_instanceBuffer, (ReadOnlySpan<Instance>)_instances.AsSpan(0, count));
    }

    private void Forget(Model model)
    {
        _groups.Remove(model);
        if (_meshes.Remove(model, out var mesh)) mesh.Dispose();
    }

    private unsafe void Meshes(RenderPassEncoderHandle pass, Held<RenderPipelineHandle> pipeline, Held<BindGroupHandle> group)
    {
        if (_batches.Count == 0) return;
        RenderPassEncoderSetPipeline(pass, pipeline.Handle);
        RenderPassEncoderSetBindGroup(pass, 0, group.Handle, 0, null);
        RenderPassEncoderSetVertexBuffer(pass, 1, _instanceBuffer!.Handle, 0, ulong.MaxValue);
        foreach (var batch in _batches)
        {
            if (!_meshes.TryGetValue(batch.Model, out var mesh))
            {
                _meshes[batch.Model] = mesh = _gpu.Buffer(batch.Model.Vertices.Length * sizeof(Vertex), BufferUsage.Vertex);
                _gpu.Write<Vertex>(mesh, batch.Model.Vertices);
            }
            RenderPassEncoderSetVertexBuffer(pass, 0, mesh.Handle, 0, ulong.MaxValue);
            RenderPassEncoderDraw(pass, (uint)batch.Model.Vertices.Length, batch.Count, 0, batch.First);
        }
    }

    private Held<T> Keep<T>(Held<T> made) where T : unmanaged, IEquatable<T>, IWebGpuHandle<T>
    {
        _made.Add(made);
        return made;
    }

    internal static byte[] ReadShader()
    {
        using var stream = typeof(WorldRenderer).Assembly.GetManifestResourceStream("scene.wgsl")!;
        var code = new byte[stream.Length];
        stream.ReadExactly(code);
        return code;
    }

    private static unsafe Held<ShaderModuleHandle> Shader(GpuDevice gpu)
    {
        byte[] text = ReadShader();
        fixed (byte* code = text)
        {
            var source = new ShaderSourceWGSLFFI { Chain = new ChainedStruct { SType = SType.ShaderSourceWGSL }, Code = new() { Data = code, Length = (nuint)text.Length } };
            var descriptor = new ShaderModuleDescriptorFFI { NextInChain = (ChainedStruct*)&source };
            return new(DeviceCreateShaderModule(gpu.Device, &descriptor));
        }
    }

    private unsafe Held<BindGroupLayoutHandle> Layout(params ReadOnlySpan<BindGroupLayoutEntry> entries)
    {
        fixed (BindGroupLayoutEntry* first = entries)
        {
            var descriptor = new BindGroupLayoutDescriptorFFI { EntryCount = (nuint)entries.Length, Entries = first };
            return new(DeviceCreateBindGroupLayout(_gpu.Device, &descriptor));
        }
    }

    private unsafe Held<BindGroupHandle> Group(Held<BindGroupLayoutHandle> layout, params ReadOnlySpan<BindGroupEntryFFI> entries)
    {
        fixed (BindGroupEntryFFI* first = entries)
        {
            var descriptor = new BindGroupDescriptorFFI { Layout = layout.Handle, EntryCount = (nuint)entries.Length, Entries = first };
            return new(DeviceCreateBindGroup(_gpu.Device, &descriptor));
        }
    }

    // Without a fragment stage it draws into the shadow map.
    private unsafe Held<RenderPipelineHandle> Pipeline(Held<ShaderModuleHandle> module, Held<BindGroupLayoutHandle> group, ReadOnlySpan<byte> vertex, ReadOnlySpan<byte> fragment, bool meshes)
    {
        var groupHandle = group.Handle;
        var plan = new PipelineLayoutDescriptorFFI { BindGroupLayoutCount = 1, BindGroupLayouts = &groupHandle };
        using var layout = new Held<PipelineLayoutHandle>(DeviceCreatePipelineLayout(_gpu.Device, &plan));
        var corner = stackalloc VertexAttribute[3];
        corner[0] = new() { Format = VertexFormat.Float32x3, Offset = 0, ShaderLocation = 0 };
        corner[1] = new() { Format = VertexFormat.Float32x3, Offset = 12, ShaderLocation = 1 };
        corner[2] = new() { Format = VertexFormat.Float32x4, Offset = 24, ShaderLocation = 2 };
        var instance = stackalloc VertexAttribute[5];
        for (uint i = 0; i < 5; i++) instance[i] = new() { Format = VertexFormat.Float32x4, Offset = i * 16, ShaderLocation = i + 3 };
        var buffers = stackalloc VertexBufferLayoutFFI[2];
        buffers[0] = new() { StepMode = VertexStepMode.Vertex, ArrayStride = (ulong)sizeof(Vertex), AttributeCount = 3, Attributes = corner };
        buffers[1] = new() { StepMode = VertexStepMode.Instance, ArrayStride = (ulong)sizeof(Instance), AttributeCount = 5, Attributes = instance };
        var target = new ColorTargetStateFFI { Format = Color, WriteMask = ColorWriteMask.All };
        var pixels = new FragmentStateFFI { Module = module.Handle, EntryPoint = GpuDevice.Literal(fragment), TargetCount = 1, Targets = &target };
        bool shadow = fragment.IsEmpty;
        var depth = new DepthStencilState
        {
            Format = Depth, DepthWriteEnabled = meshes ? OptionalBool.True : OptionalBool.False, DepthCompare = CompareFunction.LessEqual, StencilReadMask = uint.MaxValue, StencilWriteMask = uint.MaxValue,
            DepthBias = shadow ? 2 : 0, DepthBiasSlopeScale = shadow ? 2 : 0
        };
        var descriptor = new RenderPipelineDescriptorFFI
        {
            Layout = layout.Handle,
            Vertex = new() { Module = module.Handle, EntryPoint = GpuDevice.Literal(vertex), BufferCount = meshes ? 2u : 0, Buffers = meshes ? buffers : null },
            Primitive = new() { Topology = PrimitiveTopology.TriangleList, FrontFace = FrontFace.CCW, CullMode = meshes && !shadow ? CullMode.Back : CullMode.None },
            DepthStencil = &depth,
            Multisample = new() { Count = shadow ? 1 : Samples, Mask = uint.MaxValue },
            Fragment = shadow ? null : &pixels
        };
        return new(DeviceCreateRenderPipeline(_gpu.Device, &descriptor));
    }
}
