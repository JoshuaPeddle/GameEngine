using System.Numerics;

namespace GameEngine.Graphics3D;

public enum Shape { Box, Wedge, Sphere, Cylinder, Cone, Capsule, Ring, Mesh }

/// <summary>
/// One piece of a <see cref="Model"/>. A shape fills the box given by <paramref name="Size"/>: width, height and depth in metres,
/// centred on <paramref name="At"/>. <see cref="Shape.Mesh"/> takes its points and faces as they are.
/// </summary>
/// <param name="Turn">Pitch, heading and roll in degrees.</param>
/// <param name="Glow">Light of its own, from 0 for none.</param>
/// <param name="MirrorX">Also adds the same piece on the other side of X = 0.</param>
/// <param name="Sheet">Thin and seen from both sides, so it need not be closed.</param>
public sealed record Part(Shape Shape, Vector3 Size, string Color = "#ffffff")
{
    public Vector3 At { get; init; }
    public Vector3 Turn { get; init; }
    public float Glow { get; init; }
    public bool MirrorX { get; init; }
    public bool Sheet { get; init; }
    public IReadOnlyList<Vector3> Points { get; init; } = [];
    public IReadOnlyList<int[]> Faces { get; init; } = [];
}
