using GameEngine.Core.Components;
using GameEngine.Core.Systems;

namespace GameEngine.Core.Tests.Unit.Systems;

/// <summary>A contact stops a body only in the direction that is blocked: it slides along floors, walls and ceilings.</summary>
public class SlidingTests
{
    private const double Tick = 1 / 60.0;
    private const double Tile = 32;

    private sealed class World(bool isHeroFirst, bool isHeroSolid)
    {
        private readonly EntityManager entities = new();
        private readonly MovementSystem movement = new();
        private readonly List<(string Tag, Vec2 At, Vec2 Size, bool Solid, Vec2 Velocity)> boxes = [];

        public PhysicsSystem Physics { get; } = new();
        public CTransform Hero { get; private set; } = null!;
        public List<string> Touched { get; } = [];

        public World Box(string tag, double x, double y, double width = Tile, double height = Tile, bool solid = true, Vec2 velocity = default)
        {
            boxes.Add((tag, new Vec2(x, y), new Vec2(width, height), solid, velocity));
            return this;
        }

        public World Row(double x, double y, int count)
        {
            for (var i = 0; i < count; i++) Box("tile", x + i * Tile, y);
            return this;
        }

        public World Column(double x, double y, int count)
        {
            for (var i = 0; i < count; i++) Box("tile", x, y + i * Tile);
            return this;
        }

        public World Start(Vec2 at, Vec2 velocity, double gravity = 0)
        {
            if (isHeroFirst) AddHero(at, velocity, gravity);
            foreach (var (tag, place, size, solid, speed) in boxes)
                entities.CreateEntity(tag).With(new CTransform(place, speed)).With(new CBoundingBox(size, false, solid)).With(new CMovement(0, 100_000));
            if (!isHeroFirst) AddHero(at, velocity, gravity);
            entities.Update();
            return this;
        }

        private void AddHero(Vec2 at, Vec2 velocity, double gravity)
        {
            Hero = new CTransform(at, velocity);
            entities.CreateEntity("hero").With(Hero).With(new CBoundingBox(new Vec2(24, 30), false, isHeroSolid))
                .With(new CMovement(0, 100_000)).With(new CGravity { Acceleration = gravity });
        }

        public void Run(int ticks, Action? before = null)
        {
            for (var i = 0; i < ticks; i++)
            {
                before?.Invoke();
                movement.Update(entities, Tick);
                Physics.Update(entities, Tick);
                foreach (var contact in Physics.CollisionEvents)
                    Touched.Add(contact.A.Tag == "hero" ? contact.B.Tag : contact.A.Tag);
                entities.Update();
            }
        }
    }

    [Test, Combinatorial]
    public void ARunOverTilesIsAsFastAsThroughTheAir([Values] bool isHeroFirst, [Values] bool isHeroSolid, [Values(-240, 240)] double speed)
    {
        var world = new World(isHeroFirst, isHeroSolid).Row(0, 300, 40).Start(new Vec2(640, 270), new Vec2(speed, 0), 1100);
        world.Run(120, () => world.Hero.Velocity = new Vec2(speed, world.Hero.Velocity.Y));
        Assert.Multiple(() =>
        {
            Assert.That(world.Hero.Position.X - 640, Is.EqualTo(speed * 2).Within(0.01));
            Assert.That(world.Hero.Position.Y, Is.EqualTo(270).Within(0.5));
        });
    }

    [Test, Combinatorial]
    public void NoSeamTakesTheSpeedOfARunningBody([Values] bool isHeroFirst, [Values] bool isHeroSolid, [Values(-1, 1)] int side, [Values(37, 240, 911)] double speed)
    {
        var world = new World(isHeroFirst, isHeroSolid).Row(-3200, 300, 200).Start(new Vec2(0, 270), new Vec2(side * speed, 0), 1100);
        world.Run(120);
        Assert.That(world.Hero.Velocity.X, Is.EqualTo(side * speed).Within(1e-9));
    }

    [Test, Combinatorial]
    public void PushingAgainstAWallDoesNotHoldABodyInTheAir([Values] bool isHeroFirst, [Values] bool isHeroSolid, [Values(-1, 1)] int side)
    {
        var world = new World(isHeroFirst, isHeroSolid).Column(side > 0 ? 124 : 68, -320, 60).Start(new Vec2(100, 0), default, 1100);
        world.Run(60, () => world.Hero.Velocity = new Vec2(side * 260, world.Hero.Velocity.Y));
        Assert.Multiple(() =>
        {
            Assert.That(world.Hero.Position.Y, Is.EqualTo(1100 / 2.0).Within(15), "falls as freely as without the wall");
            Assert.That(world.Hero.Position.X, Is.EqualTo(100).Within(0.001), "and stays out of it");
        });
    }

