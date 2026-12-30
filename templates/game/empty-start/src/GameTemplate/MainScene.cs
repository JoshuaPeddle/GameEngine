using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;

namespace GameTemplate;

public class MainScene : Scene
{
    public override int VirtualWidth => 960;
    public override int VirtualHeight => 540;

    public override void Initialize(
        EntityManager entities,
        InputManager input,
        AudioSystem? audio,
        Action<Scene> resetScene)
    {
        Engine!.RenderOptions.DrawFps = false;

        entities.CreateEntity("title")
            .With(new CTransform(new Vec2(VirtualWidth / 2.0, VirtualHeight / 2.0)))
            .With(new CText("GameTemplate", 48));
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
    {
    }
}
