using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Graphics3DSpike;
using WebGpuSharp;
using GpuBuffer = WebGpuSharp.Buffer;

namespace Headless3D;

public enum Look { Lit, Things, Depth, Faces, Wire }

public sealed record Picture(int Width, int Height, byte[] Pixels, float[]? Data, int Draws, long Triangles);

[InlineArray(16)] public struct Lights { private Vector4 _first; }

[StructLayout(LayoutKind.Sequential)]
public struct Frame
{
    public Matrix4x4 View, Shadow;
    public Vector4 Eye, Sun, SunColor, SkyTop, Horizon, Ambient, Fog;
    public Lights Lights;
}

public readonly record struct Instance(Matrix4x4 Placing, Vector4 Tint, Vector4 Info);

public sealed class Renderer
{
    private const TextureFormat Color = TextureFormat.RGBA8Unorm;
    private const float Far = 1500;
    private readonly Gpu _gpu;
    private readonly uint _samples;
    private readonly int _shadowSize;
    private readonly GpuBuffer _frame, _look;
    private readonly BindGroupLayout _frameLayout, _shadowLayout, _lookLayout;
    private readonly RenderPipeline _scene, _judge, _wire, _shadow, _sky;
    private readonly TextureView _shadowMap;
    private readonly Sampler _compare;
    private readonly Dictionary<Model, (GpuBuffer Faces, GpuBuffer Lines)> _meshes = [];

    public Renderer(Gpu gpu, uint samples = 4, int shadowSize = 2048)
    {
        (_gpu, _samples, _shadowSize) = (gpu, samples, shadowSize);
        var module = gpu.Shader("scene");
        _frame = gpu.Buffer(Unsafe.SizeOf<Frame>(), BufferUsage.Uniform | BufferUsage.CopyDst);
        _look = gpu.Buffer(48, BufferUsage.Uniform | BufferUsage.CopyDst);
        _shadowMap = gpu.Texture(shadowSize, shadowSize, TextureFormat.Depth32Float, TextureUsage.RenderAttachment | TextureUsage.TextureBinding).CreateView();
        _compare = gpu.Device.CreateSampler(new SamplerDescriptor { MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear, Compare = CompareFunction.LessEqual })!;

        const ShaderStage Both = ShaderStage.Vertex | ShaderStage.Fragment;
        BindGroupLayoutEntry frame = new() { Binding = 0, Visibility = Both, Buffer = new() { Type = BufferBindingType.Uniform } }, instances = new() { Binding = 1, Visibility = ShaderStage.Vertex, Buffer = new() { Type = BufferBindingType.ReadOnlyStorage } };
        BindGroupLayout Layout(params BindGroupLayoutEntry[] entries) => gpu.Device.CreateBindGroupLayout(new BindGroupLayoutDescriptor { Entries = entries });
        _frameLayout = Layout(frame, instances, new() { Binding = 2, Visibility = ShaderStage.Fragment, Texture = new() { SampleType = TextureSampleType.Depth } }, new() { Binding = 3, Visibility = ShaderStage.Fragment, Sampler = new() { Type = SamplerBindingType.Comparison } });
        _shadowLayout = Layout(frame, instances);
        _lookLayout = Layout(new BindGroupLayoutEntry { Binding = 0, Visibility = ShaderStage.Fragment, Buffer = new() { Type = BufferBindingType.Uniform } });
        PipelineLayout Pipe(params BindGroupLayout[] groups) => gpu.Device.CreatePipelineLayout(new PipelineLayoutDescriptor { BindGroupLayouts = groups });

        VertexBufferLayout[] buffers =
        [
            new()
            {
                ArrayStride = 40,
                Attributes = new VertexAttribute[]
                {
                    new() { Format = VertexFormat.Float32x3, Offset = 0, ShaderLocation = 0 }, new() { Format = VertexFormat.Float32x3, Offset = 12, ShaderLocation = 1 }, new() { Format = VertexFormat.Float32x4, Offset = 24, ShaderLocation = 2 }
                }
            }
        ];
        RenderPipeline Pipeline(PipelineLayout layout, string vertex, string? fragment, uint sampleCount, CullMode cull, PrimitiveTopology shape = PrimitiveTopology.TriangleList, bool sky = false, params TextureFormat[] targets) =>
            gpu.Device.CreateRenderPipelineSync(new RenderPipelineDescriptor
            {
                Layout = layout,
                Vertex = new VertexState { Module = module, EntryPoint = vertex, Buffers = sky ? [] : buffers },
                Primitive = new PrimitiveState { Topology = shape, CullMode = cull },
                DepthStencil = new DepthStencilState { Format = TextureFormat.Depth32Float, DepthWriteEnabled = sky ? OptionalBool.False : OptionalBool.True, DepthCompare = CompareFunction.LessEqual, DepthBias = fragment is null ? 2 : 0, DepthBiasSlopeScale = fragment is null ? 2 : 0 },
                Multisample = new MultisampleState { Count = sampleCount },
                Fragment = fragment is null ? null : new FragmentState { Module = module, EntryPoint = fragment, Targets = targets.Select(t => new ColorTargetState { Format = t }).ToArray() }
            });
        _scene = Pipeline(Pipe(_frameLayout), "sceneVertex", "sceneFragment", samples, CullMode.Back, targets: Color);
        _wire = Pipeline(Pipe(_frameLayout), "sceneVertex", "wireFragment", samples, CullMode.None, PrimitiveTopology.LineList, targets: Color);
        _sky = Pipeline(Pipe(_frameLayout, _lookLayout), "skyVertex", "skyFragment", samples, CullMode.None, sky: true, targets: Color);
        _judge = Pipeline(Pipe(_frameLayout), "sceneVertex", "judgeFragment", 1, CullMode.None, targets: [Color, TextureFormat.RG32Float]);
        _shadow = Pipeline(Pipe(_shadowLayout), "shadowVertex", null, 1, CullMode.None);
        gpu.ThrowOnError();
    }

