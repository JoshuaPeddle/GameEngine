using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using SkiaSharp;
using WebGpuSharp;
using GpuBuffer = WebGpuSharp.Buffer;

namespace Graphics3DSpike;

public sealed record Primitive(GpuBuffer Vertices, GpuBuffer Indices, IndexFormat Format, int IndexCount, int VertexCount, BindGroup Material);

public sealed class Glb
{
    private readonly byte[] _binary;
    private readonly JsonElement _root;
    private readonly Gpu _gpu;
    private readonly Dictionary<(int, bool), Texture> _textures = [];

    public Glb(Gpu gpu, string path)
    {
        _gpu = gpu;
        byte[] file = File.ReadAllBytes(path);
        int json = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(12));
        using var document = JsonDocument.Parse(file.AsMemory(20, json));
        _root = document.RootElement.Clone();
        int length = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(20 + json));
        _binary = file.AsSpan(28 + json, length).ToArray();
    }

    public Primitive Load(int mesh, BindGroupLayout layout, Vector4 baseColor, Vector4 factors)
    {
        var primitive = _root.GetProperty("meshes")[mesh].GetProperty("primitives")[0];
        var attributes = primitive.GetProperty("attributes");
        var positions = Accessor(attributes.GetProperty("POSITION").GetInt32(), 12);
        var normals = Accessor(attributes.GetProperty("NORMAL").GetInt32(), 12);
        var uvs = Accessor(attributes.GetProperty("TEXCOORD_0").GetInt32(), 8);
        int count = positions.Length / 12;
        var vertices = new byte[count * 32];
        for (int i = 0; i < count; i++)
        {
            positions.Slice(i * 12, 12).CopyTo(vertices.AsSpan(i * 32));
            normals.Slice(i * 12, 12).CopyTo(vertices.AsSpan(i * 32 + 12));
            uvs.Slice(i * 8, 8).CopyTo(vertices.AsSpan(i * 32 + 24));
        }
        int index = primitive.GetProperty("indices").GetInt32();
        bool wide = _root.GetProperty("accessors")[index].GetProperty("componentType").GetInt32() == 5125;
        int indexCount = _root.GetProperty("accessors")[index].GetProperty("count").GetInt32();
        var indices = Accessor(index, wide ? 4 : 2);

        var material = _root.GetProperty("materials")[primitive.GetProperty("material").GetInt32()];
        var pbr = material.GetProperty("pbrMetallicRoughness");
        var white = Solid(255, 255, 255);
        var orm = Map(pbr, "metallicRoughnessTexture", false) ?? white;
        JsonElement coat = default;
        bool hasCoat = material.TryGetProperty("extensions", out var extensions) && extensions.TryGetProperty("KHR_materials_clearcoat", out coat);
        var group = _gpu.Group(layout,
            (0, Map(pbr, "baseColorTexture", true) ?? white), (1, orm), (2, Map(material, "normalTexture", false) ?? Solid(128, 128, 255)),
            (3, Map(material, "emissiveTexture", true) ?? Solid(0, 0, 0)), (4, (hasCoat ? Map(coat, "clearcoatTexture", false) : null) ?? white),
            (5, _gpu.Buffer<Vector4>([baseColor, factors], BufferUsage.Uniform)));
        return new Primitive(_gpu.Buffer<byte>(vertices, BufferUsage.Vertex), _gpu.Buffer<byte>(indices.ToArray(), BufferUsage.Index),
            wide ? IndexFormat.Uint32 : IndexFormat.Uint16, indexCount, count, group);
    }

    private ReadOnlySpan<byte> Accessor(int index, int elementSize)
    {
        var accessor = _root.GetProperty("accessors")[index];
        var view = _root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        if (view.TryGetProperty("byteStride", out var stride) && stride.GetInt32() != elementSize) throw new NotSupportedException("Interleaved vertices.");
        return _binary.AsSpan(Offset(view) + Offset(accessor), accessor.GetProperty("count").GetInt32() * elementSize);
    }

    private static int Offset(JsonElement element) => element.TryGetProperty("byteOffset", out var offset) ? offset.GetInt32() : 0;

    private Texture? Map(JsonElement parent, string name, bool srgb)
    {
        if (!parent.TryGetProperty(name, out var reference)) return null;
        int source = _root.GetProperty("textures")[reference.GetProperty("index").GetInt32()].GetProperty("source").GetInt32();
        if (_textures.TryGetValue((source, srgb), out var cached)) return cached;
        var view = _root.GetProperty("bufferViews")[_root.GetProperty("images")[source].GetProperty("bufferView").GetInt32()];
        using var data = SKData.CreateCopy(_binary.AsSpan(Offset(view), view.GetProperty("byteLength").GetInt32()));
        using var codec = SKCodec.Create(data);
        using var bitmap = SKBitmap.Decode(codec, new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        return _textures[(source, srgb)] = Upload(bitmap.GetPixelSpan().ToArray(), bitmap.Width, bitmap.Height, srgb);
    }

    private Texture Solid(byte r, byte g, byte b) => Upload([r, g, b, 255], 1, 1, false);

    private Texture Upload(byte[] pixels, int width, int height, bool srgb)
    {
        int mips = (int)Math.Log2(Math.Max(width, height)) + 1;
        var texture = _gpu.Texture(width, height, srgb ? TextureFormat.RGBA8UnormSrgb : TextureFormat.RGBA8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst, mips);
        var decode = new float[256];
        for (int i = 0; i < 256; i++) decode[i] = srgb ? MathF.Pow(i / 255f, 2.2f) : i / 255f;
        for (int mip = 0; mip < mips; mip++)
        {
            _gpu.Queue.WriteTexture(new TexelCopyTextureInfo { Texture = texture, MipLevel = (uint)mip }, pixels,
                new TexelCopyBufferLayout { BytesPerRow = (uint)width * 4, RowsPerImage = (uint)height }, new Extent3D((uint)width, (uint)height));
            int w = Math.Max(1, width / 2), h = Math.Max(1, height / 2);
            var next = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int x0 = Math.Min(x * 2, width - 1), x1 = Math.Min(x * 2 + 1, width - 1), y0 = Math.Min(y * 2, height - 1), y1 = Math.Min(y * 2 + 1, height - 1);
                        float sum = decode[pixels[(y0 * width + x0) * 4 + c]] + decode[pixels[(y0 * width + x1) * 4 + c]] + decode[pixels[(y1 * width + x0) * 4 + c]] + decode[pixels[(y1 * width + x1) * 4 + c]];
                        next[(y * w + x) * 4 + c] = (byte)MathF.Round(255f * (srgb ? MathF.Pow(sum / 4, 1 / 2.2f) : sum / 4));
                    }
            (pixels, width, height) = (next, w, h);
        }
        return texture;
    }
}
