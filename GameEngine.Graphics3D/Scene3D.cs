using System.Runtime.CompilerServices;
using GameEngine.Core;
using GameEngine.Core.Effects;
using GameEngine.Core.Systems;
using SkiaSharp;

namespace GameEngine.Graphics3D;

/// <summary>
/// An ordinary scene that also owns a 3D world. Its entities, text and effects are drawn on top of the 3D picture. Without
/// something that can draw 3D, as in a test of the rules, it runs all the same.
/// </summary>
public abstract class Scene3D : Scene
{
    private static readonly ConditionalWeakTable<Engine, Action<WorldPicture, SKCanvas, SKSize>> Painters = [];
    private static readonly RuntimeShader Nothing = new("half4 main(float2 p) { return half4(0); }", SKColors.Transparent);
    private volatile WorldPicture? _picture;

    public World3D World { get; private set; } = new();

    /// <summary>Fills the world once, and maps the keys and adds the 2D entities the scene needs.</summary>
    protected abstract void Build(World3D world);

    /// <summary>Moves the world on by one tick.</summary>
    protected abstract void Step(World3D world, float seconds);

    /// <summary>Gives an engine something that draws the 3D part of its scenes under their 2D part. Null takes it away.</summary>
    public static void PaintWith(Engine engine, Action<WorldPicture, SKCanvas, SKSize>? painter)
    {
        Painters.Remove(engine);
        if (painter is not null) Painters.Add(engine, painter);
    }

    public sealed override void Initialize(EntityManager entityManager, InputManager inputManager, AudioSystem? audioPlayer, Action<Scene?> resetScene)
    {
        var engine = Engine!;
        World = new World3D();
        engine.RenderOptions.DrawFps = false;
        engine.RenderOptions.DrawBoundingBoxes = false;
        engine.RenderOptions.Effects = new RenderEffects
        {
            Background = Nothing, BackgroundScale = 0,
            BackgroundLayers = [new EffectLayer((canvas, frame) => { if (_picture is { } picture && Painters.TryGetValue(engine, out var painter)) painter(picture, canvas, frame.Resolution); })]
        };
        Build(World);
        _picture = World.Capture();
    }

    public sealed override void Update(EntityManager entityManager, SystemContainer systems, double deltaSeconds)
    {
        Step(World, (float)deltaSeconds);
        _picture = World.Capture();
    }
}
