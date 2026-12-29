using System.Numerics;
using WebGpuSharp;
using GpuBuffer = WebGpuSharp.Buffer;

namespace Graphics3DSpike;

public sealed class Forest
{
    private const float CellSize = 160, Extent = 3600;
    private static readonly float[] Ranges = [0, 150, 520, float.MaxValue];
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
        _meshes = [Conifer(gpu, 18, 10, 5), Conifer(gpu, 11, 7, 2), Conifer(gpu, 6, 5, 1)];
    }

    private static (GpuBuffer, int) Conifer(Gpu gpu, int layers, int branches, int segments)
    {
        var random = new Random(3);
        var vertices = new List<Vector4>();
        void Vertex(Vector3 position, float shade, Vector3 normal)
        {
            vertices.Add(new Vector4(position, shade));
            vertices.Add(new Vector4(Vector3.Normalize(normal), 0));
        }
        for (int i = 0; i < 5; i++)
        {
            float a = MathF.Tau * i / 5, b = MathF.Tau * (i + 1) / 5;
            var p = new Vector3(MathF.Cos(a), 0, MathF.Sin(a));
            var q = new Vector3(MathF.Cos(b), 0, MathF.Sin(b));
            Vertex(p * 0.02f, -1, p); Vertex(new Vector3(0, 0.97f, 0), -1, p + q); Vertex(q * 0.02f, -1, q);
        }
        for (int layer = 0; layer < layers; layer++)
        {
            float t = (layer + 0.5f) / layers, height = 0.10f + 0.88f * t, reach = 0.24f * MathF.Pow(1 - t, 0.85f) + 0.02f;
            for (int branch = 0; branch < branches; branch++)
            {
                float angle = MathF.Tau * (branch + 0.37f * layer + 0.35f * random.NextSingle()) / branches, length = reach * (0.75f + 0.4f * random.NextSingle());
                float rise = height + (random.NextSingle() - 0.5f) * 0.5f / layers;
                var along = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
                var side = new Vector3(-along.Z, 0, along.X);
                Vector3 Spine(float s) => along * length * s + Vector3.UnitY * (rise + length * (0.10f * s - 0.55f * s * s));
                float width = length * MathF.Tau / branches * (0.55f + 1f / segments);
                for (int i = 0; i < segments; i++)
                {
                    float s0 = (float)i / segments, s1 = (i + 1f) / segments;
                    float spread = width * (0.35f + 0.65f * MathF.Sin(MathF.PI * MathF.Min(0.5f, s1 * 0.7f))) * (1.15f - s1 * 0.85f);
                    foreach (float sign in stackalloc[] { -1f, 1f })
                    {
                        var tip = Spine(Math.Min(1, s0 + 0.55f / segments)) + side * sign * spread + along * length * 0.5f / segments - Vector3.UnitY * spread * 0.35f;
                        var normal = along * 0.55f + Vector3.UnitY * 0.75f + side * sign * 0.35f;
                        Vertex(Spine(s0), 0.25f + 0.45f * s0, normal);
                        Vertex(tip, 0.55f + 0.45f * s1, normal);
                        Vertex(Spine(s1), 0.25f + 0.55f * s1, normal);
                    }
                }
            }
        }
        return (gpu.Buffer<Vector4>(vertices.ToArray(), BufferUsage.Vertex), vertices.Count / 2);
    }

    public (long Triangles, int Draws) Draw(RenderPassEncoder pass, Vector3 camera, Vector3 forward, float reach, int lod)
    {
        long triangles = 0;
        int draws = 0;
        pass.SetVertexBuffer(1, _instances);
        for (int mesh = 0; mesh < _meshes.Length; mesh++)
        {
            pass.SetVertexBuffer(0, _meshes[mesh].Buffer);
            foreach (var (centre, first, count) in _cells)
            {
                var to = centre - camera;
                float distance = new Vector2(to.X, to.Z).Length();
                if (distance - CellSize > reach || (lod >= 0 ? lod != mesh : distance < Ranges[mesh] || distance >= Ranges[mesh + 1])) continue;
                if (forward != Vector3.Zero && Vector3.Dot(to, forward) < distance * 0.45f - CellSize) continue;
                pass.Draw((uint)_meshes[mesh].Vertices, (uint)count, 0, (uint)first);
                triangles += (long)_meshes[mesh].Vertices / 3 * count;
                draws++;
            }
        }
        return (triangles, draws);
    }
}
