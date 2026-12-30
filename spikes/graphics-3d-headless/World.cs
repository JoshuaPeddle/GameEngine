using System.Numerics;
using GameEngine.Core;
using GameEngine.Core.Effects;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace Headless3D;

public sealed record Sky(string Top, string Horizon, float Ambient)
{
    public static readonly Sky Clear = new("#3f7fd0", "#cfe2f2", 0.5f);
    public static readonly Sky Night = new("#05070d", "#0b0e16", 0.12f);
    public static readonly Sky Studio = new("#8d99a6", "#e4e8ec", 0.7f);
}
public sealed record Sun(float Heading = 140, float Height = 42, float Strength = 1);
public sealed record Fog(float Start, float End, float Strength = 1);
public readonly record struct Camera3D(Vector3 At, Vector3 Target, float View = 60)
{
    public (Vector3 Right, Vector3 Up, Vector3 Ahead) Axes()
    {
        var ahead = Vector3.Normalize(Target - At);
        var right = MathF.Abs(ahead.Y) > 0.999f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(ahead, Vector3.UnitY));
        return (right, Vector3.Cross(right, ahead), ahead);
    }

    // Across the picture from 0 to 1, left to right and top to bottom.
    public Vector2? Project(Vector3 point, float aspect)
    {
        var (right, up, ahead) = Axes();
        var to = point - At;
        float depth = Vector3.Dot(to, ahead), reach = depth * MathF.Tan(View * MathF.PI / 360);
        return depth <= 0.05f ? null : new Vector2(0.5f + 0.5f * Vector3.Dot(to, right) / (reach * aspect), 0.5f - 0.5f * Vector3.Dot(to, up) / reach);
    }

    public Vector3 Through(Vector2 place, float aspect)
    {
        var (right, up, ahead) = Axes();
        float reach = MathF.Tan(View * MathF.PI / 360);
        return Vector3.Normalize(ahead + right * ((place.X * 2 - 1) * reach * aspect) + up * ((1 - place.Y * 2) * reach));
    }
}

public sealed class Lamp(Vector3 at, float reach, string color, float strength = 1)
{
    public Vector3 At { get; set; } = at;
    public float Reach { get; set; } = reach;
    public string Color { get; set; } = color;
    public float Strength { get; set; } = strength;
}

public sealed class Thing(string name, Model model)
{
    public string Name { get; } = name;
    public Model Model { get; } = model;
    public Vector3 At { get; set; }
    public float Heading { get; set; }
    public float Pitch { get; set; }
    public float Roll { get; set; }
    public float Scale { get; set; } = 1;
    public bool Solid { get; init; }
    public bool Floats { get; init; }
    public float Checker { get; init; }
    public Vector3 Tint { get; set; } = Vector3.One;
    private (Vector3, float, float, float, float) _placed;
    private Matrix4x4 _placing;
    public Vector3 Ahead => Vector3.TransformNormal(-Vector3.UnitZ, Model.Turned(Heading, Pitch, Roll));

    public Matrix4x4 Placing
    {
        get
        {
            var now = (At, Heading, Pitch, Roll, Scale);
            if (now != _placed) (_placed, _placing) = (now, Matrix4x4.CreateScale(Scale) * Model.Turned(Heading, Pitch, Roll) * Matrix4x4.CreateTranslation(At));
            return _placing;
        }
    }

    public (Vector3 Min, Vector3 Max) Bounds()
    {
        var (min, max, placing) = (new Vector3(float.MaxValue), new Vector3(float.MinValue), Placing);
        for (int i = 0; i < 8; i++)
        {
            var corner = Vector3.Transform(new Vector3((i & 1) == 0 ? Model.Min.X : Model.Max.X, (i & 2) == 0 ? Model.Min.Y : Model.Max.Y, (i & 4) == 0 ? Model.Min.Z : Model.Max.Z), placing);
            (min, max) = (Vector3.Min(min, corner), Vector3.Max(max, corner));
        }
        return (min, max);
    }
}

public sealed class World3D
{
    public Sky Sky { get; set; } = Sky.Clear;
    public Sun? Sun { get; set; } = new();
    public Fog? Fog { get; set; }
    public Camera3D Camera { get; set; } = new(new Vector3(0, 3, 8), Vector3.Zero);
    public List<Lamp> Lamps { get; } = [];
    public List<Thing> Things { get; } = [];
    public Func<float, float, float> GroundAt { get; private set; } = (_, _) => 0;

    public Thing Place(string name, Model model, Vector3 at, float heading = 0, bool solid = false, bool floats = false)
    {
        var thing = new Thing(name, model) { At = at, Heading = heading, Solid = solid, Floats = floats };
        Things.Add(thing);
        return thing;
    }

    public void Ground(float size, string color, float checker = 1, Func<float, float, float>? height = null, float cell = 8)
    {
        GroundAt = height ?? GroundAt;
        int side = height is null ? 1 : (int)MathF.Ceiling(size / cell);
        float step = size / side;
        var points = new List<float[]>();
        var faces = new List<int[]>();
        for (int z = 0; z <= side; z++)
            for (int x = 0; x <= side; x++)
            {
                float px = x * step - size / 2, pz = z * step - size / 2;
                points.Add([px, GroundAt(px, pz), pz]);
                int i = z * (side + 1) + x;
                if (x < side && z < side) { faces.Add([i, i + side + 1, i + 1]); faces.Add([i + 1, i + side + 1, i + side + 2]); }
            }
        var model = new Model("ground", [new Part("mesh", [1, 1, 1], Color: color, Points: [.. points], Faces: [.. faces])]);
        model.Findings.Clear();
        Things.Insert(0, new Thing("ground", model) { Checker = checker, Floats = true });
    }

