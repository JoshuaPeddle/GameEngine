using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;

namespace GameTemplate.Tests;

// Boots a scene through a real engine with a fixed timestep, without a window. This is the
// inner loop for changing a scene or a level: write, run, read a real error.
public sealed class SceneHarness
{
    public const double FrameSeconds = 1.0 / 60.0;

    public Engine Engine { get; }
    public Scene Scene { get; }
    public EntityManager Entities => Engine.EntityManager;
    public InputManager Input => Engine.InputManager;

    private EngineFault? reported;

    private SceneHarness(Engine engine, Scene scene)
    {
        Engine = engine;
        Scene = scene;
        engine.FaultAction = fault => reported ??= fault;
    }

    public static SceneHarness Load(Scene scene)
    {
        // Saves stay in memory, so a test neither finds nor leaves any on the computer it runs on.
        var engine = new Engine(null, audioEnabled: false, assetSource: null, new HostServices { Saves = new MemorySaveStore() });
        var harness = new SceneHarness(engine, scene);
        engine.SizeChanged(scene.VirtualWidth, scene.VirtualHeight);
        engine.ChangeScene(scene);
        engine.Tick(FrameSeconds);
        engine.NotifyFirstPresent();

        harness.AssertHealthy("load");
        return harness;
    }

    public SceneHarness Run(int frames)
    {
        for (var frame = 0; frame < frames; frame++)
        {
            Engine.Tick(FrameSeconds);
            AssertHealthy($"frame {frame}");
            AssertStateIsFinite(frame);
        }

        return this;
    }

    public SceneHarness PressAndRelease(GeKeys key, int framesHeld)
    {
        var input = Engine.Systems.Get<InputSystem>();
        input.KeyDown(key);
        Run(framesHeld);
        input.KeyUp(key);
        return Run(1);
    }

    public Entity Require(string tag) =>
        Entities.GetEntityWithTag(tag)
        ?? throw new AssertionException($"no entity tagged '{tag}' in {Scene.GetType().Name}");

    /// <summary>
    /// Plays on and reports what the game asked of the engine. Load and run a few frames first, so
    /// that what a scene does once, on its first frame, is not counted.
    /// </summary>
    public ScriptReport Watch(int frames)
    {
        Engine.StartScriptStats();
        Run(frames);
        return Engine.StopScriptStats()!;
    }

    // The engine records what a scene throws and stops, rather than letting it out of Tick, so
    // a test that never looks would pass against a game frozen on its first frame. A failed Unload
    // is only ever reported, because the next scene clears it.
    private void AssertHealthy(string when)
    {
        if ((reported ?? Engine.Fault) is { } fault)
            Assert.Fail($"{Scene.GetType().Name} stopped on {when}: {fault}{Environment.NewLine}{fault.Exception.StackTrace}");
    }

    private void AssertStateIsFinite(int frame)
    {
        foreach (var entity in Entities.GetEntities())
        {
            if (!entity.TryGetComponent<CTransform>(out var transform))
                continue;

            var finite = double.IsFinite(transform.Position.X) && double.IsFinite(transform.Position.Y)
                && double.IsFinite(transform.Velocity.X) && double.IsFinite(transform.Velocity.Y);

            if (!finite)
                Assert.Fail($"{Scene.GetType().Name}: entity '{entity.Tag}' has non-finite state on "
                    + $"frame {frame} — position {transform.Position}, velocity {transform.Velocity}");
        }
    }
}
