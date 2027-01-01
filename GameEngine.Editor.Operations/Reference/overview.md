A game is a C# library with one or more scenes, levels in JSON, and assets named in assets.json. Thin platform projects (desktop, browser, Android, iOS) start its first scene.

A scene builds entities in Initialize and reacts in Update. Entities are bags of components; the engine's systems move, collide and draw them. Each tick runs input, movement, physics, animation and particles, then the scene's Update, so collisions are already resolved when Update sees them.

How a game is made to look good, with pixel art, light, sparks and a HUD, is in 'look'. Read it before you write the first scene, because it decides how the scene is built.

Complete example of the basics, a paddle that catches falling coins until one is missed:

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
- A sprite is drawn around its position, not down and right from it. A full-screen picture belongs at (VirtualWidth / 2, VirtualHeight / 2); at (0, 0) three quarters of it are off screen. With a CBoundingBox, the position is the top left of the box and the sprite is centred on the box.
- Units are virtual pixels from the top left, y down, and seconds. The engine scales the scene to any window.
- The background is white and text is black unless something else is drawn. For a coloured background, give a large entity a low Layer, or set Engine!.RenderOptions.Effects in Initialize (see 'effects'). When the window has another shape than the game, the bars beside it are black, or the fallback color of that Background.
- An FPS counter is drawn until the scene turns it off: Engine!.RenderOptions.DrawFps = false.
- CMovement(speed, maxSpeed): speed is an acceleration, maxSpeed is the speed. With a speed of 0, keys and swipes do nothing. Velocity only moves an entity that has a CMovement, so a body that just flies takes new CMovement(0, itsTopSpeed). Without a CInput it keeps its velocity.
- A sprite is drawn at the size of its picture. CTransform.Scale is a factor and not a size: a 64x64 picture with Scale = new Vec2(4, 4) is drawn at 256x256. It grows about its middle, and the box stays as it is. So a full-screen picture of 320x180 on a screen of 1280x720 takes 4, and only a picture of 1x1 pixel takes the size of the screen.
- Text needs a CTransform; it is centred on the position horizontally, and the position is its baseline.
- New entities appear in queries from the next tick, and destroyed ones leave them at the end of this one. Queries only ever return active entities.
- Draw order is CTransform.Layer, then order of creation. With OnScreen = true an entity is drawn over the world, where the camera and the darkness do not reach it: use it for scores and hearts.
- Do not name a type or namespace of the game Input, Audio or Entities: inside a scene those are its properties.
- A scene that throws stops the engine; it does not throw out of a test or a tick by itself.
- Public number, text, flag and vector properties of the scene are reported while playing, which makes state like Points easy to check. So is anything written with Console.WriteLine.
- A game saves in files of its own, below Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData). play_start gives it such a folder for itself, empty each time; with saves keep it goes on from the last play, which tests loading.
- Randomness comes from new Random(Seed) with a public int Seed property, or runs cannot be repeated.
- The game is compiled with warnings as errors.

Before you say that a game is done:
- Play it as its player will, from the first screen to the end and into a second round. Use every key and touch it has, also the wrong ones, and hold them down.
- Show that the goal can be reached: by a play that reaches it, or a test that does.
- Read the numbers. Does each rule pay what it says? 3 / 10 is 0 between two whole numbers, and a bonus made that way is never paid.
- Look at your own screenshot as a stranger would. Can you tell walls from floor at once? Is the hero as large as the space it moves in? Would you want to play this?
- Ask what a person can see. A moment to act has to be visible before it comes, and the first screen has to say what to do.
- Something made in the last tick of a round is not found by the clean-up of that tick.
- Then say what you saw, what you did not check, and nothing you did not see.