    public void PlaceRows(string[] rows, float cell, Action<char, Vector3> place)
    {
        for (int z = 0; z < rows.Length; z++)
            for (int x = 0; x < rows[z].Length; x++)
                place(rows[z][x], new Vector3((x - (rows[z].Length - 1) / 2f) * cell, 0, (z - (rows.Length - 1) / 2f) * cell));
    }

    // Slides along solid things. The package would ask the physics library instead.
    public Vector3 Walk(Vector3 from, Vector3 step, float radius)
    {
        var to = from + step;
        foreach (var thing in Things)
        {
            if (!thing.Solid) continue;
            var (min, max) = thing.Bounds();
            var near = Vector3.Clamp(to, min, max);
            var away = new Vector3(to.X - near.X, 0, to.Z - near.Z);
            float gap = away.Length();
            if (gap < radius && gap > 0) to += away * ((radius - gap) / gap);
        }
        return to with { Y = GroundAt(to.X, to.Z) };
    }

    public List<string> Check()
    {
        var found = Things.Select(t => t.Model).Distinct().SelectMany(m => m.Findings).ToList();
        foreach (var thing in Things)
        {
            var (min, max) = thing.Bounds();
            float ground = GroundAt(thing.At.X, thing.At.Z);
            if (thing.Name == "ground") continue;
            if (max.Y < ground) found.Add($"{thing.Name} is buried: its top is {ground - max.Y:0.0#} m below the ground.");
            else if (!thing.Floats && min.Y > ground + 0.05f && !Things.Any(o => o != thing && o.Name != "ground" && Rests(min, max, o.Bounds())))
                found.Add($"{thing.Name} floats {min.Y - ground:0.0#} m above the ground; lower it or set \"floats\": true.");
        }
        var solids = Things.Where(t => t.Solid).Select(t => (t.Name, Box: t.Bounds())).ToArray();
        for (int i = 0; i < solids.Length; i++)
            for (int j = i + 1; j < solids.Length; j++)
            {
                var shared = Vector3.Min(solids[i].Box.Max, solids[j].Box.Max) - Vector3.Max(solids[i].Box.Min, solids[j].Box.Min);
                if (shared is { X: > 0.05f, Y: > 0.05f, Z: > 0.05f }) found.Add($"{solids[i].Name} and {solids[j].Name} overlap by {MathF.Min(shared.X, shared.Z):0.0#} m.");
            }
        return found;
    }

    public Thing? Pick(Vector3 from, Vector3 along)
    {
        Thing? nearest = null;
        float best = float.MaxValue;
        foreach (var thing in Things)
        {
            if (thing.Name == "ground") continue;
            var (min, max) = thing.Bounds();
            var inverse = new Vector3(1 / along.X, 1 / along.Y, 1 / along.Z);
            Vector3 a = (min - from) * inverse, b = (max - from) * inverse, near = Vector3.Min(a, b), far = Vector3.Max(a, b);
            float enter = MathF.Max(near.X, MathF.Max(near.Y, near.Z)), leave = MathF.Min(far.X, MathF.Min(far.Y, far.Z));
            if (leave >= MathF.Max(enter, 0) && enter < best) (nearest, best) = (thing, enter);
        }
        return nearest;
    }

    private static bool Rests(Vector3 min, Vector3 max, (Vector3 Min, Vector3 Max) under) =>
        under.Min.X < max.X && under.Max.X > min.X && under.Min.Z < max.Z && under.Max.Z > min.Z && under.Max.Y > min.Y - 0.05f && under.Min.Y < min.Y;
}

// A 2D scene that also owns a 3D world: same engine, tick, input, sound and tests, with 2D entities drawn on top.
public abstract class Scene3D : Scene
{
    // Set by whoever can draw 3D. Without one, as in a test of the rules, the scene runs and nothing is drawn.
    public static Action<World3D, SKCanvas, SKSize>? Painter { get; set; }

    private static readonly RuntimeShader Nothing = new("half4 main(float2 p) { return half4(0); }", SKColors.Transparent);

    public World3D World { get; private set; } = new();
    protected abstract void Build(World3D world);
    protected abstract void Step(World3D world, float seconds);

    public sealed override void Initialize(EntityManager entityManager, InputManager inputManager, AudioSystem? audioPlayer, Action<Scene?> resetScene)
    {
        World = new World3D();
        Engine!.RenderOptions.DrawFps = false;
        Engine.RenderOptions.DrawBoundingBoxes = false;
        Engine.RenderOptions.Effects = new RenderEffects { Background = Nothing, BackgroundScale = 0, BackgroundLayers = [new EffectLayer((canvas, frame) => Painter?.Invoke(World, canvas, frame.Resolution))] };
        Build(World);
    }

    public sealed override void Update(EntityManager entityManager, SystemContainer systems, double deltaSeconds) => Step(World, (float)deltaSeconds);

    protected Model Load(string name) => Model.Read(AssetSource.Open($"models/{name}.json"));
}
