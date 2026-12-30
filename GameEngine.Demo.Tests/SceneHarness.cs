using System.Reflection;
using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;

namespace GameEngine.Demo.Tests;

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

    public static SceneHarness Load(Scene scene, bool audioEnabled = false)
    {
        var engine = new Engine(audioEnabled: audioEnabled);
        var harness = new SceneHarness(engine, scene);
        engine.SizeChanged(800, 600);
        engine.ChangeScene(scene);
        engine.Tick(FrameSeconds);
        engine.NotifyFirstPresent();

        harness.AssertHealthy("load");
        return harness;
    }

    public SceneHarness Run(int frames)
    {
        for (int frame = 0; frame < frames; frame++)
        {
            Engine.Tick(FrameSeconds);
            AssertHealthy($"frame {frame}");
            AssertStateIsFinite(frame);
        }

        return this;
    }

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

            bool finite = double.IsFinite(transform.Position.X) && double.IsFinite(transform.Position.Y)
                       && double.IsFinite(transform.Velocity.X) && double.IsFinite(transform.Velocity.Y);

            if (!finite)
                Assert.Fail($"{Scene.GetType().Name}: entity '{entity.Tag}' has non-finite state on " +
                            $"frame {frame} — position {transform.Position}, velocity {transform.Velocity}");
        }
    }

    public IReadOnlyList<RenderSnapshot.Entry> Snapshot()
    {
        var snapshot = Engine.GetRenderSnapshot();
        var entries = new List<RenderSnapshot.Entry>();
        foreach (var entry in snapshot.Entries) entries.Add(entry);
        return entries;
    }

    public Entity Require(string tag)
    {
        var entity = Entities.GetEntityWithTag(tag);
        Assert.That(entity, Is.Not.Null, $"{Scene.GetType().Name} should contain an entity tagged '{tag}'");
        return entity!;
    }

    public Vec2 PositionOf(string tag) => Require(tag).GetComponent<CTransform>().Position;

    public void PressAndRelease(GeKeys key, int framesHeld = 5)
    {
        var input = Engine.Systems.Get<InputSystem>();
        input.KeyDown(key);
        Run(framesHeld);
        input.KeyUp(key);
        Run(1);
    }

    public static IEnumerable<Type> AllDemoSceneTypes() =>
        typeof(ScenePong).Assembly
            .GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Scene)) && !t.IsAbstract)
            .Where(t => t.GetConstructor(Type.EmptyTypes) != null)
            .OrderBy(t => t.Name);

    public static Scene Instantiate(Type sceneType) =>
        (Scene)Activator.CreateInstance(sceneType)!;
}

[SetUpFixture]
public class AssetEnvironment
{
    [OneTimeSetUp]
    public void RunFromADirectoryWithNoAssets()
    {
        Directory.SetCurrentDirectory(Path.GetTempPath());
    }
}
