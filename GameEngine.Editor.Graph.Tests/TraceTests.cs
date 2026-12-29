using GameEngine.Core;
using GameEngine.Core.Components;
using GameEngine.Core.Systems;
using GameEngine.Demo;
using GameEngine.Editor.Graph.Controls;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Runtime;

namespace GameEngine.Editor.Graph.Tests;

// The graph is read from code, so running the code is the independent check on it.
public class TraceTests
{
    private const double Frame = 1 / 60.0;

    private static Engine Start(Scene scene)
    {
        var engine = new Engine(audioEnabled: false, assetSource: GamePreview.Content(Sources.Demo.Folder));
        engine.SizeChanged(1280, 800);
        engine.ChangeScene(scene);
        engine.Tick(Frame);
        engine.NotifyFirstPresent();
        return engine;
    }

    private static IEnumerable<string> Scenes => Sources.DemoScenes;

    [TestCaseSource(nameof(Scenes))]
    public void EveryDemoSceneRunsWithItsStepsCounted(string name)
    {
        var scene = Sources.Demo.Extract(name);
        using var trace = TracedScene.Compile(Sources.Demo.Compilation, scene, Sources.Demo.Folder).Start();
        using var engine = Start(trace.CreateScene());
        for (int i = 0; i < 60; i++) engine.Tick(Frame);

        Assert.That(engine.Fault, Is.Null);
        if (scene.Logic.StepCount > 0) Assert.That(trace.Counts.ToArray().Count(c => c > 0), Is.GreaterThan(0));
    }

    [Test]
    public void CountingDoesNotChangeTheGame()
    {
        using var trace = TracedScene.Compile(Sources.Demo.Compilation, Sources.Demo.Extract("SceneVoidSiege"), Sources.Demo.Folder).Start();
        using var traced = Start(trace.CreateScene());
        using var plain = Start(new SceneVoidSiege());
        foreach (var engine in new[] { traced, plain })
        {
            engine.Systems.Get<InputSystem>().KeyDown(GeKeys.Space);
            for (int i = 0; i < 400; i++) engine.Tick(Frame);
        }

        Assert.That(Places(traced), Is.EqualTo(Places(plain)));

        static List<(string, double, double)> Places(Engine engine) => engine.EntityManager.GetEntities()
            .Select(e => (e.Tag, e.GetComponent<CTransform>().Position.X, e.GetComponent<CTransform>().Position.Y)).ToList();
    }

    [Test]
    public void EveryPhaseChangeSeenInPlayIsOnTheGraph()
    {
        var extracted = Sources.Demo.Extract("SceneVoidSiege");
        var known = extracted.Logic.Machines.Single().Transitions.Select(t => (t.From, t.To)).ToHashSet();
        using var trace = TracedScene.Compile(Sources.Demo.Compilation, extracted, Sources.Demo.Folder).Start();
        var scene = trace.CreateScene();
        using var engine = Start(scene);
        var input = engine.Systems.Get<InputSystem>();
        var phase = scene.GetType().GetProperty("Phase")!;
        var seen = new List<(string, string)>();
        string last = phase.GetValue(scene)!.ToString()!;
        foreach (var key in new[] { GeKeys.Space, GeKeys.F })
        {
            input.KeyDown(key);
            for (int i = 0; i < 60 * 90 && last != "Defeat"; i++)
            {
                if (i == 5) input.KeyUp(key);
                engine.Tick(Frame);
                string now = phase.GetValue(scene)!.ToString()!;
                if (now != last) seen.Add((last, now));
                bool cleared = now == "Upgrade" && last != now;
                last = now;
                if (cleared) break;
            }
        }

        Assert.That(seen, Has.Count.GreaterThan(1));
        Assert.That(seen.Where(s => !known.Contains(s)), Is.Empty);
    }

    [TestCase("SceneVoidSiege", "state:Phase:Ready")]
    [TestCase("SceneVoidBastion", "state:Phase:Planning")]
    public void ARunningSceneSaysWhichStageItIsIn(string name, string expected)
    {
        var extracted = Sources.Demo.Extract(name);
        using var trace = TracedScene.Compile(Sources.Demo.Compilation, extracted, Sources.Demo.Folder).Start();
        var scene = trace.CreateScene();
        using var engine = Start(scene);

        Assert.That(new StageReader(scene, extracted.Logic).Current(), Is.EqualTo(new[] { expected }));
    }

    [Test]
    public void AStepLightsUpWhenItsCodeRunsAndOnlyThen()
    {
        var extracted = Sources.Demo.Extract("SceneVoidSiege");
        var start = extracted.Logic.Methods.Values.Single(m => m.Title == "Start wave").Body.Steps.OfType<ActionStep>().First(s => s.Kind == StepKind.State);
        using var trace = TracedScene.Compile(Sources.Demo.Compilation, extracted, Sources.Demo.Folder).Start();
        using var engine = Start(trace.CreateScene());
        var heat = new HeatMap(trace.Counts.Length);
        for (int i = 0; i < 30; i++) { engine.Tick(Frame); heat.Update(trace.Counts, Frame); }
        Assert.That(heat[start.Site], Is.Zero);

        engine.Systems.Get<InputSystem>().KeyDown(GeKeys.Space);
        engine.Tick(Frame);
        heat.Update(trace.Counts, Frame);

        Assert.That(trace.Counts[start.Site], Is.EqualTo(1));
        Assert.That(heat[start.Site], Is.GreaterThan(0.9f));
    }
}
