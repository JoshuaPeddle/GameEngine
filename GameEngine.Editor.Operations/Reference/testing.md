Tests are NUnit and run the real engine without a window. The template has a SceneHarness:

public class PaddleSceneTests
{
    [Test]
    public void ThePaddleMovesRight()
    {
        var harness = SceneHarness.Load(new PaddleScene());
        var paddle = harness.Require("paddle").GetComponent<CTransform>();
        var start = paddle.Position.X;

        harness.PressAndRelease(GeKeys.Right, framesHeld: 30);

        Assert.That(paddle.Position.X, Is.GreaterThan(start));
    }
}

SceneHarness.Load(scene) starts a scene; Run(frames) advances it at 60 frames a second and fails when the scene throws or a position is not a number; Require(tag) finds an entity; Entities, Input, Engine and Scene give the rest.

After a scene change harness.Run goes on with the new scene, but harness.Scene is still the first one: keep the new one where the game makes it, or find it by what it shows, such as harness.Require("player"). A project made before 0.1.5 has to call harness.Engine.NotifyFirstPresent() after the first tick of a new scene, or it stands still.

Test rules, not looks: that the player can win and lose, that walls hold, that the score counts, that a restart starts clean. New files need: using GameEngine.Core; using GameEngine.Core.Components; and the game's namespace. A test for the template's MainScene has to go when that scene goes.
