using System.Numerics;
using GameEngine.Core;
using GameEngine.Graphics3D;
using GameEngine.Graphics3D.Tests;

using var engine = new Engine(audioEnabled: false);
var scene = new Walk();
engine.ChangeScene(scene);
engine.Tick(0);
engine.NotifyFirstPresent();
for (int i = 0; i < 60; i++) engine.Tick(1 / 60.0);

var (min, max) = scene.House.Bounds();
var seen = scene.World.Camera.Project(scene.House.At, 16 / 9f);
Check(engine.Fault is null, $"the scene stopped: {engine.Fault}");
Check(MathF.Abs(scene.House.At.X - 2) < 1e-3f, $"the house moved to {scene.House.At}");
Check(MathF.Abs(max.X - min.X - 5.553f) < 0.01f && MathF.Abs(max.Y - 3.8f) < 1e-3f, $"the house fills {min} to {max}");
Check(seen is { X: > 0.5f and < 0.7f, Y: > 0.5f and < 0.7f }, $"the house is seen at {seen}");
foreach (var world in new[] { Worlds.Garden(), Worlds.Shelf(), Worlds.Night() })
    foreach (var thing in world.Things)
        Check(Finite(thing.Bounds().Min) && Finite(thing.Bounds().Max), $"{thing.Name} has no finite bounds");
Console.WriteLine("The 3D scene code works on the browser's runtime.");
return 0;

static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
static void Check(bool holds, string what) { if (!holds) throw new InvalidOperationException(what); }

internal sealed class Walk : Scene3D
{
    public Thing House { get; private set; } = null!;

    protected override void Build(World3D world)
    {
        world.Things.AddRange(Worlds.Garden().Things);
        world.Camera = Worlds.Garden().Camera;
        House = world.Things.First(t => t.Name == "house");
    }

    protected override void Step(World3D world, float seconds) => House.At += Vector3.UnitX * (2 * seconds);
}
