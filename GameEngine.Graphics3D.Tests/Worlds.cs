using System.Numerics;

namespace GameEngine.Graphics3D.Tests;

internal static class Worlds
{
    public static Model House { get; } = new("house",
        new Part(Shape.Box, new(4, 2.4f, 3), "#e8dcc6") { At = new(0, 1.2f, 0) },
        new Part(Shape.Wedge, new(4.6f, 1.4f, 3.6f), "#a4493d") { At = new(0, 3.1f, 0) },
        new Part(Shape.Box, new(.9f, 1.8f, .1f), "#5b3a29") { At = new(0, .9f, 1.5f) });

    public static Model Tree { get; } = new("tree",
        new Part(Shape.Cylinder, new(.4f, 1.5f, .4f), "#6b4a32") { At = new(0, .75f, 0) },
        new Part(Shape.Cone, new(2.4f, 3, 2.4f), "#3f7a45") { At = new(0, 2.8f, 0) });

    /// <summary>A house with trees and a ball in the sun, with haze.</summary>
    public static World3D Garden()
    {
        var world = new World3D { Fog = new Fog(20, 90), Camera = new Camera3D(new(7, 4, 9), new(0, 1.2f, 0)) };
        world.Ground(120, "#5f8a4a", checker: 2);
        world.Place("house", House, Vector3.Zero, heading: 20);
        for (int i = 0; i < 6; i++) world.Place($"tree {i}", Tree, new(-6 + i * 2.6f, 0, -5 - i % 2 * 2));
        world.Place("ball", new Model("ball", new Part(Shape.Sphere, Vector3.One, "#d04030") { At = new(0, .5f, 0) }), new(3.5f, 0, 3));
        return world;
    }

    /// <summary>Every shape in a row.</summary>
    public static World3D Shelf()
    {
        var world = new World3D { Sky = Sky.Studio, Sun = new Sun(ShadowReach: 20), Camera = new Camera3D(new(0, 3.2f, 7), new(0, .6f, 0), View: 50) };
        world.Ground(40, "#b8b4aa");
        Part[] parts =
        [
            new(Shape.Box, Vector3.One, "#d04030"), new(Shape.Wedge, Vector3.One, "#e09030"), new(Shape.Sphere, Vector3.One, "#e0d040"), new(Shape.Cylinder, Vector3.One, "#50a050"),
            new(Shape.Cone, Vector3.One, "#40a0a0"), new(Shape.Capsule, new(.6f, 1, .6f), "#4060c0"), new(Shape.Ring, new(1, 1, .25f), "#9050b0")
        ];
        for (int i = 0; i < parts.Length; i++) world.Place($"{parts[i].Shape}", new Model($"{parts[i].Shape}", parts[i] with { At = new(0, .5f, 0) }), new((i - 3) * 1.25f, 0, 0), heading: 25);
        return world;
    }

    /// <summary>Night with one lamp and a glowing thing, without a sun.</summary>
    public static World3D Night()
    {
        var world = new World3D { Sky = Sky.Night, Sun = null, Fog = new Fog(3, 16), Camera = new Camera3D(new(0, 1.6f, 6), new(0, 1.2f, 0), View: 70) };
        world.Ground(40, "#6d6a62");
        var wall = new Model("wall", new Part(Shape.Box, new(2, 3, 2), "#8c7a68") { At = new(0, 1.5f, 0) });
        for (int i = 0; i < 4; i++) foreach (int side in new[] { -1, 1 }) world.Place("wall", wall, new(side * 2.5f, 0, 2 - i * 2));
        world.Place("key", new Model("key", new Part(Shape.Ring, new(.6f, .6f, .15f), "#ffd040") { Glow = .6f }), new(0, 1.2f, 0));
        world.Lamps.Add(new Lamp(new(0, 1.8f, 3), 9, "#ffd9a0", 1.6f));
        return world;
    }
}
