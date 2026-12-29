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

SceneHarness.Load(scene) starts a scene; Run(frames) advances it at 60 frames a second and fails on a crash or a position that is not a number; Require(tag) finds an entity; Entities, Input, Engine and Scene give the rest. Assert.That(harness.Engine.Fault, Is.Null) catches a scene that stopped.

A scene that calls resetScene pauses until it has been drawn once. After a restart, call harness.Run(1), then harness.Engine.NotifyFirstPresent(), then go on.

Test rules, not looks: that the player can win and lose, that walls hold, that the score counts, that a restart starts clean. New files need: using GameEngine.Core; using GameEngine.Core.Components; and the game's namespace. A test for the template's MainScene has to go when that scene goes.
