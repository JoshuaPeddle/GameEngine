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

public readonly record struct Placed(Matrix4x4 Placing, Vector4 Tint, Vector4 Info);

public sealed class Renderer : IDisposable
{
    private const float Far = 1500;
    private const TextureUsage Out = TextureUsage.RenderAttachment | TextureUsage.CopySrc;
    private readonly Gpu _gpu;
    private readonly TextureFormat _color;
    private readonly uint _samples;
    private readonly int _shadowSize;
    private readonly GpuBuffer _frame, _look;
    private readonly BindGroup _frameGroup, _shadowGroup, _lookGroup;
    private readonly RenderPipeline _scene, _judge, _wire, _shadow, _sky, _layer, _join;
    private readonly Texture _shadowTexture;
    private readonly TextureView _shadowMap;
    private readonly Sampler _smooth;
    private readonly List<Action> _release = [];
    private readonly BindGroupLayout _layerLayout, _joinLayout;
    private readonly Dictionary<Model, (GpuBuffer Faces, GpuBuffer? Lines)> _meshes = [];
    private readonly List<(Model Model, uint First, uint Count)> _draws = [];
    private readonly Dictionary<Model, List<(Thing Thing, int Id)>> _groups = [];
    private readonly Vector4[] _lookValues = new Vector4[3];
    private Placed[] _instances = new Placed[256];
    private GpuBuffer? _instanceBuffer;
    private int _instanceRoom, _instanceCount;
    private Targets? _targets;

    // A picture blended over the 3D one in the same frame.
    public sealed class Front
    {
        public required Texture Texture { get; init; }
        public required TextureView View { get; init; }
        public required BindGroup Group { get; init; }
        internal BindGroup? Join { get; set; }
    }

    public Front? Layer { get; set; }

    // Asked for the layer at the last moment, when everything under it is recorded.
    public Func<Front?>? ChooseLayer { get; set; }
    private readonly List<Front> _fronts = [];

    public int Draws => _draws.Count;
    public long Triangles { get; private set; }

    private sealed record Targets(int Width, int Height, uint Samples, Texture Depth, TextureView DepthView, Texture? Many, TextureView? ManyView, Texture? Small, TextureView? SmallView);

