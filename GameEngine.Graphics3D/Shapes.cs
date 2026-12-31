using System.Numerics;

namespace GameEngine.Graphics3D;

internal static class Shapes
{
    private const float Quarter = MathF.PI / 2;

    // A point of an outline that is turned round the Y axis, with the direction its surface faces.
    private readonly record struct Rim(float Radius, float Y, float Out, float Up);

    public static Vertex[] Build(Part part, string what)
    {
        if (part.Shape != Shape.Mesh && !(part.Size is { X: > 0, Y: > 0, Z: > 0 } && float.IsFinite(part.Size.X + part.Size.Y + part.Size.Z)))
            throw new ArgumentException($"{what}: the size must be three positive numbers, width, height and depth in metres.");
        var maker = new Maker(new Vector4(Angles.Color(part.Color), part.Glow));
        var size = part.Size;
        switch (part.Shape)
        {
            case Shape.Box: Box(maker); break;
            case Shape.Wedge: Wedge(maker); break;
            case Shape.Sphere: maker.Revolve(16, Arc(10, -Quarter, Quarter, 0, 0.5f)); break;
            case Shape.Cylinder: maker.Revolve(16, [new(0, -.5f, 0, -1), new(.5f, -.5f, 0, -1), new(.5f, -.5f, 1, 0), new(.5f, .5f, 1, 0), new(.5f, .5f, 0, 1), new(0, .5f, 0, 1)]); break;
            case Shape.Cone: maker.Revolve(12, [new(0, -.5f, 0, -1), new(.5f, -.5f, 0, -1), new(.5f, -.5f, .894f, .447f), new(0, .5f, .894f, .447f)]); break;
            case Shape.Capsule:
                float radius = MathF.Min(size.X, size.Z) / 2, half = MathF.Max(size.Y / 2 - radius, 0);
                maker.Revolve(16, [.. Arc(5, -Quarter, 0, -half, radius), new(radius, -half, 1, 0), new(radius, half, 1, 0), .. Arc(5, 0, Quarter, half, radius)]);
                size = Vector3.One;
                break;
            case Shape.Ring:
                float tube = size.Z / 2, reach = size.X / 2 - tube;
                if (reach <= tube) throw new ArgumentException($"{what}: the depth is the thickness of the ring, so it must be less than half its width.");
                maker.Revolve(32, [.. Arc(8, 0, MathF.Tau, 0, 1).Select(p => new Rim(reach + p.Out * tube, p.Up * tube, p.Out, p.Up))]);
                maker.Turn(v => new Vector3(v.X, -v.Z * (size.Y / size.X), v.Y));
                size = Vector3.One;
                break;
            case Shape.Mesh: Mesh(maker, part, what); size = Vector3.One; break;
            default: throw new ArgumentOutOfRangeException(nameof(part), part.Shape, what);
        }
        var turn = Angles.Turned(part.Turn.Y, part.Turn.X, part.Turn.Z);
        var inverse = new Vector3(1 / size.X, 1 / size.Y, 1 / size.Z);
        return [.. maker.Made.Select(v => v with { Position = Vector3.Transform(v.Position * size, turn) + part.At, Normal = Vector3.TransformNormal(Vector3.Normalize(v.Normal * inverse), turn) })];
    }