    private (GpuBuffer Faces, GpuBuffer Lines) Mesh(Model model)
    {
        if (_meshes.TryGetValue(model, out var mesh)) return mesh;
        var v = model.Vertices;
        var lines = new List<Vertex>();
        for (int i = 0; i < v.Length; i += 3) lines.AddRange([v[i], v[i + 1], v[i + 1], v[i + 2], v[i + 2], v[i]]);
        return _meshes[model] = (_gpu.Buffer<Vertex>(v, BufferUsage.Vertex), _gpu.Buffer<Vertex>(lines.ToArray(), BufferUsage.Vertex));
    }

    public Picture Render(World3D world, Camera3D camera, int width, int height, Look look = Look.Lit, float shadowReach = 60, float depthReach = 60)
    {
        var forward = Vector3.Normalize(camera.Target - camera.At);
        var right = MathF.Abs(forward.Y) > 0.999f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        float tangent = MathF.Tan(camera.View * MathF.PI / 360), aspect = (float)width / height;
        var view = Matrix4x4.CreateLookAt(camera.At, camera.Target, up) * Matrix4x4.CreatePerspectiveFieldOfView(camera.View * MathF.PI / 180, aspect, 0.05f, Far);

        var (sunX, sunZ) = MathF.SinCos((world.Sun?.Heading ?? 0) * MathF.PI / 180);
        var (sunY, level) = MathF.SinCos((world.Sun?.Height ?? 90) * MathF.PI / 180);
        var sun = new Vector3(sunX * level, sunY, -sunZ * level);
        float strength = world.Sun?.Strength ?? 0;
        var centre = camera.At + forward * (shadowReach * 0.5f);
        var shadow = Matrix4x4.CreateLookAt(centre + sun * 200, centre, MathF.Abs(sun.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY) * Matrix4x4.CreateOrthographic(shadowReach * 1.4f, shadowReach * 1.4f, 1, 400);

        static Vector4 Linear(string hex) { var c = Model.Colour(hex); return new Vector4(MathF.Pow(c.X, 2.2f), MathF.Pow(c.Y, 2.2f), MathF.Pow(c.Z, 2.2f), 0); }
        var lamps = world.Lamps.OrderBy(l => Vector3.DistanceSquared(l.At, camera.At)).Take(8).ToArray();
        var frame = new Frame
        {
            View = view, Shadow = shadow, Eye = new Vector4(camera.At, 1), Sun = new Vector4(sun, look == Look.Depth ? depthReach : shadowReach * 2 / _shadowSize), SunColor = new Vector4(new Vector3(1, 0.95f, 0.86f) * strength, strength > 0 ? 1 : 0),
            SkyTop = Linear(world.Sky.Top), Horizon = Linear(world.Sky.Horizon), Ambient = new Vector4(new Vector3(world.Sky.Ambient), (int)look),
            Fog = new Vector4(world.Fog?.Start ?? 0, world.Fog?.End ?? 1, world.Fog?.Strength ?? 0, lamps.Length)
        };
        for (int i = 0; i < lamps.Length; i++) (frame.Lights[i * 2], frame.Lights[i * 2 + 1]) = (new Vector4(lamps[i].At, lamps[i].Reach), Linear(lamps[i].Color) * lamps[i].Strength);
        _gpu.Queue.WriteBuffer(_frame, 0, MemoryMarshal.CreateReadOnlySpan(ref frame, 1));
        _gpu.Queue.WriteBuffer(_look, 0, new[] { new Vector4(right * tangent * aspect, 0), new Vector4(up * tangent, 0), new Vector4(forward, 0) });

        var instances = new List<Instance>();
        var draws = new List<(Model Model, uint First, uint Count)>();
        foreach (var group in world.Things.Select((thing, id) => (thing, id)).GroupBy(t => t.thing.Model))
        {
            draws.Add((group.Key, (uint)instances.Count, (uint)group.Count()));
            instances.AddRange(group.Select(t => new Instance(t.thing.Placing, Vector4.One, new Vector4(t.id + 1, t.thing.Checker, 0, 0))));
        }
        using var storage = new Freed(_gpu.Buffer<Instance>(instances.ToArray(), BufferUsage.Storage));

        bool judge = look is Look.Things or Look.Depth or Look.Faces;
        uint samples = judge ? 1 : _samples;
        const TextureUsage Out = TextureUsage.RenderAttachment | TextureUsage.CopySrc;
        var target = _gpu.Texture(width, height, Color, Out);
        var depth = _gpu.Texture(width, height, TextureFormat.Depth32Float, TextureUsage.RenderAttachment, samples: (int)samples);
        var data = judge ? _gpu.Texture(width, height, TextureFormat.RG32Float, Out) : null;
        var many = samples > 1 ? _gpu.Texture(width, height, Color, TextureUsage.RenderAttachment, samples: (int)samples) : null;

        void Draw(RenderPassEncoder pass, bool lines)
        {
            foreach (var (model, first, count) in draws)
            {
                pass.SetVertexBuffer(0, lines ? Mesh(model).Lines : Mesh(model).Faces);
                pass.Draw((uint)model.Vertices.Length * (lines ? 2u : 1u), count, 0, first);
            }
        }

        var encoder = _gpu.Device.CreateCommandEncoder();
        if (look == Look.Lit && strength > 0)
        {
            var pass = encoder.BeginRenderPass(new RenderPassDescriptor { ColorAttachments = [], DepthStencilAttachment = new RenderPassDepthStencilAttachment { View = _shadowMap, DepthLoadOp = LoadOp.Clear, DepthStoreOp = StoreOp.Store, DepthClearValue = 1 } });
            pass.SetPipeline(_shadow);
            pass.SetBindGroup(0, _gpu.Group(_shadowLayout, (0, _frame), (1, storage.Buffer)));
            Draw(pass, false);
            pass.End();
        }
        RenderPassColorAttachment first = new() { View = (many ?? target).CreateView(), ResolveTarget = many is null ? null : target.CreateView(), LoadOp = LoadOp.Clear, StoreOp = many is null ? StoreOp.Store : StoreOp.Discard, ClearValue = new Color(0.1, 0.11, 0.13, 1) };
        var main = encoder.BeginRenderPass(new RenderPassDescriptor
        {
            ColorAttachments = data is null ? [first] : [first, new RenderPassColorAttachment { View = data.CreateView(), LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store }],
            DepthStencilAttachment = new RenderPassDepthStencilAttachment { View = depth.CreateView(), DepthLoadOp = LoadOp.Clear, DepthStoreOp = StoreOp.Discard, DepthClearValue = 1 }
        });
        main.SetBindGroup(0, _gpu.Group(_frameLayout, (0, _frame), (1, storage.Buffer), (2, _shadowMap), (3, _compare)));
        main.SetPipeline(judge ? _judge : look == Look.Wire ? _wire : _scene);
        Draw(main, look == Look.Wire);
        if (look == Look.Lit)
        {
            main.SetPipeline(_sky);
            main.SetBindGroup(1, _gpu.Group(_lookLayout, (0, _look)));
            main.Draw(3);
        }
        main.End();
        _gpu.Submit(encoder);

        byte[] pixels = _gpu.ReadTexture(target, width, height, 4);
        float[]? values = data is null ? null : MemoryMarshal.Cast<byte, float>(_gpu.ReadTexture(data, width, height, 8)).ToArray();
        foreach (var texture in new[] { target, depth, data, many }) texture?.Destroy();
        _gpu.ThrowOnError();
        return new Picture(width, height, pixels, values, draws.Count, draws.Sum(d => (long)d.Model.Triangles * d.Count));
    }

    private sealed record Freed(GpuBuffer Buffer) : IDisposable { public void Dispose() => Buffer.Destroy(); }
}