    public Renderer(Gpu gpu, uint samples = 4, int shadowSize = 2048, TextureFormat color = TextureFormat.RGBA8Unorm)
    {
        (_gpu, _samples, _shadowSize, _color) = (gpu, samples, shadowSize, color);
        var module = gpu.Shader("scene");
        _frame = gpu.Buffer(Unsafe.SizeOf<Frame>(), BufferUsage.Uniform | BufferUsage.CopyDst);
        _look = gpu.Buffer(48, BufferUsage.Uniform | BufferUsage.CopyDst);
        _shadowTexture = gpu.Texture(shadowSize, shadowSize, TextureFormat.Depth32Float, TextureUsage.RenderAttachment | TextureUsage.TextureBinding);
        _shadowMap = _shadowTexture.CreateView();
        _smooth = gpu.Device.CreateSampler(new SamplerDescriptor { MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear })!;
        var compare = gpu.Device.CreateSampler(new SamplerDescriptor { MagFilter = FilterMode.Linear, MinFilter = FilterMode.Linear, Compare = CompareFunction.LessEqual })!;

        BindGroupLayoutEntry frame = new() { Binding = 0, Visibility = ShaderStage.Vertex | ShaderStage.Fragment, Buffer = new() { Type = BufferBindingType.Uniform } };
        _release.Add(() => { Lifetime.Free(module); Lifetime.Free(compare); });
        BindGroupLayout Layout(params BindGroupLayoutEntry[] entries)
        {
            var made = gpu.Device.CreateBindGroupLayout(new BindGroupLayoutDescriptor { Entries = entries });
            _release.Add(() => Lifetime.Free(made));
            return made;
        }
        var frameLayout = Layout(frame, new() { Binding = 1, Visibility = ShaderStage.Fragment, Texture = new() { SampleType = TextureSampleType.Depth } }, new() { Binding = 2, Visibility = ShaderStage.Fragment, Sampler = new() { Type = SamplerBindingType.Comparison } });
        var shadowLayout = Layout(frame);
        var lookLayout = Layout(new BindGroupLayoutEntry { Binding = 0, Visibility = ShaderStage.Fragment, Buffer = new() { Type = BufferBindingType.Uniform } });
        PipelineLayout Pipe(params BindGroupLayout[] groups)
        {
            var made = gpu.Device.CreatePipelineLayout(new PipelineLayoutDescriptor { BindGroupLayouts = groups });
            _release.Add(() => Lifetime.Free(made));
            return made;
        }

        static VertexAttribute At(VertexFormat format, ulong offset, uint location) => new() { Format = format, Offset = offset, ShaderLocation = location };
        VertexBufferLayout[] buffers =
        [
            new() { ArrayStride = 40, Attributes = new[] { At(VertexFormat.Float32x3, 0, 0), At(VertexFormat.Float32x3, 12, 1), At(VertexFormat.Float32x4, 24, 2) } },
            new() { ArrayStride = 96, StepMode = VertexStepMode.Instance, Attributes = Enumerable.Range(0, 6).Select(i => At(VertexFormat.Float32x4, (ulong)i * 16, (uint)i + 3)).ToArray() }
        ];
        var over = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha };
        RenderPipeline Pipeline(PipelineLayout? layout, string vertex, string? fragment, uint sampleCount, CullMode cull = CullMode.None, PrimitiveTopology shape = PrimitiveTopology.TriangleList, bool mesh = true, bool depth = true, bool blend = false, params TextureFormat[] targets) =>
            gpu.Device.CreateRenderPipelineSync(new RenderPipelineDescriptor
            {
                Layout = layout,
                Vertex = new VertexState { Module = module, EntryPoint = vertex, Buffers = mesh ? buffers : [] },
                Primitive = new PrimitiveState { Topology = shape, CullMode = cull },
                DepthStencil = !depth ? null : new DepthStencilState
                {
                    Format = TextureFormat.Depth32Float, DepthWriteEnabled = mesh ? OptionalBool.True : OptionalBool.False, DepthCompare = blend ? CompareFunction.Always : CompareFunction.LessEqual,
                    DepthBias = fragment is null ? 2 : 0, DepthBiasSlopeScale = fragment is null ? 2 : 0
                },
                Multisample = new MultisampleState { Count = sampleCount },
                Fragment = fragment is null ? null : new FragmentState { Module = module, EntryPoint = fragment, Targets = targets.Select(t => new ColorTargetState { Format = t, Blend = blend ? new BlendState { Color = over, Alpha = over } : null }).ToArray() }
            });
        _scene = Pipeline(Pipe(frameLayout), "sceneVertex", "sceneFragment", samples, CullMode.Back, targets: color);
        _wire = Pipeline(Pipe(frameLayout), "sceneVertex", "wireFragment", samples, shape: PrimitiveTopology.LineList, targets: color);
        _sky = Pipeline(Pipe(frameLayout, lookLayout), "skyVertex", "skyFragment", samples, mesh: false, targets: color);
        _judge = Pipeline(Pipe(frameLayout), "sceneVertex", "judgeFragment", 1, targets: [color, TextureFormat.RG32Float]);
        _shadow = Pipeline(Pipe(shadowLayout), "shadowVertex", null, 1);
        _layer = Pipeline(null, "coverVertex", "layerFragment", samples, mesh: false, blend: true, targets: color);
        _join = Pipeline(null, "coverVertex", "joinFragment", 1, mesh: false, depth: false, targets: color);
        (_layerLayout, _joinLayout) = (_layer.GetBindGroupLayout(0), _join.GetBindGroupLayout(0));
        _release.Add(() => { Lifetime.Free(_layerLayout); Lifetime.Free(_joinLayout); });
        _frameGroup = gpu.Group(frameLayout, (0, _frame), (1, _shadowMap), (2, compare));
        _shadowGroup = gpu.Group(shadowLayout, (0, _frame));
        _lookGroup = gpu.Group(lookLayout, (0, _look));
        gpu.ThrowOnError();
    }

    public Front MakeFront(Texture texture)
    {
        var view = texture.CreateView();
        var front = new Front { Texture = texture, View = view, Group = _gpu.Group(_layerLayout, (0, view), (1, _smooth)) };
        _fronts.Add(front);
        return front;
    }

    // Everything but the texture, which belongs to whoever made it.
    public void DropFront(Front front)
    {
        if (front.Join is not null) Lifetime.Free(front.Join);
        Lifetime.Free(front.Group);
        Lifetime.Free(front.View);
        _fronts.Remove(front);
        if (Layer == front) Layer = null;
    }

    private void DropJoin()
    {
        foreach (var front in _fronts)
        {
            if (front.Join is not null) Lifetime.Free(front.Join);
            front.Join = null;
        }
    }

    private (GpuBuffer Faces, GpuBuffer? Lines) Mesh(Model model, bool lines)
    {
        if (_meshes.TryGetValue(model, out var mesh) && (!lines || mesh.Lines is not null)) return mesh;
        var v = model.Vertices;
        GpuBuffer? edges = null;
        if (lines)
        {
            var list = new List<Vertex>();
            for (int i = 0; i < v.Length; i += 3) list.AddRange([v[i], v[i + 1], v[i + 1], v[i + 2], v[i + 2], v[i]]);
            edges = _gpu.Buffer<Vertex>(list.ToArray(), BufferUsage.Vertex);
        }
        return _meshes[model] = (mesh.Faces ?? _gpu.Buffer<Vertex>(v, BufferUsage.Vertex), edges);
    }

    private Targets Sized(int width, int height, uint samples, bool small)
    {
        if (_targets is { } t && t.Width == width && t.Height == height && t.Samples == samples && t.Small is not null == small) return t;
        DropTargets();
        var depth = _gpu.Texture(width, height, TextureFormat.Depth32Float, TextureUsage.RenderAttachment, samples: (int)samples);
        var many = samples > 1 ? _gpu.Texture(width, height, _color, TextureUsage.RenderAttachment, samples: (int)samples) : null;
        var reduced = small ? _gpu.Texture(width, height, _color, TextureUsage.RenderAttachment | TextureUsage.TextureBinding) : null;
        return _targets = new Targets(width, height, samples, depth, depth.CreateView(), many, many?.CreateView(), reduced, reduced?.CreateView());
    }

    private void DropTargets()
    {
        DropJoin();
        if (_targets is not { } t) return;
        foreach (var view in new[] { t.DepthView, t.ManyView, t.SmallView }) if (view is not null) Lifetime.Free(view);
        foreach (var texture in new[] { t.Depth, t.Many, t.Small }) if (texture is not null) { texture.Destroy(); Lifetime.Free(texture); }
        _targets = null;
    }

    private void Gather(World3D world)
    {
        foreach (var group in _groups.Values) group.Clear();
        for (int i = 0; i < world.Things.Count; i++)
        {
            var thing = world.Things[i];
            if (!_groups.TryGetValue(thing.Model, out var group)) _groups[thing.Model] = group = [];
            group.Add((thing, i + 1));
        }
        if (_instances.Length < world.Things.Count) _instances = new Placed[world.Things.Count * 2];
        _draws.Clear();
        _instanceCount = 0;
        Triangles = 0;
        foreach (var (model, group) in _groups)
        {
            if (group.Count == 0) continue;
            _draws.Add((model, (uint)_instanceCount, (uint)group.Count));
            Triangles += (long)model.Triangles * group.Count;
            foreach (var (thing, id) in group) _instances[_instanceCount++] = new Placed(thing.Placing, new Vector4(thing.Tint, 1), new Vector4(id, thing.Checker, 0, 0));
        }
        if (_instanceBuffer is null || _instanceRoom < _instanceCount)
        {
            if (_instanceBuffer is not null) { _instanceBuffer.Destroy(); Lifetime.Free(_instanceBuffer); }
            _instanceRoom = Math.Max(256, _instanceCount * 3 / 2);
            _instanceBuffer = _gpu.Buffer(_instanceRoom * Unsafe.SizeOf<Placed>(), BufferUsage.Vertex | BufferUsage.CopyDst);
        }
        if (_instanceCount > 0) _gpu.Queue.WriteBuffer(_instanceBuffer, 0, (ReadOnlySpan<Placed>)_instances.AsSpan(0, _instanceCount));
    }

    // Draws the world, and the layer over it, into the given picture. With a scale below 1 only the 3D part is drawn smaller.
    public void Draw(CommandEncoder encoder, World3D world, in Camera3D camera, TextureView output, int width, int height, float scale = 1, Look look = Look.Lit, TextureView? data = null, float shadowReach = 60, float depthReach = 60)
    {
        int w = Math.Max(1, (int)MathF.Round(width * scale)), h = Math.Max(1, (int)MathF.Round(height * scale));
        bool judge = look is Look.Things or Look.Depth or Look.Faces, small = scale < 1;
        var (right, up, forward) = camera.Axes();
        float tangent = MathF.Tan(camera.View * MathF.PI / 360), aspect = (float)width / height;
        var view = Matrix4x4.CreateLookAt(camera.At, camera.Target, up) * Matrix4x4.CreatePerspectiveFieldOfView(camera.View * MathF.PI / 180, aspect, 0.05f, Far);

        var (sunX, sunZ) = MathF.SinCos((world.Sun?.Heading ?? 0) * MathF.PI / 180);
        var (sunY, level) = MathF.SinCos((world.Sun?.Height ?? 90) * MathF.PI / 180);
        var sun = new Vector3(sunX * level, sunY, -sunZ * level);
        float strength = world.Sun?.Strength ?? 0;
        var centre = camera.At + forward * (shadowReach * 0.5f);
        var shadow = Matrix4x4.CreateLookAt(centre + sun * 200, centre, MathF.Abs(sun.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY) * Matrix4x4.CreateOrthographic(shadowReach * 1.4f, shadowReach * 1.4f, 1, 400);

        static Vector4 Linear(string hex) { var c = Model.Colour(hex); return new Vector4(MathF.Pow(c.X, 2.2f), MathF.Pow(c.Y, 2.2f), MathF.Pow(c.Z, 2.2f), 0); }
        int lamps = Math.Min(8, world.Lamps.Count);
        if (world.Lamps.Count > 8) { var eye = camera.At; world.Lamps.Sort((a, b) => Vector3.DistanceSquared(a.At, eye).CompareTo(Vector3.DistanceSquared(b.At, eye))); }
        var frame = new Frame
        {
            View = view, Shadow = shadow, Eye = new Vector4(camera.At, 1), Sun = new Vector4(sun, look == Look.Depth ? depthReach : shadowReach * 2 / _shadowSize), SunColor = new Vector4(new Vector3(1, 0.95f, 0.86f) * strength, strength > 0 ? 1 : 0),
            SkyTop = Linear(world.Sky.Top), Horizon = Linear(world.Sky.Horizon), Ambient = new Vector4(new Vector3(world.Sky.Ambient), (int)look),
            Fog = new Vector4(world.Fog?.Start ?? 0, world.Fog?.End ?? 1, world.Fog?.Strength ?? 0, lamps)
        };
        for (int i = 0; i < lamps; i++) (frame.Lights[i * 2], frame.Lights[i * 2 + 1]) = (new Vector4(world.Lamps[i].At, world.Lamps[i].Reach), Linear(world.Lamps[i].Color) * world.Lamps[i].Strength);
        _gpu.Queue.WriteBuffer(_frame, 0, MemoryMarshal.CreateReadOnlySpan(ref frame, 1));
        (_lookValues[0], _lookValues[1], _lookValues[2]) = (new Vector4(right * tangent * aspect, 0), new Vector4(up * tangent, 0), new Vector4(forward, 0));
        _gpu.Queue.WriteBuffer(_look, 0, _lookValues);
        Gather(world);
        var targets = Sized(w, h, judge ? 1 : _samples, small);

        if (look == Look.Lit && strength > 0)
        {
            var pass = encoder.BeginRenderPass(new RenderPassDescriptor { ColorAttachments = [], DepthStencilAttachment = new RenderPassDepthStencilAttachment { View = _shadowMap, DepthLoadOp = LoadOp.Clear, DepthStoreOp = StoreOp.Store, DepthClearValue = 1 } });
            pass.SetPipeline(_shadow);
            pass.SetBindGroup(0, _shadowGroup);
            Meshes(pass, false);
            pass.End();
        }
        var resolved = small ? targets.SmallView! : output;
        RenderPassColorAttachment first = new() { View = targets.ManyView ?? resolved, ResolveTarget = targets.ManyView is null ? null : resolved, LoadOp = LoadOp.Clear, StoreOp = targets.ManyView is null ? StoreOp.Store : StoreOp.Discard, ClearValue = new Color(0.1, 0.11, 0.13, 1) };
        var main = encoder.BeginRenderPass(new RenderPassDescriptor
        {
            ColorAttachments = data is null ? [first] : [first, new RenderPassColorAttachment { View = data, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store }],
            DepthStencilAttachment = new RenderPassDepthStencilAttachment { View = targets.DepthView, DepthLoadOp = LoadOp.Clear, DepthStoreOp = StoreOp.Discard, DepthClearValue = 1 }
        });
        main.SetBindGroup(0, _frameGroup);
        main.SetPipeline(judge ? _judge : look == Look.Wire ? _wire : _scene);
        Meshes(main, look == Look.Wire);
        if (look == Look.Lit)
        {
            main.SetPipeline(_sky);
            main.SetBindGroup(1, _lookGroup);
            main.Draw(3);
        }
        if (ChooseLayer is not null && !judge) Layer = ChooseLayer();
        if (Layer is not null && !judge && !small)
        {
            main.SetPipeline(_layer);
            main.SetBindGroup(0, Layer.Group);
            main.Draw(3);
        }
        main.End();
        if (!small) return;
        if (Layer is null) throw new InvalidOperationException("A reduced picture needs a layer to be joined with.");
        Layer.Join ??= _gpu.Group(_joinLayout, (0, targets.SmallView!), (1, _smooth), (2, Layer.View));
        var join = encoder.BeginRenderPass(new RenderPassDescriptor { ColorAttachments = [new RenderPassColorAttachment { View = output, LoadOp = LoadOp.Clear, StoreOp = StoreOp.Store }] });
        join.SetPipeline(_join);
        join.SetBindGroup(0, Layer.Join);
        join.Draw(3);
        join.End();
    }

    private void Meshes(RenderPassEncoder pass, bool lines)
    {
        pass.SetVertexBuffer(1, _instanceBuffer!);
        foreach (var (model, first, count) in _draws)
        {
            var mesh = Mesh(model, lines);
            pass.SetVertexBuffer(0, lines ? mesh.Lines! : mesh.Faces);
            pass.Draw((uint)model.Vertices.Length * (lines ? 2u : 1u), count, 0, first);
        }
    }

    public Picture Render(World3D world, Camera3D camera, int width, int height, Look look = Look.Lit, float shadowReach = 60, float depthReach = 60)
    {
        bool judge = look is Look.Things or Look.Depth or Look.Faces;
        var target = _gpu.Texture(width, height, _color, Out);
        var data = judge ? _gpu.Texture(width, height, TextureFormat.RG32Float, Out) : null;
        var encoder = _gpu.Device.CreateCommandEncoder();
        Draw(encoder, world, camera, target.CreateView(), width, height, 1, look, data?.CreateView(), shadowReach, depthReach);
        _gpu.Submit(encoder);
        byte[] pixels = _gpu.ReadTexture(target, width, height, 4);
        float[]? values = data is null ? null : MemoryMarshal.Cast<byte, float>(_gpu.ReadTexture(data, width, height, 8)).ToArray();
        target.Destroy();
        data?.Destroy();
        _gpu.ThrowOnError();
        return new Picture(width, height, pixels, values, Draws, Triangles);
    }

    public void Dispose()
    {
        DropTargets();
        while (_fronts.Count > 0) DropFront(_fronts[^1]);
        foreach (var (faces, lines) in _meshes.Values) foreach (var buffer in new[] { faces, lines }) if (buffer is not null) { buffer.Destroy(); Lifetime.Free(buffer); }
        _meshes.Clear();
        foreach (var buffer in new[] { _instanceBuffer, _frame, _look }) if (buffer is not null) { buffer.Destroy(); Lifetime.Free(buffer); }
        foreach (var group in new[] { _frameGroup, _shadowGroup, _lookGroup }) Lifetime.Free(group);
        foreach (var pipeline in new[] { _scene, _judge, _wire, _shadow, _sky, _layer, _join }) Lifetime.Free(pipeline);
        Lifetime.Free(_shadowMap);
        _shadowTexture.Destroy();
        Lifetime.Free(_shadowTexture);
        Lifetime.Free(_smooth);
        foreach (var release in _release) release();
    }
}
