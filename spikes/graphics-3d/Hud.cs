using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Effects;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace Graphics3DSpike;

public sealed class Hud(Func<string> status) : Scene
{
    private CText? _speed, _status;
    public override int VirtualWidth => 1280;
    public override int VirtualHeight => 800;

    public static RenderEffects Transparent => new() { Background = new RuntimeShader("half4 main(float2 p) { return half4(0); }", SKColors.Transparent) };

    public override void Initialize(EntityManager entityManager, InputManager inputManager, AudioSystem? audioPlayer, Action<Scene?> resetScene)
    {
        CText Label(string text, int size, double x, double y)
        {
            var entity = entityManager.CreateEntity("hud");
            entity.AddComponent(new CTransform(new Vec2(x, y)));
            var label = new CText(text, size);
            label.Paint.Color = SKColors.White;
            entity.AddComponent(label);
            return label;
        }
        _speed = Label("", 54, 1130, 735);
        _status = Label("", 18, 640, 40);
        Label("GameEngine 2D scene drawn over the 3D surface", 18, 230, 765);
    }

    public override void Update(EntityManager entityManager, SystemContainer systems, double deltaSeconds)
    {
        _speed!.Text = $"{Drive.Speed * 3.6:0} km/h";
        _status!.Text = status();
    }
}
