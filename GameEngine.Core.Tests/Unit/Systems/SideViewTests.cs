using GameEngine.Core.Components;
using GameEngine.Core.Systems;

namespace GameEngine.Core.Tests.Unit.Systems;

/// <summary>What a hero seen from the side relies on: a jump that always works and is always as high.</summary>
public class SideViewTests
{
    private const double Tick = 1 / 60.0;

    private static (Engine Engine, Flat Scene) Start()
    {
        var engine = new Engine(audioEnabled: false);
        var scene = new Flat();
        engine.SizeChanged(960, 540);
        engine.ChangeScene(scene);
        engine.Tick(Tick);
        engine.NotifyFirstPresent();
        for (var i = 0; i < 90; i++)
            engine.Tick(Tick);
        return (engine, scene);
    }

    [Test]
    public void WhoStandsStandsInEveryTick()
    {
        var (engine, scene) = Start();
        for (var i = 0; i < 30; i++)
        {
            engine.Tick(Tick);
            Assert.That(scene.Standing, Is.True, $"tick {i}");
        }
    }

    [Test]
    public void NobodyStandsInTheAirOrOnTheWayUpOrBesideTheGround()
    {
        var (engine, scene) = Start();
        scene.Body.Velocity = new Vec2(0, -500);
        engine.Tick(Tick);
        Assert.That(scene.Standing, Is.False, "on the way up");
        for (var i = 0; i < 20; i++)
            engine.Tick(Tick);
        Assert.That(scene.Standing, Is.False, "in the air");

        scene.Body.Position = new Vec2(960 + 1, 400 - 56);
        scene.Body.Velocity = Vec2.Zero;
        engine.Tick(Tick);
        Assert.That(scene.Standing, Is.False, "beside the edge");
    }

    [Test]
    public void OnlySolidGroundOfTheRightTagCounts()
    {
        var (_, scene) = Start();
        Assert.Multiple(() =>
        {
            Assert.That(scene.Ask("ground"), Is.True);
            Assert.That(scene.Ask("ice"), Is.False);
        });
    }

    [Test]
    public void AJumpIsAsHighWithAKeyHeldAsWithout([Values] bool isHeld)
    {
        var (engine, scene) = Start();
        double floor = scene.Body.Position.Y, top = floor;
        scene.Steering.Right = isHeld;
        scene.Body.Velocity = new Vec2(0, -700);
        for (var i = 0; i < 80; i++)
        {
            engine.Tick(Tick);
            top = Math.Min(top, scene.Body.Position.Y);
        }

        Assert.That(floor - top, Is.EqualTo(700.0 * 700 / (2 * 1100)).Within(8));
    }

    private sealed class Flat : Scene
    {
        private PhysicsSystem physics = null!;
        private Entity hero = null!;

        public CTransform Body { get; } = new(new Vec2(100, 300));
        public CInput Steering { get; } = new();
        public bool Standing { get; private set; }

        public bool Ask(string tag) => physics.IsStanding(hero, tag);

        public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r)
        {
            hero = e.CreateEntity("hero").With(Body).With(new CBoundingBox(new Vec2(40, 56), false, false)).With(new CMovement(900, 2000))
                .With(new CGravity { Acceleration = 1100 }).With(Steering);
            e.CreateEntity("ground").With(new CTransform(new Vec2(0, 400))).With(new CBoundingBox(new Vec2(960, 64), false, true));
            e.CreateEntity("mist").With(new CTransform(new Vec2(0, 344 + 56))).With(new CBoundingBox(new Vec2(960, 64), false, false));
        }

        public override void Update(EntityManager e, SystemContainer s, double d) => Standing = (physics = s.Get<PhysicsSystem>()).IsStanding(hero);
    }
}
