using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Headless3D;

public sealed record Part(string Shape, float[] Size, float[]? At = null, JsonElement? Turn = null, string Color = "#ffffff", float Glow = 0, string? Mirror = null, float[][]? Points = null, int[][]? Faces = null, bool Sheet = false);
public sealed record ModelFile(string Name, Part[] Parts);

public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector4 Color);

// Every shape fills the box given by its size, so an agent can read a part's extent straight from the file.
public sealed class Model
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public string Name { get; }
    public Vertex[] Vertices { get; }
    public Vector3 Min { get; }
    public Vector3 Max { get; }
    public List<string> Findings { get; } = [];
    public int Triangles => Vertices.Length / 3;

    public Model(string name, IEnumerable<Part> parts)
    {
        Name = name;
        var all = new List<Vertex>();
        int index = 0;
        foreach (var part in parts)
        {
            var piece = Build(part);
            Inspect(part, index, piece);
            all.AddRange(piece);
            if (part.Mirror == "x") all.AddRange(Mirrored(piece));
            index++;
        }
        Vertices = [.. all];
        (Min, Max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var v in Vertices) (Min, Max) = (Vector3.Min(Min, v.Position), Vector3.Max(Max, v.Position));
    }

    public static Model Read(Stream stream)
    {
        using var opened = stream;
        var file = JsonSerializer.Deserialize<ModelFile>(opened, Json)!;
        return new Model(file.Name, file.Parts);
    }

    public static Vector4 Colour(string hex, float glow = 0)
    {
        uint value = uint.Parse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return new Vector4(value >> 16 & 255, value >> 8 & 255, value & 255, 0) * (1 / 255f) + new Vector4(0, 0, 0, glow);
    }

    public static Matrix4x4 Turned(float heading, float pitch = 0, float roll = 0)
    {
        const float Degree = MathF.PI / 180;
        return Matrix4x4.CreateRotationZ(-roll * Degree) * Matrix4x4.CreateRotationX(pitch * Degree) * Matrix4x4.CreateRotationY(-heading * Degree);
    }

    private static Matrix4x4 Turned(JsonElement? turn) => turn switch
    {
        null => Matrix4x4.Identity,
        { ValueKind: JsonValueKind.Number } heading => Turned(heading.GetSingle()),
        { } list => Turned(list[0].GetSingle(), list[1].GetSingle(), list[2].GetSingle())
    };

    private static Vertex[] Build(Part part)
    {
        var made = new List<Vertex>();
        var color = Colour(part.Color, part.Glow);
        void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc)
        {
            var face = Vector3.Cross(b - a, c - a);
            if (face.LengthSquared() < 1e-12f) return;
            if (Vector3.Dot(face, na + nb + nc) < 0) (b, c, nb, nc) = (c, b, nc, nb);
            made.AddRange([new(a, na, color), new(b, nb, color), new(c, nc, color)]);
        }
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
        {
            Triangle(a, b, c, normal, normal, normal);
            Triangle(a, c, d, normal, normal, normal);
        }
        void Revolve(int slices, params (float R, float Y, float Nr, float Ny)[] profile)
        {
            for (int k = 0; k + 1 < profile.Length; k += 2)
                for (int s = 0; s < slices; s++)
                {
                    var (sin0, cos0) = MathF.SinCos(MathF.Tau * s / slices);
                    var (sin1, cos1) = MathF.SinCos(MathF.Tau * ((s + 1) % slices) / slices);
                    var (p, q) = (profile[k], profile[k + 1]);
                    Vector3 P((float R, float Y, float Nr, float Ny) v, float sin, float cos) => new(v.R * sin, v.Y, v.R * cos);
                    Vector3 N((float R, float Y, float Nr, float Ny) v, float sin, float cos) => new(v.Nr * sin, v.Ny, v.Nr * cos);
                    Triangle(P(p, sin0, cos0), P(p, sin1, cos1), P(q, sin1, cos1), N(p, sin0, cos0), N(p, sin1, cos1), N(q, sin1, cos1));
                    Triangle(P(p, sin0, cos0), P(q, sin1, cos1), P(q, sin0, cos0), N(p, sin0, cos0), N(q, sin1, cos1), N(q, sin0, cos0));
                }
        }
        (float, float, float, float)[] Arc(int steps, float from, float to, float centre, float radius) =>
            [.. Enumerable.Range(0, steps).SelectMany(i => new[] { i, i + 1 }).Select(i =>
            {
                var (sin, cos) = MathF.SinCos(from + (to - from) * i / steps);
                return (MathF.Max(cos, 0) * radius < 1e-5f ? 0 : cos * radius, centre + sin * radius, cos, sin);
            })];

        var size = new Vector3(part.Size[0], part.Size[1], part.Size[2]);
        const float Q = MathF.PI / 2;
        switch (part.Shape)
        {
            case "box":
                foreach (var n in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
                    foreach (float side in new[] { -0.5f, 0.5f })
                    {
                        Vector3 u = new(n.Y, n.Z, n.X), v = new(n.Z, n.X, n.Y), o = n * side;
                        Quad(o - (u + v) * 0.5f, o + (u - v) * 0.5f, o + (u + v) * 0.5f, o + (v - u) * 0.5f, n * side * 2);
                    }
                break;
            case "wedge":
                Vector3 a = new(-.5f, -.5f, -.5f), b = new(.5f, -.5f, -.5f), c = new(.5f, -.5f, .5f), d = new(-.5f, -.5f, .5f), e = new(-.5f, .5f, 0), f = new(.5f, .5f, 0);
                Quad(a, b, c, d, -Vector3.UnitY);
                Quad(a, b, f, e, Vector3.Normalize(new Vector3(0, .5f, -1)));
                Quad(d, c, f, e, Vector3.Normalize(new Vector3(0, .5f, 1)));
                Triangle(a, d, e, -Vector3.UnitX, -Vector3.UnitX, -Vector3.UnitX);
                Triangle(b, c, f, Vector3.UnitX, Vector3.UnitX, Vector3.UnitX);
                break;
            case "sphere": Revolve(16, Arc(10, -Q, Q, 0, 0.5f)); break;
            case "cylinder": Revolve(16, (0, -.5f, 0, -1), (.5f, -.5f, 0, -1), (.5f, -.5f, 1, 0), (.5f, .5f, 1, 0), (.5f, .5f, 0, 1), (0, .5f, 0, 1)); break;
            case "cone": Revolve(12, (0, -.5f, 0, -1), (.5f, -.5f, 0, -1), (.5f, -.5f, .894f, .447f), (0, .5f, .894f, .447f)); break;
            case "capsule":
                float radius = MathF.Min(size.X, size.Z) / 2, half = MathF.Max(size.Y / 2 - radius, 0);
                Revolve(16, [.. Arc(5, -Q, 0, -half, radius), (radius, -half, 1, 0), (radius, half, 1, 0), .. Arc(5, 0, Q, half, radius)]);
                size = Vector3.One;
                break;
            case "ring":
                float tube = size.Z / 2, reach = size.X / 2 - tube;
                Revolve(32, [.. Arc(8, 0, MathF.Tau, 0, 1).Select(p => (reach + p.Item3 * tube, p.Item4 * tube, p.Item3, p.Item4))]);
                for (int i = 0; i < made.Count; i++) made[i] = made[i] with { Position = Upright(made[i].Position), Normal = Upright(made[i].Normal) };
                size = Vector3.One;
                break;
            case "mesh":
                foreach (int[] face in part.Faces!)
                    for (int i = 1; i + 1 < face.Length; i++)
                    {
                        Vector3 At(int k) => new(part.Points![face[k]][0], part.Points[face[k]][1], part.Points[face[k]][2]);
                        var normal = Vector3.Normalize(Vector3.Cross(At(i) - At(0), At(i + 1) - At(0)));
                        Triangle(At(0), At(i), At(i + 1), normal, normal, normal);
                        if (part.Sheet) Triangle(At(0), At(i + 1), At(i), -normal, -normal, -normal);
                    }
                break;
            default: throw new ArgumentException($"Unknown shape '{part.Shape}'. Shapes: box, wedge, sphere, cylinder, cone, capsule, ring, mesh.");
        }

        var move = part.At is { } at ? new Vector3(at[0], at[1], at[2]) : Vector3.Zero;
        var turn = Turned(part.Turn);
        var inverse = new Vector3(1 / size.X, 1 / size.Y, 1 / size.Z);
        return [.. made.Select(v => v with { Position = Vector3.Transform(v.Position * size, turn) + move, Normal = Vector3.TransformNormal(Vector3.Normalize(v.Normal * inverse), turn) })];
    }

    private static Vector3 Upright(Vector3 v) => new(v.X, -v.Z, v.Y);

    private static IEnumerable<Vertex> Mirrored(Vertex[] piece)
    {
        static Vertex Flip(Vertex v) => v with { Position = v.Position with { X = -v.Position.X }, Normal = v.Normal with { X = -v.Normal.X } };
        for (int i = 0; i < piece.Length; i += 3)
        {
            yield return Flip(piece[i]);
            yield return Flip(piece[i + 2]);
            yield return Flip(piece[i + 1]);
        }
    }

    private void Inspect(Part part, int index, Vertex[] piece)
    {
        if (part.Sheet) return;
        var edges = new Dictionary<(Vector3, Vector3), int>();
        static Vector3 Snap(Vector3 v) => new(MathF.Round(v.X, 4) + 0f, MathF.Round(v.Y, 4) + 0f, MathF.Round(v.Z, 4) + 0f);
        double volume = 0;
        for (int i = 0; i < piece.Length; i += 3)
        {
            volume += Vector3.Dot(piece[i].Position, Vector3.Cross(piece[i + 1].Position, piece[i + 2].Position));
            for (int k = 0; k < 3; k++)
            {
                Vector3 from = Snap(piece[i + k].Position), to = Snap(piece[i + (k + 1) % 3].Position);
                edges[(from, to)] = edges.GetValueOrDefault((from, to)) + 1;
                edges[(to, from)] = edges.GetValueOrDefault((to, from)) - 1;
            }
        }
        int open = edges.Values.Count(v => v > 0);
        if (open > 0) Findings.Add($"{Name} part {index} ({part.Shape}): {open} open edges; close it, or set \"sheet\": true if it is meant to be thin.");
        else if (volume < 0) Findings.Add($"{Name} part {index} ({part.Shape}): faces point inwards; list each face's points counterclockwise as seen from outside.");
    }
}
