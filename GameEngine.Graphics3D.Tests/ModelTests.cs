using System.Numerics;

namespace GameEngine.Graphics3D.Tests;

public class ModelTests
{
    [TestCase(Shape.Box), TestCase(Shape.Wedge), TestCase(Shape.Sphere), TestCase(Shape.Cylinder), TestCase(Shape.Cone), TestCase(Shape.Capsule), TestCase(Shape.Ring)]
    public void EveryShapeFillsItsBoxAndIsClosed(Shape shape)
    {
        var size = shape == Shape.Ring ? new Vector3(3, 2, .5f) : new Vector3(2, 3, 2);
        var model = new Model("it", new Part(shape, size) { At = new(1, 2, 3) });
        Assert.Multiple(() =>
        {
            Assert.That(model.Findings, Is.Empty);
            Assert.That(Vector3.Distance(model.Max - model.Min, size), Is.LessThan(.03f), $"{model.Max - model.Min}");
            Assert.That(Vector3.Distance((model.Max + model.Min) * .5f, new(1, 2, 3)), Is.LessThan(.02f));
            Assert.That(model.Vertices.All(v => MathF.Abs(v.Normal.Length() - 1) < 1e-3f));
        });
    }

    private static readonly Vector3[] Corners = [new(0, 0, 0), new(1, 0, 0), new(0, 0, 1), new(0, 1, 0)];

    [Test]
    public void FindsHolesAndFacesThatPointInwards()
    {
        static Model Pyramid(params int[][] faces) => new("tent", new Part(Shape.Mesh, Vector3.One) { Points = Corners, Faces = faces });
        int[][] right = [[0, 1, 2], [0, 3, 1], [0, 2, 3], [1, 3, 2]];
        Assert.Multiple(() =>
        {
            Assert.That(Pyramid(right).Findings, Is.Empty);
            Assert.That(Pyramid(right[..3]).Findings, Has.One.Contains("3 open edges"));
            Assert.That(Pyramid([.. right.Select(f => f.Reverse().ToArray())]).Findings, Has.One.Contains("point inwards"));
        });
    }

    [Test]
    public void AMirroredPartFacesOutwardsOnBothSides()
    {
        var model = new Model("pair", new Part(Shape.Mesh, Vector3.One) { Points = [.. Corners.Select(c => c + Vector3.UnitX)], Faces = [[0, 1, 2], [0, 3, 1], [0, 2, 3], [1, 3, 2]], MirrorX = true });
        double volume = 0;
        for (int i = 0; i < model.Vertices.Length; i += 3) volume += Vector3.Dot(model.Vertices[i].Position, Vector3.Cross(model.Vertices[i + 1].Position, model.Vertices[i + 2].Position)) / 6;
        Assert.Multiple(() =>
        {
            Assert.That(model.Min.X, Is.EqualTo(-2));
            Assert.That(volume, Is.EqualTo(2 / 6.0).Within(1e-5));
        });
    }

    [Test]
    public void RefusalsSayWhatIsAllowed()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => new Model("empty"), Throws.ArgumentException.With.Message.Contains("no parts"));
            Assert.That(() => new Model("flat", new Part(Shape.Box, new(1, 0, 1))), Throws.ArgumentException.With.Message.Contains("three positive numbers"));
            Assert.That(() => new Model("odd", new Part(Shape.Box, Vector3.One, "red")), Throws.TypeOf<FormatException>().With.Message.Contains("#rrggbb"));
            Assert.That(() => new Model("odd", new Part(Shape.Mesh, Vector3.One) { Points = Corners, Faces = [[0, 1, 4]] }), Throws.ArgumentException.With.Message.Contains("from 0 to 3"));
            Assert.That(() => new Model("odd", new Part(Shape.Ring, new(1, 1, .6f))), Throws.ArgumentException.With.Message.Contains("thickness"));
        });
    }

    [TestCase(0, 0, 0, -1), TestCase(90, 1, 0, 0), TestCase(180, 0, 0, 1), TestCase(270, -1, 0, 0)]
    public void HeadingsTurnClockwiseSeenFromAbove(float heading, float x, float y, float z)
    {
        Assert.Multiple(() =>
        {
            Assert.That(Vector3.Distance(Angles.Ahead(heading), new(x, y, z)), Is.LessThan(1e-6f));
            Assert.That(Vector3.Distance(Angles.Towards(heading, 0), new(x, y, z)), Is.LessThan(1e-6f));
        });
    }
}
