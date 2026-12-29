using GameEngine.Core;

namespace GameEngine.Demo.Tests;

public class ScriptCostTests
{
    [TestCaseSource(typeof(SceneHarness), nameof(SceneHarness.AllDemoSceneTypes))]
    public void NoSceneAsksForAnythingCostlyOnceItIsPlaying(Type sceneType)
    {
        var harness = SceneHarness.Load(SceneHarness.Instantiate(sceneType));
        using var engine = harness.Engine;
        harness.Run(30);

        var report = harness.Watch(120);

        new ScriptLimits { EntityScans = 10, AssetDecodes = 0, FileReads = 0 }.Check(report);
    }
}