    private static void Box(Maker maker)
    {
        foreach (var n in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            foreach (float side in new[] { -0.5f, 0.5f })
            {
                Vector3 u = new(n.Y, n.Z, n.X), v = new(n.Z, n.X, n.Y), o = n * side;
                maker.Quad(o - (u + v) * 0.5f, o + (u - v) * 0.5f, o + (u + v) * 0.5f, o + (v - u) * 0.5f, n * side * 2);
            }
    }

    private static void Wedge(Maker maker)
    {
        Vector3 a = new(-.5f, -.5f, -.5f), b = new(.5f, -.5f, -.5f), c = new(.5f, -.5f, .5f), d = new(-.5f, -.5f, .5f), e = new(-.5f, .5f, 0), f = new(.5f, .5f, 0);
        maker.Quad(a, b, c, d, -Vector3.UnitY);
        maker.Quad(a, b, f, e, Vector3.Normalize(new Vector3(0, .5f, -1)));
        maker.Quad(d, c, f, e, Vector3.Normalize(new Vector3(0, .5f, 1)));
        maker.Triangle(a, d, e, -Vector3.UnitX, -Vector3.UnitX, -Vector3.UnitX);
        maker.Triangle(b, c, f, Vector3.UnitX, Vector3.UnitX, Vector3.UnitX);
    }

    private static void Mesh(Maker maker, Part part, string what)
    {
        if (part.Points.Count < 3 || part.Faces.Count == 0) throw new ArgumentException($"{what}: a mesh needs at least three points and one face.");
        for (int f = 0; f < part.Faces.Count; f++)
        {
            int[] face = part.Faces[f];
            if (face.Length < 3 || face.Any(i => i < 0 || i >= part.Points.Count))
                throw new ArgumentException($"{what}: face {f} must name at least three points, from 0 to {part.Points.Count - 1}.");
            for (int i = 1; i + 1 < face.Length; i++)
            {
                Vector3 a = part.Points[face[0]], b = part.Points[face[i]], c = part.Points[face[i + 1]];
                var normal = Vector3.Cross(b - a, c - a);
                if (normal.LengthSquared() < 1e-12f) continue;
                normal = Vector3.Normalize(normal);
                maker.Triangle(a, b, c, normal, normal, normal);
                if (part.Sheet) maker.Triangle(a, c, b, -normal, -normal, -normal);
            }
        }
        if (maker.Made.Count == 0) throw new ArgumentException($"{what}: its faces have no area.");
    }

    // Two entries for each step, because the outline is read in pairs and neighbours may face different ways.
    private static Rim[] Arc(int steps, float from, float to, float centre, float radius) =>
        [.. Enumerable.Range(0, steps).SelectMany(i => new[] { i, i + 1 }).Select(i =>
        {
            var (sin, cos) = MathF.SinCos(from + (to - from) * i / steps);
            return new Rim(MathF.Abs(cos) * radius < 1e-5f ? 0 : cos * radius, centre + sin * radius, cos, sin);
        })];

    private sealed class Maker(Vector4 color)
    {
        public List<Vertex> Made { get; } = [];

        public void Turn(Func<Vector3, Vector3> how)
        {
            for (int i = 0; i < Made.Count; i++) Made[i] = Made[i] with { Position = how(Made[i].Position), Normal = Vector3.Normalize(how(Made[i].Normal)) };
        }

        public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc)
        {
            var face = Vector3.Cross(b - a, c - a);
            if (face.LengthSquared() < 1e-12f) return;
            if (Vector3.Dot(face, na + nb + nc) < 0) (b, c, nb, nc) = (c, b, nc, nb);
            Made.AddRange([new(a, na, color), new(b, nb, color), new(c, nc, color)]);
        }

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
        {
            Triangle(a, b, c, normal, normal, normal);
            Triangle(a, c, d, normal, normal, normal);
        }

        public void Revolve(int slices, Rim[] outline)
        {
            for (int k = 0; k + 1 < outline.Length; k += 2)
                for (int s = 0; s < slices; s++)
                {
                    var (sin0, cos0) = MathF.SinCos(MathF.Tau * s / slices);
                    var (sin1, cos1) = MathF.SinCos(MathF.Tau * ((s + 1) % slices) / slices);
                    var (p, q) = (outline[k], outline[k + 1]);
                    static Vector3 At(Rim r, float sin, float cos) => new(r.Radius * sin, r.Y, r.Radius * cos);
                    static Vector3 Facing(Rim r, float sin, float cos) => new(r.Out * sin, r.Up, r.Out * cos);
                    Triangle(At(p, sin0, cos0), At(p, sin1, cos1), At(q, sin1, cos1), Facing(p, sin0, cos0), Facing(p, sin1, cos1), Facing(q, sin1, cos1));
                    Triangle(At(p, sin0, cos0), At(q, sin1, cos1), At(q, sin0, cos0), Facing(p, sin0, cos0), Facing(q, sin1, cos1), Facing(q, sin0, cos0));
                }
        }
    }
}
