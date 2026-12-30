namespace GameTemplate.Tests;

public class MainSceneTests
{
    [Test]
    public void TheSceneLoadsAndSurvivesASecondOfPlay()
    {
        var harness = SceneHarness.Load(new MainScene());
        harness.Run(60);

        Assert.That(harness.Entities.GetEntities(), Is.Not.Empty);
    }
}
