using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using GameEngine.Core.Utils;

namespace GameTemplate;

// Move the blue square with WASD or the arrow keys (or swipe on a touch screen) and
// collect the gold pickups.
// The walls and pickups come from levels/level1.json; the player is built here in code.
public class MainScene : Scene
{
    public override FrameActivity FrameActivity => FrameActivity.Idle;

    public override int VirtualWidth => 960;
    public override int VirtualHeight => 540;

    private CText score = null!;

    public int Collected { get; private set; }

    public override void Initialize(
        EntityManager entities,
        InputManager input,
        AudioSystem? audio,
        Action<Scene> resetScene)
    {
        input.ReleaseGesturesEnabled = true;

        var assets = LoadAssets();
        LevelManager.LoadLevelIntoScene("levels/level1.json", entities, input, audio, assets);

        var player = entities.CreateEntity("player")
            .With(new CTransform(new Vec2(VirtualWidth / 2.0, VirtualHeight / 2.0)))
            .With(new CAnimation(assets.GetAnimation("Player")))
            .With(new CBoundingBox(new Vec2(32, 32), blockVision: false, blockMove: false))
            .With(new CMovement(1200, 260))
            .With<CInput>();
        input.MapDirections(player);

        score = new CText("Collect the pickups", 28);
        entities.CreateEntity("score")
            .With(new CTransform(new Vec2(VirtualWidth / 2.0, 40)))
            .With(score);
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
    {
        foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents)
        {
            if (!contact.TryMatch("player", "pickup", out _, out var pickup))
                continue;

            pickup.Destroy();
            Collected++;
            Audio?.Play("Pickup", SoundType.SoundEffect);
            score.Text = $"Collected {Collected}";
        }
    }
}
