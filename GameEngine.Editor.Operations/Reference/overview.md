A game is a C# library with one or more scenes, levels in JSON, and assets named in assets.json. Thin platform projects (desktop, browser, Android, iOS) start its first scene.

A scene builds entities in Initialize and reacts in Update. Entities are bags of components; the engine's systems move, collide and draw them. Each tick runs input, movement, physics, animation and particles, then the scene's Update, so collisions are already resolved when Update sees them.

Complete example, a paddle that catches falling coins until one is missed:

using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace MyGame;

public class CatchScene : Scene
{
    public override int VirtualWidth => 540;
    public override int VirtualHeight => 960;

    private Assets assets = null!;
    private CText score = null!;
    private Random random = null!;
    private double untilNextCoin;

    public int Seed { get; set; } = 1;
    public int Points { get; private set; }

    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> resetScene)
    {
        Engine!.RenderOptions.DrawFps = false;
        input.ReleaseGesturesEnabled = true;
        assets = LoadAssets();
        random = new Random(Seed);
        Points = 0;
        untilNextCoin = 0;

        var paddle = entities.CreateEntity("paddle")
            .With(new CTransform(new Vec2(210, 900)))
            .With(new CBoundingBox(new Vec2(120, 20), blockVision: false, blockMove: false))
            .With(new CAnimation(assets.GetAnimation("Paddle")))
            .With(new CMovement(4000, 500))
            .With<CInput>();
        input.MapDirections(paddle);
        input.OnPressed(GeKeys.R, Restart);

        score = new CText("0", 48) { Color = SKColors.DarkSlateBlue };
        entities.CreateEntity("score").With(new CTransform(new Vec2(VirtualWidth / 2.0, 80))).With(score);
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
    {
        untilNextCoin -= deltaSeconds;
        if (untilNextCoin <= 0)
        {
            untilNextCoin = 0.8;
            entities.CreateEntity("coin")
                .With(new CTransform(new Vec2(random.Next(20, 490), -40), velocity: new Vec2(0, 220)))
                .With(new CBoundingBox(new Vec2(32, 32), blockVision: false, blockMove: false))
                .With(new CAnimation(assets.GetAnimation("Coin")))
                .With(new CMovement(0, 1000));
        }

        foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents)
        {
            if (!contact.TryMatch("paddle", "coin", out _, out var coin))
                continue;

            coin.Destroy();
            score.Text = $"{++Points}";
            Audio?.Play("Catch", SoundType.SoundEffect);
        }

        foreach (var coin in entities.GetEntitiesWithTag("coin"))
        {
            if (coin.Center.Y > VirtualHeight)
                Restart();
        }
    }

    private void Restart() => ChangeScene(new CatchScene { Seed = Seed + 1 });
}

The short forms, which fail loudly where the longer ones ignore a mistake:
- entities.CreateEntity("coin").With(new CTransform(at)).With<CInput>()   build an entity; keep the reference it returns
- LoadAssets()   assets shared between scenes; call it in every Initialize, never dispose the result or keep it from an earlier run
- input.MapDirections(player)   WASD, arrows and swipes steer an entity that has a CInput
- input.OnPressed(GeKeys.Space, Jump)   once per press
- contact.TryMatch("player", "coin", out var player, out var coin)   either order, skips what is already destroyed
- coin.Destroy()   permanent, applied at the end of the frame
- entity.Center   the middle, with or without a box
- entities.RequireEntityWithTag("player")   says why when there is none
- ChangeScene(new NextScene())   to another scene, or to a new one of the same kind to start again
- Entities, Input, Audio and Engine are properties of the scene, for its own methods
- override Unload() to undo what outlives the scene, such as an event subscription
A game made with an older engine may lack these. engine_reference describes the engine this server was built with; the compiler has the last word.

Things that surprise people:
- Units are virtual pixels from the top left, y down, and seconds. The engine scales the scene to any window.
- The background is white and text is black unless something else is drawn. For a coloured background, give a large entity a low Layer, or set Engine!.RenderOptions.Effects in Initialize (see 'effects').
- An FPS counter is drawn until the scene turns it off: Engine!.RenderOptions.DrawFps = false.
- CMovement(speed, maxSpeed): speed is an acceleration, maxSpeed is the speed. Velocity only moves an entity that has a CMovement, so a body that just flies takes new CMovement(0, itsTopSpeed). Without a CInput it keeps its velocity.
- A CTransform position is the top left of the CBoundingBox, or the centre of the sprite when there is no box. A sprite is drawn at its own size, centred on the box. CTransform.Scale resizes it without changing the box.
- Text needs a CTransform; it is centred on the position horizontally, and the position is its baseline.
- New entities appear in queries from the next tick.
- Draw order is CTransform.Layer, then order of creation.
- Do not name a type or namespace of the game Input, Audio or Entities: inside a scene those are its properties.
- A scene that throws stops the engine; it does not throw out of a test or a tick by itself.
- Public number, text, flag and vector properties of the scene are reported while playing, which makes state like Points easy to check. So is anything written with Console.WriteLine.
- Randomness comes from new Random(Seed) with a public int Seed property, or runs cannot be repeated.
- The game is compiled with warnings as errors.
