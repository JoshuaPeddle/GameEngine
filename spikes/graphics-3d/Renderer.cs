using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using WebGpuSharp;
using GpuBuffer = WebGpuSharp.Buffer;

namespace Graphics3DSpike;

public readonly record struct Double3(double X, double Y, double Z)
{
    public static Double3 operator +(Double3 a, Double3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Double3 operator -(Double3 a, Double3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public Vector3 ToSingle() => new((float)X, (float)Y, (float)Z);
}

public readonly record struct Camera(Double3 Position, Vector3 Direction, float FieldOfView);

public sealed record PassTimes(double Sky, double Shadow, double Main, double Post, double Total);

public sealed class Renderer
{
    private const float FineSize = 8192, CoarseSize = 102400;
    private const int HeightTexels = 2048, ShadowSize = 2048, Levels = 10, EnvMips = 6;
    private static readonly float[] CascadeEnds = [14, 70, 400];

    private readonly Gpu _gpu;
    private readonly GpuBuffer _frameBuffer, _settings, _skySettings;
    private readonly GpuBuffer[] _cascadeBuffers = new GpuBuffer[3];
    private readonly RenderPipeline _terrain, _water, _sky, _car, _tree, _grass, _carShadow, _treeShadow, _post;
    private readonly BindGroup _sceneGroup;
    private readonly BindGroup[] _carShadowGroups = new BindGroup[3], _treeShadowGroups = new BindGroup[3];
    private readonly TextureView[] _shadowViews = new TextureView[3];
    private readonly ComputePipeline _viewPipeline;
    private readonly BindGroup _viewGroup;
    private readonly Primitive[] _carParts;
    private readonly Forest _forest;
    private readonly float[] _fineHeights;
    private readonly float[] _frame = new float[132];
    private readonly QuerySet? _queries;
    private readonly GpuBuffer? _queryBuffer, _queryRead;
    private readonly uint _samples;
    private Texture? _color, _hdr, _depth;
    private TextureView? _colorView, _hdrView, _depthView;
    private BindGroup? _postGroup;
    private int _width, _height;

    public Double3 Origin { get; set; }
    public bool NaivePrecision { get; set; }
    public Vector3 Sun { get; } = Vector3.Normalize(new Vector3(0.62f, 0.44f, -0.42f));
    public Vector4[] Cars { get; } = new Vector4[4];
    public double LoadMilliseconds { get; }
    public long Triangles { get; private set; }
    public int DrawCalls { get; private set; }
    public int Trees => _forest.Count;

    public Renderer(Gpu gpu, TextureFormat target, string model, uint samples = 4)
    {
        long began = Stopwatch.GetTimestamp();
        _gpu = gpu;
        _samples = samples;
        _frameBuffer = gpu.Buffer(_frame.Length * 4, BufferUsage.Uniform | BufferUsage.CopyDst);
        _settings = gpu.Buffer<Vector4>([new Vector4(0.95f, 0, 0, 0)], BufferUsage.Uniform);
        _skySettings = gpu.Buffer<Vector4>([new Vector4(Sun, 0)], BufferUsage.Uniform);

        var clamp = gpu.Device.CreateSampler(new SamplerDescriptor { MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear, MipmapFilter = MipmapFilterMode.Linear })!;
        var repeat = gpu.Device.CreateSampler(new SamplerDescriptor
        {
            AddressModeU = AddressMode.Repeat, AddressModeV = AddressMode.Repeat, MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear,
            MipmapFilter = MipmapFilterMode.Linear, MaxAnisotropy = 8
        })!;
        var comparison = gpu.Device.CreateSampler(new SamplerDescriptor { MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear, Compare = CompareFunction.LessEqual })!;

        const TextureUsage Storage = TextureUsage.StorageBinding | TextureUsage.TextureBinding;
        var fineHeight = gpu.Texture(HeightTexels, HeightTexels, TextureFormat.R32Float, Storage | TextureUsage.CopySrc);
        var coarseHeight = gpu.Texture(HeightTexels, HeightTexels, TextureFormat.R32Float, Storage);
        var fineSurface = gpu.Texture(HeightTexels, HeightTexels, TextureFormat.RGBA16Float, Storage);
        var coarseSurface = gpu.Texture(HeightTexels, HeightTexels, TextureFormat.RGBA16Float, Storage);
        var detail = gpu.Texture(1024, 1024, TextureFormat.RGBA8Unorm, Storage, 11);
        var transmittance = gpu.Texture(256, 64, TextureFormat.RGBA16Float, Storage);
        var multiple = gpu.Texture(32, 32, TextureFormat.RGBA16Float, Storage);
        var skyLut = gpu.Texture(192, 128, TextureFormat.RGBA16Float, Storage);
        var environmentSource = gpu.Texture(128, 128, TextureFormat.RGBA16Float, Storage);
        var environment = gpu.Texture(128, 128, TextureFormat.RGBA16Float, Storage, EnvMips);
        var irradiance = gpu.Texture(16, 16, TextureFormat.RGBA16Float, Storage);

        var encoder = gpu.Device.CreateCommandEncoder();
        void Dispatch(ComputePipeline pipeline, int width, int height, params (uint, object)[] entries)
        {
            var pass = encoder.BeginComputePass();
            pass.SetPipeline(pipeline);
            pass.SetBindGroup(0, gpu.Group(pipeline.GetBindGroupLayout(0), entries));
            pass.DispatchWorkgroups((uint)(width + 7) / 8, (uint)(height + 7) / 8);
            pass.End();
        }
        TextureView Mip(Texture texture, int level) => texture.CreateView(new TextureViewDescriptor { BaseMipLevel = (uint)level, MipLevelCount = 1 });

        var generator = gpu.Shader("common", "terrain_gen");
        var heightPipeline = gpu.Compute(generator, "heightMain");
        var surfacePipeline = gpu.Compute(generator, "surfaceMain");
        foreach (var (size, height, surface) in new[] { (FineSize, fineHeight, fineSurface), (CoarseSize, coarseHeight, coarseSurface) })
        {
            var map = gpu.Buffer<Vector4>([new Vector4(size, Sun.X, Sun.Y, Sun.Z)], BufferUsage.Uniform);
            Dispatch(heightPipeline, HeightTexels, HeightTexels, (0, map), (1, height));
            Dispatch(surfacePipeline, HeightTexels, HeightTexels, (0, map), (2, height), (3, surface));
        }
        Dispatch(gpu.Compute(generator, "detailMain"), 1024, 1024, (4, Mip(detail, 0)));
        var mipPipeline = gpu.Compute(generator, "mipMain");
        for (int mip = 1; mip < 11; mip++) Dispatch(mipPipeline, 1024 >> mip, 1024 >> mip, (4, Mip(detail, mip)), (5, Mip(detail, mip - 1)));

        var atmosphere = gpu.Shader("common", "atmosphere");
        Dispatch(gpu.Compute(atmosphere, "transmittanceMain"), 256, 64, (1, transmittance));
        Dispatch(gpu.Compute(atmosphere, "multiMain"), 32, 32, (2, transmittance), (3, clamp), (4, multiple));
        _viewPipeline = gpu.Compute(atmosphere, "viewMain");
        _viewGroup = gpu.Group(_viewPipeline.GetBindGroupLayout(0), (0, _skySettings), (2, transmittance), (3, clamp), (5, multiple), (6, skyLut));
        DispatchSky(encoder, null);
        Dispatch(gpu.Compute(atmosphere, "envMain"), 128, 128, (0, _skySettings), (2, transmittance), (3, clamp), (7, skyLut), (8, environmentSource));
        var filter = gpu.Compute(atmosphere, "filterMain");
        for (int mip = 0; mip < EnvMips; mip++)
        {
            int size = 128 >> mip;
            var level = gpu.Buffer<Vector4>([new Vector4(Math.Max(mip / (EnvMips - 1f), 0.02f), size, 0, 0)], BufferUsage.Uniform);
            Dispatch(filter, size, size, (3, clamp), (8, Mip(environment, mip)), (9, environmentSource), (10, level));
        }
        Dispatch(filter, 16, 16, (3, clamp), (8, irradiance), (9, environmentSource), (10, gpu.Buffer<Vector4>([new Vector4(1, 16, 1, 0)], BufferUsage.Uniform)));
        gpu.Submit(encoder);
        _fineHeights = MemoryMarshal.Cast<byte, float>(gpu.ReadTexture(fineHeight, HeightTexels, HeightTexels, 4)).ToArray();

        var shadowMap = gpu.Texture(ShadowSize, ShadowSize, TextureFormat.Depth32Float, TextureUsage.RenderAttachment | TextureUsage.TextureBinding, layers: 3);
        for (int i = 0; i < 3; i++)
        {
            _shadowViews[i] = shadowMap.CreateView(new TextureViewDescriptor { Dimension = TextureViewDimension.D2, BaseArrayLayer = (uint)i, ArrayLayerCount = 1 });
            _cascadeBuffers[i] = gpu.Buffer<uint>([(uint)i, 0, 0, 0], BufferUsage.Uniform);
        }

        var sceneLayout = SceneLayout();
        var materialLayout = MaterialLayout();
        var sceneOnly = gpu.Device.CreatePipelineLayout(new PipelineLayoutDescriptor { BindGroupLayouts = new[] { sceneLayout } });
        var withMaterial = gpu.Device.CreatePipelineLayout(new PipelineLayoutDescriptor { BindGroupLayouts = new[] { sceneLayout, materialLayout } });
        _sceneGroup = gpu.Group(sceneLayout, (0, _frameBuffer), (1, clamp), (2, repeat), (3, fineHeight), (4, coarseHeight), (5, fineSurface), (6, coarseSurface), (7, detail),
            (8, transmittance), (9, skyLut), (10, environment), (11, irradiance), (12, comparison),
            (13, shadowMap.CreateView(new TextureViewDescriptor { Dimension = TextureViewDimension.D2Array })));

        var scene = gpu.Shader("common", "scene");
        _terrain = Forward(scene, sceneOnly, "terrainVertex", "terrainFragment", CullMode.Back);
        _water = Forward(scene, sceneOnly, "waterVertex", "waterFragment", CullMode.Back);
        _sky = Forward(scene, sceneOnly, "skyVertex", "skyFragment", CullMode.None, sky: true);
        _car = Forward(scene, withMaterial, "carVertex", "carFragment", CullMode.None, CarBuffers);
        _grass = Forward(scene, sceneOnly, "grassVertex", "grassFragment", CullMode.None);
        _tree = Forward(scene, sceneOnly, "treeVertex", "treeFragment", CullMode.None, TreeBuffers);

        var shadow = gpu.Shader("common", "shadow");
        _carShadow = Depth(shadow, "carShadow", CarBuffers);
        _treeShadow = Depth(shadow, "treeShadow", TreeBuffers);
        for (int i = 0; i < 3; i++)
        {
            _carShadowGroups[i] = gpu.Group(_carShadow.GetBindGroupLayout(0), (0, _frameBuffer), (1, _cascadeBuffers[i]));
            _treeShadowGroups[i] = gpu.Group(_treeShadow.GetBindGroupLayout(0), (0, _frameBuffer), (1, _cascadeBuffers[i]));
        }

        var post = gpu.Shader("post");
        _post = gpu.Device.CreateRenderPipelineSync(new RenderPipelineDescriptor
        {
            Layout = null,
            Vertex = new VertexState { Module = post, EntryPoint = "postVertex" },
            Fragment = new FragmentState { Module = post, EntryPoint = "postFragment", Targets = new[] { new ColorTargetState { Format = target } } }
        });

        var glb = new Glb(gpu, model);
        _carParts =
        [
            glb.Load(0, materialLayout, Vector4.One, new Vector4(1, 1, 1, 0)),
            glb.Load(2, materialLayout, new Vector4(0.02f, 0.025f, 0.03f, 0), new Vector4(0.05f, 0, 1, 0))
        ];
        _forest = new Forest(gpu, HeightAt);
        if (gpu.HasTimestamps)
        {
            _queries = gpu.Device.CreateQuerySet(new QuerySetDescriptor { Type = QueryType.Timestamp, Count = 8 });
            _queryBuffer = gpu.Buffer(64, BufferUsage.QueryResolve | BufferUsage.CopySrc);
            _queryRead = gpu.Buffer(64, BufferUsage.CopyDst | BufferUsage.MapRead);
        }
        gpu.Queue.OnSubmittedWorkSync();
        gpu.ThrowOnError();
        LoadMilliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
    }

    public static float RoadX(float z) => 70 * MathF.Sin(z / 310) + 25 * MathF.Sin(z / 121 + 1) - 21;

    public float HeightAt(float x, float z)
    {
        float u = (x / FineSize + 0.5f) * HeightTexels - 0.5f, v = (z / FineSize + 0.5f) * HeightTexels - 0.5f;
        int i = Math.Clamp((int)MathF.Floor(u), 0, HeightTexels - 2), j = Math.Clamp((int)MathF.Floor(v), 0, HeightTexels - 2);
        float a = u - i, b = v - j;
        float top = float.Lerp(_fineHeights[j * HeightTexels + i], _fineHeights[j * HeightTexels + i + 1], a);
        float bottom = float.Lerp(_fineHeights[(j + 1) * HeightTexels + i], _fineHeights[(j + 1) * HeightTexels + i + 1], a);
        return float.Lerp(top, bottom, b);
    }

    private static VertexBufferLayout[] CarBuffers =>
    [
        new() { ArrayStride = 32, Attributes = new[] { Attribute(VertexFormat.Float32x3, 0, 0), Attribute(VertexFormat.Float32x3, 12, 1), Attribute(VertexFormat.Float32x2, 24, 2) } }
    ];

    private static VertexBufferLayout[] TreeBuffers =>
    [
        new() { ArrayStride = 32, Attributes = new[] { Attribute(VertexFormat.Float32x4, 0, 0), Attribute(VertexFormat.Float32x4, 16, 1) } },
        new() { ArrayStride = 32, StepMode = VertexStepMode.Instance, Attributes = new[] { Attribute(VertexFormat.Float32x4, 0, 2), Attribute(VertexFormat.Float32x4, 16, 3) } }
    ];

    private static VertexAttribute Attribute(VertexFormat format, ulong offset, uint location) => new() { Format = format, Offset = offset, ShaderLocation = location };

    private BindGroupLayout SceneLayout()
    {
        const ShaderStage Both = ShaderStage.Vertex | ShaderStage.Fragment;
        var entries = new BindGroupLayoutEntry[14];
        entries[0] = new() { Binding = 0, Visibility = Both, Buffer = new() { Type = BufferBindingType.Uniform } };
        entries[1] = new() { Binding = 1, Visibility = Both, Sampler = new() { Type = SamplerBindingType.Filtering } };
        entries[2] = new() { Binding = 2, Visibility = Both, Sampler = new() { Type = SamplerBindingType.Filtering } };
        for (uint i = 3; i < 12; i++)
            entries[i] = new() { Binding = i, Visibility = Both, Texture = new() { SampleType = i < 5 ? TextureSampleType.UnfilterableFloat : TextureSampleType.Float } };
        entries[12] = new() { Binding = 12, Visibility = Both, Sampler = new() { Type = SamplerBindingType.Comparison } };
        entries[13] = new() { Binding = 13, Visibility = Both, Texture = new() { SampleType = TextureSampleType.Depth, ViewDimension = TextureViewDimension.D2Array } };
        return _gpu.Device.CreateBindGroupLayout(new BindGroupLayoutDescriptor { Entries = entries });
    }

    private BindGroupLayout MaterialLayout()
    {
        var entries = new BindGroupLayoutEntry[6];
        for (uint i = 0; i < 5; i++) entries[i] = new() { Binding = i, Visibility = ShaderStage.Fragment, Texture = new() { SampleType = TextureSampleType.Float } };
        entries[5] = new() { Binding = 5, Visibility = ShaderStage.Fragment, Buffer = new() { Type = BufferBindingType.Uniform } };
        return _gpu.Device.CreateBindGroupLayout(new BindGroupLayoutDescriptor { Entries = entries });
    }

    private RenderPipeline Forward(ShaderModule module, PipelineLayout layout, string vertex, string fragment, CullMode cull, VertexBufferLayout[]? buffers = null, bool sky = false) =>
        _gpu.Device.CreateRenderPipelineSync(new RenderPipelineDescriptor
        {
            Layout = layout,
            Vertex = new VertexState { Module = module, EntryPoint = vertex, Buffers = buffers ?? [] },
            Primitive = new PrimitiveState { Topology = PrimitiveTopology.TriangleList, CullMode = cull },
            DepthStencil = new DepthStencilState { Format = TextureFormat.Depth32Float, DepthWriteEnabled = sky ? OptionalBool.False : OptionalBool.True, DepthCompare = sky ? CompareFunction.GreaterEqual : CompareFunction.Greater },
            Multisample = new MultisampleState { Count = _samples },
            Fragment = new FragmentState { Module = module, EntryPoint = fragment, Targets = new[] { new ColorTargetState { Format = TextureFormat.RGBA16Float } } }
        });

    private RenderPipeline Depth(ShaderModule module, string vertex, VertexBufferLayout[] buffers) =>
        _gpu.Device.CreateRenderPipelineSync(new RenderPipelineDescriptor
        {
            Layout = null,
            Vertex = new VertexState { Module = module, EntryPoint = vertex, Buffers = buffers },
            DepthStencil = new DepthStencilState { Format = TextureFormat.Depth32Float, DepthWriteEnabled = OptionalBool.True, DepthCompare = CompareFunction.Less, DepthBias = 2, DepthBiasSlopeScale = 2 }
        });

    private void DispatchSky(CommandEncoder encoder, PassTimestampWrites? times)
    {
        var pass = encoder.BeginComputePass(new ComputePassDescriptor { TimestampWrites = times });
        pass.SetPipeline(_viewPipeline);
        pass.SetBindGroup(0, _viewGroup);
        pass.DispatchWorkgroups(192 / 8, 128 / 8);
        pass.End();
    }

    private void Resize(int width, int height)
    {
        if (width == _width && height == _height) return;
        (_width, _height) = (width, height);
        _color?.Destroy();
        _hdr?.Destroy();
        _depth?.Destroy();
        _hdr = _gpu.Texture(width, height, TextureFormat.RGBA16Float, TextureUsage.RenderAttachment | TextureUsage.TextureBinding);
        _hdrView = _hdr.CreateView();
        _color = _samples > 1 ? _gpu.Texture(width, height, TextureFormat.RGBA16Float, TextureUsage.RenderAttachment, samples: (int)_samples) : null;
        _colorView = _color?.CreateView();
        _depth = _gpu.Texture(width, height, TextureFormat.Depth32Float, TextureUsage.RenderAttachment, samples: (int)_samples);
        _depthView = _depth.CreateView();
        _postGroup = _gpu.Group(_post.GetBindGroupLayout(0), (0, _hdrView), (1, _settings));
    }

    public void Render(TextureView target, int width, int height, in Camera camera, float time, bool measure = false)
    {
        Resize(width, height);
        measure &= _queries is not null;
        var local = (camera.Position - Origin).ToSingle();
        var forward = Vector3.Normalize(camera.Direction);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        float tangent = MathF.Tan(camera.FieldOfView / 2), aspect = (float)width / height;
        var projection = new Matrix4x4(1 / (tangent * aspect), 0, 0, 0, 0, 1 / tangent, 0, 0, 0, 0, 0, -1, 0, 0, 0.1f, 0);
        var viewProjection = Matrix4x4.CreateLookAt(Vector3.Zero, forward, Vector3.UnitY) * projection;
        var eye = camera.Position.ToSingle();
        var naive = Matrix4x4.CreateLookAt(eye, eye + forward, Vector3.UnitY) * projection;

        Write(0, viewProjection);
        Write(16, naive);
        for (int i = 0; i < 3; i++) Write(32 + i * 16, Cascade(i, local, forward, tangent, aspect));
        int at = 80;
        void Put(Vector4 v) { v.CopyTo(_frame, at); at += 4; }
        Put(new Vector4(right * tangent * aspect, 0));
        Put(new Vector4(up * tangent, 0));
        Put(new Vector4(forward, 0));
        Put(new Vector4(CascadeEnds[0], CascadeEnds[1], CascadeEnds[2], 0));
        Put(new Vector4(local, time));
        Put(new Vector4(Origin.ToSingle(), NaivePrecision ? 1 : 0));
        Put(new Vector4(Sun, 0));
        Put(new Vector4(10, 10, 10, 0));
        Put(new Vector4(width, height, 0, 0));
        foreach (var car in Cars) Put(car);
        _gpu.Queue.WriteBuffer(_frameBuffer, 0, _frame);

        Triangles = 0;
        DrawCalls = 0;
        PassTimestampWrites? Times(uint begin, uint end) => measure ? new PassTimestampWrites { QuerySet = _queries!, BeginningOfPassWriteIndex = begin, EndOfPassWriteIndex = end } : null;
        var encoder = _gpu.Device.CreateCommandEncoder();
        DispatchSky(encoder, Times(0, 1));

        for (int i = 0; i < 3; i++)
        {
            var pass = encoder.BeginRenderPass(new RenderPassDescriptor
            {
                ColorAttachments = [],
                DepthStencilAttachment = new RenderPassDepthStencilAttachment { View = _shadowViews[i], DepthLoadOp = LoadOp.Clear, DepthStoreOp = StoreOp.Store, DepthClearValue = 1 },
                TimestampWrites = i == 0 ? Times(2, uint.MaxValue) : i == 2 ? Times(uint.MaxValue, 3) : null
            });
            pass.SetPipeline(_carShadow);
            pass.SetBindGroup(0, _carShadowGroups[i]);
            DrawCars(pass, false);
            pass.SetPipeline(_treeShadow);
            pass.SetBindGroup(0, _treeShadowGroups[i]);
            Count(_forest.Draw(pass, local, Vector3.Zero, CascadeEnds[i] + 60, lod: i == 0 ? 0 : 1));
            pass.End();
        }

        var main = encoder.BeginRenderPass(new RenderPassDescriptor
        {
            ColorAttachments = [new RenderPassColorAttachment { View = _colorView ?? _hdrView!, ResolveTarget = _colorView is null ? null : _hdrView, LoadOp = LoadOp.Clear, StoreOp = _colorView is null ? StoreOp.Store : StoreOp.Discard }],
            DepthStencilAttachment = new RenderPassDepthStencilAttachment { View = _depthView!, DepthLoadOp = LoadOp.Clear, DepthStoreOp = StoreOp.Discard, DepthClearValue = 0 },
            TimestampWrites = Times(4, 5)
        });
        main.SetBindGroup(0, _sceneGroup);
        main.SetPipeline(_car);
        DrawCars(main, true);
        main.SetPipeline(_tree);
        Count(_forest.Draw(main, local, forward, 3600, lod: -1));
        main.SetPipeline(_terrain);
        DrawGrid(main, local, forward, right, up, tangent, aspect, water: false);
        main.SetPipeline(_grass);
        main.Draw(12, 65536);
        Count((65536 * 4, 1));
        main.SetPipeline(_water);
        DrawGrid(main, local, forward, right, up, tangent, aspect, water: true);
        main.SetPipeline(_sky);
        main.Draw(3);
        main.End();

        var post = encoder.BeginRenderPass(new RenderPassDescriptor
        {
            ColorAttachments = [new RenderPassColorAttachment { View = target, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store }],
            TimestampWrites = Times(6, 7)
        });
        post.SetPipeline(_post);
        post.SetBindGroup(0, _postGroup!);
        post.Draw(3);
        post.End();
        if (measure)
        {
            encoder.ResolveQuerySet(_queries!, 0, 8, _queryBuffer!, 0);
            encoder.CopyBufferToBuffer(_queryBuffer!, 0, _queryRead!, 0, 64);
        }
        _gpu.Submit(encoder);
    }

    private void Count((long Triangles, int Draws) drawn)
    {
        Triangles += drawn.Triangles;
        DrawCalls += drawn.Draws;
    }

    public PassTimes ReadTimes()
    {
        var t = MemoryMarshal.Cast<byte, ulong>(_gpu.Read(_queryRead!, 64)).ToArray();
        double Span(int begin, int end) => (t[end] - (double)t[begin]) / 1e6;
        return new PassTimes(Span(0, 1), Span(2, 3), Span(4, 5), Span(6, 7), (t.Max() - (double)t.Min()) / 1e6);
    }

    private void Write(int offset, Matrix4x4 matrix) => MemoryMarshal.Write(MemoryMarshal.AsBytes(_frame.AsSpan(offset, 16)), in matrix);

    private Matrix4x4 Cascade(int index, Vector3 local, Vector3 forward, float tangent, float aspect)
    {
        float near = index == 0 ? 0.1f : CascadeEnds[index - 1], far = CascadeEnds[index];
        float k = tangent * tangent * (1 + aspect * aspect);
        float distance = Math.Min(far, (near + far) / 2 * (1 + k));
        float radius = MathF.Ceiling(MathF.Sqrt((far - distance) * (far - distance) + far * far * k));
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Sun, Vector3.UnitY);
        float texel = 2 * radius / ShadowSize;
        var centre = Vector3.Transform(local + forward * distance, view);
        centre.X = MathF.Floor(centre.X / texel) * texel;
        centre.Y = MathF.Floor(centre.Y / texel) * texel;
        centre -= Vector3.Transform(local, view);
        const float Reach = 700;
        return view * Matrix4x4.CreateTranslation(-centre) * new Matrix4x4(1 / radius, 0, 0, 0, 0, 1 / radius, 0, 0, 0, 0, -0.5f / Reach, 0, 0, 0, 0.5f, 1);
    }

    private void DrawCars(RenderPassEncoder pass, bool material)
    {
        foreach (var part in _carParts)
        {
            if (material) pass.SetBindGroup(1, part.Material);
            pass.SetVertexBuffer(0, part.Vertices);
            pass.SetIndexBuffer(part.Indices, part.Format);
            pass.DrawIndexed((uint)part.IndexCount, (uint)Cars.Length);
            Count((part.IndexCount / 3 * Cars.Length, 1));
        }
    }

    private void DrawGrid(RenderPassEncoder pass, Vector3 camera, Vector3 forward, Vector3 right, Vector3 up, float tangent, float aspect, bool water)
    {
        Span<Vector3> planes = [forward * tangent * aspect + right, forward * tangent * aspect - right, forward * tangent + up, forward * tangent - up];
        for (int level = 0; level < Levels; level++)
        {
            float cell = 0.5f * MathF.Pow(2, level);
            var centre = new Vector2(MathF.Floor(camera.X / (2 * cell) + 0.5f), MathF.Floor(camera.Z / (2 * cell) + 0.5f)) * 2 * cell;
            for (int chunk = 0; chunk < 16; chunk++)
            {
                var min = centre + new Vector2((chunk & 3) * 32 - 64, (chunk >> 2) * 32 - 64) * cell;
                var low = new Vector3(min.X, water ? -1 : -30, min.Y) - camera;
                var high = new Vector3(min.X + 32 * cell, water ? 1 : level < 4 ? 400 : 2600, min.Y + 32 * cell) - camera;
                bool visible = true;
                foreach (var plane in planes)
                {
                    var corner = new Vector3(plane.X > 0 ? high.X : low.X, plane.Y > 0 ? high.Y : low.Y, plane.Z > 0 ? high.Z : low.Z);
                    if (Vector3.Dot(plane, corner) < 0) { visible = false; break; }
                }
                if (!visible) continue;
                pass.Draw(6, 1024, 0, (uint)(level << 14 | chunk << 10));
                Count((2048, 1));
            }
        }
    }
}
