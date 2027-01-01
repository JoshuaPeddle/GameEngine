using System.Numerics;

namespace GameEngine.Graphics3D;

internal readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector4 Color);

/// <summary>
/// Triangles made from parts, drawn at once however many parts it has. Its origin belongs between its feet, on the ground.
/// </summary>
public sealed class Model
{
    internal Vertex[] Vertices { get; }
    public string Name { get; }
    public Vector3 Min { get; }
    public Vector3 Max { get; }
    public int Triangles => Vertices.Length / 3;

    /// <summary>What looks like a mistake: holes, and faces that point inwards.</summary>
    public IReadOnlyList<string> Findings { get; }

    public Model(string name, params IReadOnlyList<Part> parts)
    {
        if (parts.Count == 0) throw new ArgumentException($"Model '{name}' has no parts.", nameof(parts));
        Name = name;
        var all = new List<Vertex>();
        var findings = new List<string>();
        for (int i = 0; i < parts.Count; i++)
        {
            var piece = Shapes.Build(parts[i], $"{name} part {i} ({parts[i].Shape})");
            if (!parts[i].Sheet) Inspect(piece, $"{name} part {i} ({parts[i].Shape})", findings);
            all.AddRange(piece);
            if (parts[i].MirrorX) Mirror(piece, all);
        }
        (Vertices, Findings) = ([.. all], findings);
        (Min, Max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        foreach (var v in Vertices) (Min, Max) = (Vector3.Min(Min, v.Position), Vector3.Max(Max, v.Position));
    }

    private static void Mirror(Vertex[] piece, List<Vertex> all)
    {
        static Vertex Flip(Vertex v) => v with { Position = v.Position with { X = -v.Position.X }, Normal = v.Normal with { X = -v.Normal.X } };
        for (int i = 0; i < piece.Length; i += 3) all.AddRange([Flip(piece[i]), Flip(piece[i + 2]), Flip(piece[i + 1])]);
    }

    // In a closed shape every edge is used once in each direction, and the volume is positive when the faces look outwards.
    private static void Inspect(Vertex[] piece, string what, List<string> findings)
    {
        static Vector3 Snap(Vector3 v) => new(MathF.Round(v.X, 4) + 0f, MathF.Round(v.Y, 4) + 0f, MathF.Round(v.Z, 4) + 0f);
        var edges = new Dictionary<(Vector3, Vector3), int>();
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
        int open = edges.Values.Count(uses => uses > 0);
        if (open > 0) findings.Add($"{what}: {open} open edges. Close it, or make it a sheet if it is meant to be thin.");
        else if (volume < 0) findings.Add($"{what}: faces point inwards. List each face's points counterclockwise as seen from outside.");
    }
}
