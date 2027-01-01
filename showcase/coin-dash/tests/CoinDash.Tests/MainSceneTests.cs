using GameEngine.Core;
using GameEngine.Core.Systems;

namespace CoinDash.Tests;

public class MainSceneTests
{
    [Test]
    public void CoinsSurviveFallsAndResetOnRestart()
    {
        var game = new MainScene();
        var h = SceneHarness.Load(game);
        h.PressAndRelease(GeKeys.Right, 63).Run(80);
        Assert.That(game.Coins, Is.EqualTo(3));
        Assert.That(game.Falls, Is.EqualTo(1));
        Assert.That(game.Platform, Is.Zero);
        h.PressAndRelease(GeKeys.Left, 17);
        Assert.That(game.Coins, Is.EqualTo(3));
        h.PressAndRelease(GeKeys.R, 1);
        Assert.That(game.Coins, Is.Zero);
        Assert.That(game.Falls, Is.Zero);
        Assert.That(game.Mode, Is.EqualTo("Ready"));
    }

    [Test]
    public void LateJumpStillReachesNextLedge()
    {
        var game = new MainScene();
        var h = SceneHarness.Load(game);
        var input = h.Engine.Systems.Get<InputSystem>();
        input.KeyDown(GeKeys.Right);
        h.Run(58);
        Assert.That(game.Platform, Is.EqualTo(-1));
        input.KeyDown(GeKeys.Space);
        h.Run(33);
        input.KeyUp(GeKeys.Right);
        input.KeyUp(GeKeys.Space);
        h.Run(30);
        Assert.That(game.Platform, Is.EqualTo(1));
        Assert.That(game.Coins, Is.EqualTo(5));
    }

    [Test]
    public void EarlyJumpIsRememberedAndHoldingDoesNotRepeat()
    {
        var game = new MainScene();
        var h = SceneHarness.Load(game);
        h.PressAndRelease(GeKeys.Space, 1).Run(62);
        h.PressAndRelease(GeKeys.Up, 16);
        Assert.That(game.Y, Is.LessThan(190));
        h.Run(64).PressAndRelease(GeKeys.W, 90);
        Assert.That(game.Platform, Is.Zero);
    }

    [Test]
    public void PauseStopsMovementAndClock()
    {
        var game = new MainScene();
        var h = SceneHarness.Load(game);
        h.PressAndRelease(GeKeys.D, 15);
        double time = game.Seconds;
        double x = game.X;
        h.PressAndRelease(GeKeys.P, 5).PressAndRelease(GeKeys.A, 60);
        Assert.That(game.Seconds, Is.EqualTo(time));
        Assert.That(game.X, Is.EqualTo(x));
        h.PressAndRelease(GeKeys.P, 1);
        Assert.That(game.Mode, Is.EqualTo("Running"));
    }

    [Test]
    public void EveryGateOpensAndReplayStartsClean()
    {
        var game = new MainScene();
        var h = SceneHarness.Load(game);
        var input = h.Engine.Systems.Get<InputSystem>();
        void Cross(params int[] strides)
        {
            Assert.That(game.Mode, Is.EqualTo("Ready"));
            Assert.That(game.X, Is.EqualTo(47));
            Assert.That(game.Total, Is.EqualTo(24));
            for (int i = 0; i < strides.Length; i++)
            {
                bool leap = i % 2 == 1;
                input.KeyDown(GeKeys.Right);
                if (leap) input.KeyDown(GeKeys.Space);
                h.Run(strides[i]);
                input.KeyUp(GeKeys.Right);
                if (leap) input.KeyUp(GeKeys.Space);
                h.Run(leap ? 88 - strides[i] : 8);
            }
        }
        Cross(45, 31, 25, 34, 25, 40, 21, 46, 30, 42, 16, 45, 18, 45, 15, 48, 21, 49, 80);
        Assert.That(game.Stage, Is.EqualTo(2));
        Cross(32, 44, 22, 44, 20, 47, 21, 48, 29, 46, 20, 42, 18, 51, 20, 49, 22, 48, 30, 48, 45);
        Assert.That(game.Stage, Is.EqualTo(3));
        Cross(32, 49, 18, 49, 19, 51, 18, 52, 18, 47, 18, 51, 19, 54, 18, 51, 18, 51, 19, 48, 17, 58, 46);
        Assert.That(game.Mode, Is.EqualTo("Complete"));
        Assert.That(game.Coins, Is.EqualTo(24));
        Assert.That(game.Falls, Is.Zero);
        h.Run(50).PressAndRelease(GeKeys.Space, 2);
        Assert.That(game.Stage, Is.EqualTo(1));
        Assert.That(game.Coins, Is.Zero);
        Assert.That(game.Seconds, Is.Zero);
        Assert.That(game.Mode, Is.EqualTo("Ready"));
    }
}