    [Test, Combinatorial]
    public void ABumpedHeadKeepsItsWay([Values] bool isHeroFirst, [Values] bool isHeroSolid)
    {
        var world = new World(isHeroFirst, isHeroSolid).Row(0, 100, 30).Start(new Vec2(200, 140), new Vec2(240, -900));
        world.Run(30);
        Assert.Multiple(() =>
        {
            Assert.That(world.Hero.Position.X, Is.EqualTo(200 + 120).Within(0.01));
            Assert.That(world.Hero.Position.Y, Is.EqualTo(132).Within(0.001));
        });
    }

    [Test, Combinatorial]
    public void ACornerStopsBothWaysAtOnce([Values] bool isHeroFirst, [Values] bool isHeroSolid, [Values(300, 3_000, 9_000)] double speed)
    {
        var world = new World(isHeroFirst, isHeroSolid).Row(0, 300, 12).Column(320, 12, 9).Start(new Vec2(250, 230), new Vec2(speed, speed));
        world.Run(20);
        Assert.Multiple(() =>
        {
            Assert.That(world.Hero.Position.X, Is.EqualTo(296).Within(0.001));
            Assert.That(world.Hero.Position.Y, Is.EqualTo(270).Within(0.001));
        });
    }

    [Test, Combinatorial]
    public void SomethingToPickUpInFrontOfAWallDoesNotOpenTheWall([Values] bool isHeroFirst)
    {
        var world = new World(isHeroFirst, false).Box("coin", 60, 0, 4, 30, solid: false).Box("wall", 70, -50, 2, 200)
            .Start(default, new Vec2(6_000, 0));
        world.Run(1);
        Assert.Multiple(() =>
        {
            Assert.That(world.Hero.Position.X, Is.EqualTo(70 - 24).Within(0.001));
            Assert.That(world.Touched, Is.EqualTo(new[] { "coin", "wall" }));
        });
    }

    [Test, Combinatorial]
    public void WhatLiesBehindAWallIsNotTouched([Values] bool isHeroFirst)
    {
        var world = new World(isHeroFirst, false).Box("coin", 80, 0, 4, 30, solid: false).Box("wall", 70, -50, 2, 200)
            .Start(default, new Vec2(6_000, 0));
        world.Run(3);
        Assert.That(world.Touched, Is.EqualTo(new[] { "wall" }));
    }

    [Test, Combinatorial]
    public void AnythingMetWhileSlidingIsTouchedOnce([Values] bool isHeroFirst)
    {
        var world = new World(isHeroFirst, false).Row(0, 300, 20).Box("coin", 130, 275, 2, 20, solid: false)
            .Start(new Vec2(40, 270), new Vec2(6_000, 400));
        world.Run(1);
        Assert.That(world.Touched.Count(t => t == "coin"), Is.EqualTo(1));
    }

    [Test, Combinatorial]
    public void AMovingPlatformCarriesWhoLandsOnIt([Values] bool isHeroFirst, [Values(-120, 120)] double lift)
    {
        var world = new World(isHeroFirst, false).Box("platform", 0, 300, 200, 20, velocity: new Vec2(0, lift))
            .Start(new Vec2(80, 262), new Vec2(60, 600), 1100);
        world.Run(60);
        Assert.Multiple(() =>
        {
            Assert.That(world.Hero.Position.Y, Is.EqualTo(300 + lift - 30).Within(3));
            Assert.That(world.Hero.Position.X, Is.EqualTo(140).Within(0.01));
        });
    }

    [Test]
    public void ARandomWalkNeverEndsInsideAWall([Range(1, 40)] int seed)
    {
        var random = new Random(seed);
        var world = new World(seed % 2 == 0, seed % 3 == 0).Row(0, 0, 20).Row(0, 608, 20).Column(0, 32, 18).Column(608, 32, 18);
        var inner = new List<Vec2>();
        for (var i = 0; i < 24; i++)
        {
            var at = new Vec2(32 * random.Next(2, 18), 32 * random.Next(4, 18));
            if (!inner.Contains(at)) { inner.Add(at); world.Box("tile", at.X, at.Y); }
        }

        world.Start(new Vec2(40, 40), default, 1100);
        for (var i = 0; i < 400; i++)
        {
            if (random.Next(8) == 0) world.Hero.Velocity = new Vec2(random.Next(-2500, 2500), random.Next(-2500, 2500));
            world.Run(1);
            var p = world.Hero.Position;
            Assert.That(p.X is >= 31.999 and <= 584.001 && p.Y is >= 31.999 and <= 578.001, Is.True, $"tick {i}: left the room at {p.X}, {p.Y}");
            foreach (var at in inner)
                Assert.That(p.X + 24 <= at.X + .001 || p.X >= at.X + 31.999 || p.Y + 30 <= at.Y + .001 || p.Y >= at.Y + 31.999, Is.True,
                    $"tick {i}: inside the tile at {at.X}, {at.Y} with {p.X}, {p.Y}");
        }
    }
}
