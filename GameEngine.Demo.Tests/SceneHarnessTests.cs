using GameEngine.Core;
using GameEngine.Core.Systems;
using NUnit.Framework.Internal;

namespace GameEngine.Demo.Tests;

public class SceneHarnessTests
{
    private sealed class BrokenScene(bool failToLoad) : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input,
            AudioSystem? audio, Action<Scene?> resetScene)
        {
            if (failToLoad) throw new InvalidOperationException("broken on load");
        }

        public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) =>
            throw new InvalidOperationException("broken in play");
    }

    [Test]
    public void ASceneThatThrowsWhileLoadingFailsItsTest() =>
        AssertFails(() => SceneHarness.Load(new BrokenScene(failToLoad: true)), "broken on load");

    [Test]
    public void ASceneThatThrowsWhilePlayingFailsItsTest() =>
        AssertFails(() => SceneHarness.Load(new BrokenScene(failToLoad: false)).Run(5), "broken in play");

    private static void AssertFails(Action play, string message)
    {
        Exception? failure = null;
        using (new TestExecutionContext.IsolatedContext())
        {
            try { play(); }
            catch (AssertionException exception) { failure = exception; }
        }

        Assert.That(failure?.Message, Does.Contain(message));
    }
}
