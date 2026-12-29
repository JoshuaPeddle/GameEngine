A game is a C# library with one or more scenes, levels in JSON, and assets named in assets.json. Thin platform projects (desktop, browser, Android, iOS) start its first scene.

A scene builds entities in Initialize and reacts in Update. Entities are bags of components; the engine's systems move, collide and draw them. Each tick runs input, movement, physics, animation and particles, then the scene's Update, so collisions are already resolved when Update sees them.

Complete example, a ball that bounces and a paddle the player moves:

using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using GameEngine.Core.Utils;
using SkiaSharp;

namespace MyGame;

public class PaddleScene : Scene
{
    public override int VirtualWidth => 960;
    public override int VirtualHeight => 540;

    private Assets? assets;
    private Entity? score;
    private Action<Scene?>? reset;

    public int Seed { get; set; } = 1;
    public int Points { get; private set; }

    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, Action<Scene?> resetScene)
    {
        assets ??= new Assets(AssetManifest.DefaultFileName, AssetSource);
        reset = resetScene;
        Engine!.RenderOptions.DrawFps = false;
        Points = 0;
        var random = new Random(Seed);

        input.ReleaseGesturesEnabled = true;
        input.AddAction(GeKeys.A, "Left");
        input.AddAction(GeKeys.Left, "Left");
        input.AddAction(GeKeys.D, "Right");
        input.AddAction(GeKeys.Right, "Right");

        LevelManager.LoadLevelIntoScene("levels/level1.json", entities, input, audio, assets);

        var paddle = entities.CreateEntity("paddle");
        paddle.AddComponent(new CTransform(new Vec2(420, 500)));
        paddle.AddComponent(new CBoundingBox(new Vec2(120, 20), blockVision: false, blockMove: true));
        paddle.AddComponent(new CAnimation(assets.GetAnimation("Block", new Vec2(120, 20))));
        paddle.AddComponent(new CMovement(4000, 500));
        paddle.AddComponent<CInput>();
        input.ActionMapper.MapActionToComponent<CInput>("Left", paddle, (c, held) => c.Left = held);
        input.ActionMapper.MapActionToComponent<CInput>("Right", paddle, (c, held) => c.Right = held);

        score = entities.CreateEntity("score");
        score.AddComponent(new CTransform(new Vec2(VirtualWidth / 2.0, 40)));
        score.AddComponent(new CText("0", 32) { Paint = new SKPaint { Color = SKColors.DarkSlateBlue, IsAntialias = true } });
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
    {
        foreach (var hit in systems.Get<PhysicsSystem>().CollisionEvents)
        {
            if (hit.A.Tag == "ball" && hit.B.Tag == "paddle" || hit.B.Tag == "ball" && hit.A.Tag == "paddle")
                score!.GetComponent<CText>().Text = $"{++Points}";
        }
    }
}

Things that surprise people:
- Units are virtual pixels from the top left, y down, and seconds. The engine scales the scene to any window.
- The background is white and text is black unless something else is drawn. For a coloured background, give a large entity a low Layer, or set Engine!.RenderOptions.Effects in Initialize (see 'effects').
- An FPS counter is drawn until the scene turns it off: Engine!.RenderOptions.DrawFps = false in Initialize.
- Velocity only moves an entity that has a CMovement. MaxSpeed caps the total speed; a body with no CInput keeps its velocity.
- A CTransform position is the top left of the CBoundingBox, or the centre of the sprite when there is no box. A sprite is drawn at its own size, centred on the box. CTransform.Scale resizes it without changing the box.
- Text needs a CTransform; it is centred on the position horizontally, and the position is its baseline.
- New entities appear in queries from the next tick. Remove one with entity.Active = false.
- Draw order is CTransform.Layer, then order of creation.
- resetScene(null) restarts the scene; resetScene(new OtherScene()) switches to another. The same scene object is initialized again on a restart, so reset your own fields there.
- Public number, text, flag and vector properties of the scene are reported while playing, which makes state like Points easy to check. So is anything written with Console.WriteLine.
- Randomness comes from new Random(Seed) with a public int Seed property, or runs cannot be repeated.
- The game is compiled with warnings as errors.
