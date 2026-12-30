namespace GameEngine.Analyzers.Tests;

public class EntityLifetimeRuleTests
{
    [Test]
    public void SettingActiveToTrueIsReported() =>
        Assert.That(GameProject.Scene("private void Respawn() => player.Active = true;").Diagnose(),
            Is.One("GAME005"));

    [Test]
    public void ShowingWhatAnotherKeyHidIsReported() =>
        Assert.That(GameProject.Scene("""
            private void Hide() => player.Destroy();
            private void Show() => player.Active = true;
            partial void Bind(InputManager input) { input.OnPressed(GeKeys.H, Hide); input.OnPressed(GeKeys.S, Show); }
            """).Diagnose(), Is.One("GAME005"));

    [TestCase("private void Remove() => player.Active = false;")]
    [TestCase("private void Keep(bool alive) => player.Active = alive;")]
    [TestCase("private class Door { public bool Active { get; set; } } private void Open() => new Door().Active = true;")]
    public void OtherAssignmentsAreNot(string members) => Assert.That(GameProject.Scene(members).Diagnose(), Is.Empty);
}
