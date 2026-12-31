using System.Numerics;

namespace GameEngine.Graphics3D;

/// <param name="View">How much is seen from top to bottom, in degrees.</param>
public readonly record struct Camera3D(Vector3 At, Vector3 Target, float View = 60)
{
    public (Vector3 Right, Vector3 Up, Vector3 Ahead) Axes()
    {
        var ahead = Vector3.Normalize(Target - At);
        var right = MathF.Abs(ahead.Y) > 0.999f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(ahead, Vector3.UnitY));
        return (right, Vector3.Cross(right, ahead), ahead);
    }

    /// <summary>Where a point is in the picture, from (0, 0) at the top left to (1, 1), or null behind the camera.</summary>
    public Vector2? Project(Vector3 point, float aspect)
    {
        var (right, up, ahead) = Axes();
        var to = point - At;
        float depth = Vector3.Dot(to, ahead), reach = depth * MathF.Tan(View * MathF.PI / 360);
        return depth <= 0.05f ? null : new Vector2(0.5f + 0.5f * Vector3.Dot(to, right) / (reach * aspect), 0.5f - 0.5f * Vector3.Dot(to, up) / reach);
    }

    internal void Check()
    {
        if (!(Vector3.DistanceSquared(At, Target) > 1e-10f) || !float.IsFinite(At.X + At.Y + At.Z + Target.X + Target.Y + Target.Z))
            throw new ArgumentException($"The camera stands at {At} and looks at {Target}. These must be two different places.");
        if (!(View is > 0 and < 180)) throw new ArgumentException($"The camera's view is {View} degrees. It must be between 0 and 180.");
    }
}
