using SkiaSharp;
using GameEngine.Core;
using GameEngine.Core.Components;

namespace GameEngine.Demo.Tests;

public class DemoSceneTests
{
    private static IEnumerable<Type> SceneTypes() => SceneHarness.AllDemoSceneTypes();

    [TestCaseSource(nameof(SceneTypes))]
    public void Scene_LoadsAndRunsWithoutFaulting(Type sceneType)
    {
        var harness = SceneHarness.Load(SceneHarness.Instantiate(sceneType));

        harness.Run(300);

        Assert.That(harness.Engine.IsRunning, Is.True);
    }

    [TestCaseSource(nameof(SceneTypes))]
    public void Scene_PublishesARenderableSnapshot(Type sceneType)
    {
        var harness = SceneHarness.Load(SceneHarness.Instantiate(sceneType));
        harness.Run(10);

        var entries = harness.Snapshot();

        if (sceneType == typeof(SceneEmpty))
        {
            Assert.That(entries, Is.Empty, "the empty scene is meant to have nothing in it");
            return;
        }

        Assert.That(entries, Is.Not.Empty, $"{sceneType.Name} drew nothing");
        Assert.That(entries.Select(e => e.EntityId).Distinct().Count(), Is.EqualTo(entries.Count),
            "every entry should be a distinct entity");
    }

    [TestCaseSource(nameof(SceneTypes))]
    public void Scene_SurvivesBeingReset(Type sceneType)
    {
        var harness = SceneHarness.Load(SceneHarness.Instantiate(sceneType));
        harness.Run(30);

        harness.Engine.ChangeScene(SceneHarness.Instantiate(sceneType));
        harness.Engine.Tick(SceneHarness.FrameSeconds);
        harness.Engine.NotifyFirstPresent();

        harness.Run(60);
        Assert.Pass();
    }

    [Test]
    public void Pong_BallKeepsRallying()
    {
        var harness = SceneHarness.Load(new ScenePong());
        var ball = harness.Require("ball").GetComponent<CTransform>();

        int paddleReversals = 0;
        double previousDirection = Math.Sign(ball.Velocity.X);

        for (int frame = 0; frame < 1200; frame++)
        {
            harness.Run(1);

            double direction = Math.Sign(ball.Velocity.X);
            if (direction != 0 && direction != previousDirection)
            {
                paddleReversals++;
                previousDirection = direction;
            }

            Assert.That(Math.Abs(ball.Velocity.X), Is.GreaterThan(0.001),
                $"the ball stopped moving horizontally on frame {frame}");
        }

        Assert.That(paddleReversals, Is.GreaterThanOrEqualTo(2),
            "the ball should have reversed off paddles or walls several times");
    }

    [Test]
    public void Pong_BallBouncesOffTheTopWall()
    {
        var harness = SceneHarness.Load(new ScenePong());
        var ball = harness.Require("ball").GetComponent<CTransform>();

        ball.Position = new Vec2(400, 60);
        ball.Velocity = new Vec2(0, -300);

        harness.Run(30);

        Assert.That(ball.Velocity.Y, Is.GreaterThan(0),
            "the ball should be travelling downwards again after hitting the top wall");
    }

    [Test]
    public void SideScroll2_PlayerFallsAndComesToRestOnAPlatform()
    {
        var harness = SceneHarness.Load(new SceneSideScroll2());
        var player = harness.Require("player").GetComponent<CTransform>();
        double startY = player.Position.Y;

        harness.Run(120);

        Assert.That(player.Position.Y, Is.GreaterThan(startY), "gravity should have pulled the player down");

        double landedY = player.Position.Y;
        harness.Run(60);
        Assert.That(player.Position.Y, Is.EqualTo(landedY).Within(2.0), "the player should rest on the platform");
    }

    [Test]
    public void Snake_HeadAdvancesOverTime()
    {
        var harness = SceneHarness.Load(new SceneSnake());
        var head = harness.Require("SnakeHead").GetComponent<CTransform>();
        var start = head.Position;

        harness.Run(180);

        Assert.That(head.Position, Is.Not.EqualTo(start), "the snake should have moved");
    }

