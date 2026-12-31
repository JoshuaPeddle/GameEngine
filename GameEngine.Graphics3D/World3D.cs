using System.Numerics;

namespace GameEngine.Graphics3D;

/// <param name="Ambient">Light from everywhere, from 0 to 1.</param>
public sealed record Sky(string Top, string Horizon, float Ambient)
{
    public static Sky Clear { get; } = new("#3f7fd0", "#cfe2f2", 0.5f);
    public static Sky Night { get; } = new("#05070d", "#0b0e16", 0.12f);
    public static Sky Studio { get; } = new("#8d99a6", "#e4e8ec", 0.7f);
}

/// <param name="Heading">Where it stands, in degrees: 0 is -Z and 90 is +X.</param>
/// <param name="Height">Degrees above the horizon.</param>
/// <param name="ShadowReach">Metres in front of the camera that have shadows. A smaller number makes them sharper.</param>
public sealed record Sun(float Heading = 140, float Height = 42, float Strength = 1, float ShadowReach = 60);

/// <summary>Hides what is far away behind the color of the horizon, from none at <paramref name="Start"/> metres to all at <paramref name="End"/>.</summary>
public sealed record Fog(float Start, float End);

public sealed class Lamp(Vector3 at, float reach, string color = "#ffffff", float strength = 1)
{
    public Vector3 At { get; set; } = at;
    public float Reach { get; set; } = reach;
    public string Color { get; set; } = color;
    public float Strength { get; set; } = strength;
}

/// <summary>One model at one place.</summary>
public sealed class Thing(string name, Model model)
{
    public string Name { get; } = name;
    public Model Model { get; } = model;
    public Vector3 At { get; set; }
    public float Heading { get; set; }
    public float Pitch { get; set; }
    public float Roll { get; set; }
    public float Scale { get; set; } = 1;
    public string Tint { get; set; } = "#ffffff";

    /// <summary>Metres of one square of a darker and lighter pattern, or 0 for none.</summary>
    public float Checker { get; set; }

    public Matrix4x4 Placing => Matrix4x4.CreateScale(Scale) * Angles.Turned(Heading, Pitch, Roll) * Matrix4x4.CreateTranslation(At);

    /// <summary>The box round it as it stands, along the world's axes.</summary>
    public (Vector3 Min, Vector3 Max) Bounds()
    {
        var (min, max, placing) = (new Vector3(float.MaxValue), new Vector3(float.MinValue), Placing);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? Model.Min.X : Model.Max.X, (i & 2) == 0 ? Model.Min.Y : Model.Max.Y, (i & 4) == 0 ? Model.Min.Z : Model.Max.Z);
            corner = Vector3.Transform(corner, placing);
            (min, max) = (Vector3.Min(min, corner), Vector3.Max(max, corner));
        }
        return (min, max);
    }
}

/// <summary>What there is to see. It never touches the GPU, so rules can be tested without one.</summary>
public sealed class World3D
{
    public Sky Sky { get; set; } = Sky.Clear;
    public Sun? Sun { get; set; } = new();
    public Fog? Fog { get; set; }
    public Camera3D Camera { get; set; } = new(new Vector3(0, 3, 8), Vector3.Zero);
    public List<Lamp> Lamps { get; } = [];
    public List<Thing> Things { get; } = [];

    public Thing Place(string name, Model model, Vector3 at, float heading = 0)
    {
        var thing = new Thing(name, model) { At = at, Heading = heading };
        Things.Add(thing);
        return thing;
    }

    /// <summary>A square of ground round the origin, flat or with a height for each place.</summary>
    /// <param name="cell">Metres between two places where the height is asked for.</param>
    public Thing Ground(float size, string color, Func<float, float, float>? height = null, float cell = 8, float checker = 1)
    {
        if (!(size > 0) || !(cell > 0) || !float.IsFinite(size)) throw new ArgumentException($"The ground needs a positive size and cell, not {size} and {cell}.");
        int side = height is null ? 1 : (int)Math.Min(MathF.Ceiling(size / cell), 512);
        float step = size / side;
        var points = new List<Vector3>();
        var faces = new List<int[]>();
        for (int z = 0; z <= side; z++)
            for (int x = 0; x <= side; x++)
            {
                float px = x * step - size / 2, pz = z * step - size / 2;
                points.Add(new Vector3(px, height?.Invoke(px, pz) ?? 0, pz));
                int i = z * (side + 1) + x;
                if (x < side && z < side) { faces.Add([i, i + side + 1, i + 1]); faces.Add([i + 1, i + side + 1, i + side + 2]); }
            }
        var ground = Place("ground", new Model("ground", new Part(Shape.Mesh, Vector3.One, color) { Points = points, Faces = faces, Sheet = true }), Vector3.Zero);
        ground.Checker = checker;
        return ground;
    }

    /// <summary>A copy that no longer changes, to be drawn while the game goes on.</summary>
    public WorldPicture Capture()
    {
        Camera.Check();
        var things = new PlacedThing[Things.Count];
        for (int i = 0; i < things.Length; i++) things[i] = new PlacedThing(Things[i].Model, Things[i].Placing, Angles.Color(Things[i].Tint), Things[i].Checker);
        var eye = Camera.At;
        var lamps = Lamps.Select(l => new PlacedLamp(l.At, l.Reach, Angles.Color(l.Color) * l.Strength)).ToArray();
        if (lamps.Length > WorldPicture.MostLamps) lamps = [.. lamps.OrderBy(l => Vector3.DistanceSquared(l.At, eye)).Take(WorldPicture.MostLamps)];
        return new WorldPicture(Sky, Sun, Fog, Camera, lamps, things);
    }
}

internal readonly record struct PlacedThing(Model Model, Matrix4x4 Placing, Vector3 Tint, float Checker);
internal readonly record struct PlacedLamp(Vector3 At, float Reach, Vector3 Light);

/// <summary>A world as it was at the end of one tick.</summary>
public sealed class WorldPicture
{
    /// <summary>With more lamps than this, the ones nearest to the camera are used.</summary>
    public const int MostLamps = 8;

    internal Sky Sky { get; }
    internal Sun? Sun { get; }
    internal Fog? Fog { get; }
    internal PlacedLamp[] Lamps { get; }
    internal PlacedThing[] Things { get; }
    public Camera3D Camera { get; }

    internal WorldPicture(Sky sky, Sun? sun, Fog? fog, Camera3D camera, PlacedLamp[] lamps, PlacedThing[] things) =>
        (Sky, Sun, Fog, Camera, Lamps, Things) = (sky, sun, fog, camera, lamps, things);
}
