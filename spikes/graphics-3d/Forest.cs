using System.Numerics;
using WebGpuSharp;
using GpuBuffer = WebGpuSharp.Buffer;

namespace Graphics3DSpike;

public sealed class Forest
{
    private const float CellSize = 160, Extent = 3600, NearDistance = 260;
    private readonly GpuBuffer _instances;
    private readonly (GpuBuffer Buffer, int Vertices)[] _meshes;
    private readonly List<(Vector3 Centre, int First, int Count)> _cells = [];
    public int Count { get; }

    public Forest(Gpu gpu, Func<float, float, float> height)
    {
        var random = new Random(7);
        var data = new List<Vector4>();
        for (float cz = -Extent; cz < Extent; cz += CellSize)
            for (float cx = -Extent; cx < Extent; cx += CellSize)
            {
                int first = data.Count / 2;
                float level = 0;
                for (int i = 0; i < 150; i++)
                {
                    float x = cx + random.NextSingle() * CellSize, z = cz + random.NextSingle() * CellSize, pick = random.NextSingle();
                    float grove = MathF.Sin(x / 97 + MathF.Sin(z / 151) * 2) + MathF.Sin(z / 83 + MathF.Sin(x / 131) * 2) + MathF.Sin((x + z) / 410) * 0.8f;
                    if (pick > Math.Clamp(grove * 0.5f - 0.1f, 0, 1)) continue;
                    float road = MathF.Abs(x - Renderer.RoadX(z)), h = height(x, z);
                    float steep = MathF.Abs(height(x + 6, z) - h) + MathF.Abs(height(x, z + 6) - h);
                    if (x < Renderer.RoadX(z) && road < 170 && pick > 0.05f) continue;
                    if (road < 15 || h < 2.6f || h > 750 || steep > 7) continue;
                    data.Add(new Vector4(x, h - 0.3f, z, 5 + random.NextSingle() * 7));
                    data.Add(new Vector4(random.NextSingle(), 0, 0, 0));
                    level = h;
                }
                int count = data.Count / 2 - first;
                if (count > 0) _cells.Add((new Vector3(cx + CellSize / 2, level, cz + CellSize / 2), first, count));
            }
        Count = data.Count / 2;
        _instances = gpu.Buffer<Vector4>(data.ToArray(), BufferUsage.Vertex);
        _meshes = [Mesh(gpu, 7, 11), Mesh(gpu, 3, 5)];
    }

    private static (GpuBuffer, int) Mesh(Gpu gpu, int layers, int sides)
    {
        var random = new Random(3);
        var vertices = new List<Vector4>();
        void Cone(float bottom, float top, float radius, float shadeBottom, float shadeTop, bool jagged)
        {
            var ring = new (Vector3 P, Vector3 N)[sides];
            for (int i = 0; i < sides; i++)
            {
                float a = MathF.Tau * i / sides + bottom * 5, r = radius * (jagged ? 0.72f + 0.45f * random.NextSingle() : 1);
                ring[i] = (new Vector3(MathF.Cos(a) * r, bottom - (jagged ? 0.03f * random.NextSingle() : 0), MathF.Sin(a) * r), Vector3.Normalize(new Vector3(MathF.Cos(a), 0.45f, MathF.Sin(a))));
            }
            for (int i = 0; i < sides; i++)
            {
                var (p, n) = ring[i];
                var (q, m) = ring[(i + 1) % sides];
                vertices.Add(new Vector4(p, shadeBottom)); vertices.Add(new Vector4(n, 0));
                vertices.Add(new Vector4(0, top, 0, shadeTop)); vertices.Add(new Vector4(Vector3.Normalize(n + m + Vector3.UnitY), 0));
                vertices.Add(new Vector4(q, shadeBottom)); vertices.Add(new Vector4(m, 0));
            }
        }
        Cone(0, 0.9f, 0.022f, -1, -1, false);
        for (int i = 0; i < layers; i++)
        {
            float t = (float)i / layers, bottom = 0.10f + t * 0.80f;
            Cone(bottom, Math.Min(1.05f, bottom + 1.45f / layers), 0.23f * (1 - t) + 0.035f, 1, 0.25f + 0.4f * t, true);
        }
        return (gpu.Buffer<Vector4>(vertices.ToArray(), BufferUsage.Vertex), vertices.Count / 2);
    }

    public (long Triangles, int Draws) Draw(RenderPassEncoder pass, Vector3 camera, Vector3 forward, float reach, int lod)
    {
        long triangles = 0;
        int draws = 0;
        pass.SetVertexBuffer(1, _instances);
        for (int mesh = 0; mesh < 2; mesh++)
        {
            pass.SetVertexBuffer(0, _meshes[mesh].Buffer);
            foreach (var (centre, first, count) in _cells)
            {
                var to = centre - camera;
                float distance = new Vector2(to.X, to.Z).Length();
                if (distance - CellSize > reach || (lod >= 0 ? lod != mesh : distance > NearDistance != (mesh == 1))) continue;
                if (forward != Vector3.Zero && Vector3.Dot(to, forward) < distance * 0.45f - CellSize) continue;
                pass.Draw((uint)_meshes[mesh].Vertices, (uint)count, 0, (uint)first);
                triangles += (long)_meshes[mesh].Vertices / 3 * count;
                draws++;
            }
        }
        return (triangles, draws);
    }
}