    [Test]
    public void BrickBreaker_HoldsTheBallUntilItIsLaunched()
    {
        var harness = SceneHarness.Load(new SceneBrickBreaker());
        var ball = harness.Require("ball").GetComponent<CTransform>();
        var startPosition = ball.Position;

        harness.Run(300);

        Assert.Multiple(() =>
        {
            Assert.That(ball.Velocity.Length(), Is.EqualTo(0).Within(0.001), "an unlaunched ball should be still");
            Assert.That(ball.Position.X, Is.EqualTo(startPosition.X).Within(0.001));
            Assert.That(ball.Position.Y, Is.EqualTo(startPosition.Y).Within(0.001));
        });
    }

    [Test]
    public void BrickBreaker_BuildsAFieldOfBricks()
    {
        var harness = SceneHarness.Load(new SceneBrickBreaker());
        harness.Run(10);

        var bricks = harness.Entities.GetEntities().Count(e => e.Tag.StartsWith("block"));
        Assert.That(bricks, Is.GreaterThan(0), "the level should contain breakable blocks");
    }

    [Test]
    public void BrickBreaker_NeverDrawsAnEmptyRow()
    {
        var rows = Enumerable.Range(0, 20_000).Select(seed => SceneBrickBreaker.PlacesForBricks(new Random(seed), 8)).ToList();

        Assert.That(rows.Min(row => row.Count), Is.EqualTo(1));
        Assert.That(rows.Max(row => row.Count), Is.EqualTo(8));
        Assert.That(rows.SelectMany(row => row).Distinct(), Is.EquivalentTo(Enumerable.Range(0, 8)));
    }

    // Left out are the marks at the ends of ScenePointer's axes, and a beam that is drawn with text.
    [TestCaseSource(nameof(SceneTypes))]
    public void NoTextIsCutOffAtTheSideOfTheScreen(Type sceneType)
    {
        var harness = SceneHarness.Load(SceneHarness.Instantiate(sceneType));
        harness.Run(5);

        // The default font of Linux, DejaVu Sans, is an eighth wider than the one of a Mac.
        float wider = OperatingSystem.IsLinux() ? 1 : 1.15f;
        foreach (var entity in harness.Entities.GetEntities().Where(e => !e.Tag.StartsWith("virtual") && e.Tag != "astralBeamVisual"))
        {
            if (!entity.TryGetComponent<CText>(out var text) || !entity.TryGetComponent<CTransform>(out var at) || !text.ShouldDraw || text.Text.Length == 0)
                continue;

            using var font = new SKFont(SKTypeface.Default, text.Size);
            double width = font.MeasureText(text.Text) * wider;
            double left = at.Position.X - (text.TextAlign == SKTextAlign.Center ? width / 2 : text.TextAlign == SKTextAlign.Right ? width : 0);
            Assert.That(left, Is.GreaterThanOrEqualTo(0), $"'{text.Text}' on the left");
            Assert.That(left + width, Is.LessThanOrEqualTo(harness.Scene.VirtualWidth), $"'{text.Text}' on the right");
        }
    }

    [Test]
    public void Snake_FoodNeverLandsUnderTheSnake()
    {
        // All but one free place in a field of 6 by 6 cells inside the walls.
        var snake = Enumerable.Range(0, 35).Select(i => new Vec2((1 + i % 6) * 40, (1 + i / 6) * 40)).ToList();

        var places = Enumerable.Range(0, 2_000).Select(seed => SceneSnake.PlaceForFood(new Random(seed), snake, 8, 8)).Distinct().ToList();
        Assert.That(places, Is.EqualTo(new Vec2?[] { new Vec2(240, 240) }));

        snake.Add(new Vec2(240, 240));
        Assert.That(SceneSnake.PlaceForFood(new Random(1), snake, 8, 8), Is.Null, "a full field has no room for food");
    }

    [Test]
    public void Json_LoadsItsLevelFromDisk()
    {
        var harness = SceneHarness.Load(new SceneJson());
        harness.Run(30);

        Assert.That(harness.Entities.GetEntities(), Is.Not.Empty, "the JSON level produced no entities");
        Assert.That(harness.Entities.GetEntityWithTag("player"), Is.Not.Null,
            "level1.json declares a player");
    }

    [Test]
    public void Scene2_PlayerRespondsToInput()
    {
        var harness = SceneHarness.Load(new Scene2());
        harness.Run(5);

        var player = harness.Require("player").GetComponent<CTransform>();
        double startX = player.Position.X;

        harness.PressAndRelease(GeKeys.D, framesHeld: 30);

        Assert.That(player.Position.X, Is.GreaterThan(startX), "holding D should move the player right");
    }
}
