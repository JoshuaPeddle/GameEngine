using System.Globalization;
using System.Numerics;

namespace GameEngine.Graphics3D;

/// <summary>Right-handed, Y up, metres. Heading 0 looks along -Z and grows clockwise seen from above, so 90 looks along +X.</summary>
public static class Angles
{
    private const float Degree = MathF.PI / 180;

    public static Matrix4x4 Turned(float heading, float pitch = 0, float roll = 0) =>
        Matrix4x4.CreateRotationZ(-roll * Degree) * Matrix4x4.CreateRotationX(pitch * Degree) * Matrix4x4.CreateRotationY(-heading * Degree);

    public static Vector3 Ahead(float heading, float pitch = 0) => Vector3.TransformNormal(-Vector3.UnitZ, Turned(heading, pitch));

    /// <summary>The direction towards something at this heading and height above the horizon, both in degrees.</summary>
    public static Vector3 Towards(float heading, float height)
    {
        var (sin, cos) = MathF.SinCos(heading * Degree);
        var (up, level) = MathF.SinCos(height * Degree);
        return new Vector3(sin * level, up, -cos * level);
    }

    /// <summary>Reads "#rrggbb" into red, green and blue from 0 to 1.</summary>
    public static Vector3 Color(string hex)
    {
        if (hex is not ['#', ..] || hex.Length != 7 || !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint value))
            throw new FormatException($"'{hex}' is not a color. Write it as #rrggbb, for example #3f7a45.");
        return new Vector3(value >> 16 & 255, value >> 8 & 255, value & 255) * (1 / 255f);
    }
}
