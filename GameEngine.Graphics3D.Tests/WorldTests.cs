using System.Numerics;
using System.Text.RegularExpressions;
using GameEngine.Core;
using GameEngine.Core.Effects;
using GameEngine.Graphics3D.Gpu;
using SkiaSharp;

namespace GameEngine.Graphics3D.Tests;

public class WorldTests
{
    [Test]
    public void ACapturedWorldNoLongerChanges()
    {
        var world = Worlds.Garden();
        var before = world.Capture();
        world.Things[1].At = new(9, 9, 9);
        world.Things.RemoveAt(2);
        Assert.Multiple(() =>
        {
            Assert.That(before.Things[1].Placing.Translation, Is.EqualTo(Vector3.Zero));
            Assert.That(before.Things, Has.Length.EqualTo(world.Things.Count + 1));
        });
    }

    [Test]
    public void OfManyLampsTheNearestAreUsed()
    {
        var world = new World3D { Camera = new(Vector3.Zero, Vector3.UnitX) };
        for (int i = 20; i > 0; i--) world.Lamps.Add(new Lamp(new(i, 0, 0), 5));
        Assert.That(world.Capture().Lamps.Select(l => l.At.X), Is.EqualTo(new float[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    }

    [Test]
    public void ACameraThatLooksAtItselfIsRefused() =>
        Assert.That(() => new World3D { Camera = new(Vector3.One, Vector3.One) }.Capture(), Throws.ArgumentException.With.Message.Contains("two different places"));

    [Test]
    public void AScreenPointFollowsTheConventions()
    {
        var camera = new Camera3D(Vector3.Zero, -Vector3.UnitZ);
        Assert.Multiple(() =>
        {
            Assert.That(camera.Project(new(0, 0, -5), 1.5f), Is.EqualTo(new Vector2(.5f, .5f)));
            Assert.That(camera.Project(new(1, 0, -5), 1.5f)!.Value.X, Is.GreaterThan(.5f));
            Assert.That(camera.Project(new(0, 1, -5), 1.5f)!.Value.Y, Is.LessThan(.5f));
            Assert.That(camera.Project(new(0, 0, 5), 1.5f), Is.Null);
        });
    }

    [Test]
    public void BoundsFollowTurnAndScale()
    {
        var thing = new Thing("bar", new Model("bar", new Part(Shape.Box, new(4, 1, 2)) { At = new(0, .5f, 0) })) { At = new(10, 0, 0), Heading = 90, Scale = 2 };
        var (min, max) = thing.Bounds();
        Assert.Multiple(() =>
        {
            Assert.That(Vector3.Distance(min, new(8, 0, -4)), Is.LessThan(1e-4f));
            Assert.That(Vector3.Distance(max, new(12, 2, 4)), Is.LessThan(1e-4f));
        });
    }

    // Browsers' compatibility mode allows no storage buffers in the vertex stage, and older phones may lack compute shaders.
    [Test]
    public void TheShaderNeedsNeitherStorageNorCompute()
    {
        string shader = System.Text.Encoding.UTF8.GetString(WorldRenderer.ReadShader());
        Assert.That(Regex.Matches(shader, "var<storage|texture_storage|@compute").Select(m => m.Value), Is.Empty);
    }

    [TestCase("Unable to load shared library 'webgpu_dawn'\nlibunwind.so.1: cannot open shared object file\n/app/webgpu_dawn.so: cannot open shared object file", "libunwind.so.1")]
    [TestCase("Unable to load shared library 'webgpu_dawn'\n/app/libwebgpu_dawn.so: cannot open shared object file\nlibwebgpu_dawn.so: cannot open shared object file", null)]
    public void AMissingLibraryIsNamed(string message, string? library) => Assert.That(GpuDevice.MissingLibrary(message), Is.EqualTo(library));

    [Test]
    public void NoTypeOfTheBindingIsPublic()
    {
        static bool Foreign(Type type) => type.Namespace?.StartsWith("WebGpuSharp") == true || type.HasElementType && Foreign(type.GetElementType()!) || type.GetGenericArguments().Any(Foreign);
        var shown = typeof(World3D).Assembly.GetExportedTypes().SelectMany(t => t.GetMembers().Select(m => (Where: $"{t.Name}.{m.Name}", Types: m switch
        {
            System.Reflection.MethodInfo method => [method.ReturnType, .. method.GetParameters().Select(p => p.ParameterType)],
            System.Reflection.ConstructorInfo made => made.GetParameters().Select(p => p.ParameterType).ToArray(),
            System.Reflection.FieldInfo field => [field.FieldType],
            _ => Type.EmptyTypes
        })));
        Assert.That(shown.Where(m => m.Types.Any(Foreign)).Select(m => m.Where), Is.Empty);
    }

    private sealed class Walk : Scene3D
    {
        public Thing Ball = null!;
        protected override void Build(World3D world) => Ball = world.Place("ball", new Model("ball", new Part(Shape.Sphere, Vector3.One)), Vector3.Zero);
        protected override void Step(World3D world, float seconds) => Ball.At += Vector3.UnitX * seconds;
    }

    [Test]
    public void ASceneRunsWithoutAGpuAndGivesItsPainterTheLastTick()
    {
        using var engine = new Engine(audioEnabled: false);
        var scene = new Walk();
        engine.ChangeScene(scene);
        WorldPicture? seen = null;
        Scene3D.PaintWith(engine, (picture, _, _) => seen = picture);
        SceneCapture.Render(engine, 64, 48, 1);
        Assert.Multiple(() =>
        {
            Assert.That(scene.Ball.At.X, Is.EqualTo(1).Within(1e-3));
            Assert.That(seen!.Things[0].Placing.Translation, Is.EqualTo(scene.Ball.At));
        });
    }
}
