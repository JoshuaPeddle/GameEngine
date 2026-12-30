namespace GameEngine.Analyzers.Tests;

public class InputRuleTests
{
    private static GameProject Binding(string callback, string options = ", oneShot: true") => GameProject.Scene($$"""
        private bool paused;
        private void Jump() => seconds++;
        partial void Bind(InputManager input)
        {
            input.MapKeys("Jump", GeKeys.Space);
            input.ActionMapper.MapActionToComponent<CInput>("Jump", player, {{callback}}{{options}});
        }
        """);

    [TestCase("(_, _) => Jump()")]
    [TestCase("(input, active) => input.Up = !input.Up")]
    [TestCase("(input, active) => { Jump(); }")]
    public void ACallbackThatIgnoresTheReleaseRunsTwice(string callback) =>
        Assert.That(Binding(callback).Diagnose(), Is.One("GAME003"));

    [TestCase("(_, active) => { if (active) Jump(); }", "input.OnPressed(\"Jump\", () => Jump())")]
    [TestCase("(_, active) => { if (active) { Jump(); } }", "input.OnPressed(\"Jump\", () => Jump())")]
    [TestCase("(_, active) => { if (active && !paused) Jump(); }", "if (!paused)")]
    [TestCase("(_, active) => { if (active && !paused && seconds > 1) { Jump(); Jump(); } }", "if (!paused && seconds > 1)")]
    public void ACallbackThatOnlyFiltersTheReleaseBecomesOnPressed(string callback, string expected)
    {
        var project = Binding(callback);
        Assert.That(project.Diagnose(), Is.One("GAME004"));
        string changed = project.Fix(new OnPressedFix());
        Assert.That(changed, Does.Contain(expected).And.Not.Contain("MapActionToComponent"));
    }

    [TestCase("input.AddAction(GeKeys.Space, \"Jump\");", "", TestName = "AddAction, which can be ignored")]
    [TestCase("", "input.MapKeys(\"Jump\", GeKeys.Space);", TestName = "keys mapped afterwards")]
    [TestCase("input.MapKeys(\"Leap\", GeKeys.Space);", "", TestName = "keys mapped to another action")]
    [TestCase("if (paused) input.MapKeys(\"Jump\", GeKeys.Space);", "", TestName = "keys mapped only sometimes")]
    [TestCase("", "", TestName = "keys not mapped here")]
    [TestCase("input.MapKeys(\"Jump\", GeKeys.Space); input.RemoveAction(\"Jump\");", "", TestName = "an action removed again")]
    [TestCase("input.MapKeys(\"Jump\", GeKeys.Space); if (paused) input.RemoveAction(GeKeys.Space);", "", TestName = "a key that may be removed again")]
    public void NoFixIsOfferedThatCouldThrowFor(string before, string after) =>
        Assert.That(GameProject.Scene($$"""
            private bool paused;
            private void Jump() => seconds++;
            partial void Bind(InputManager input)
            {
                {{before}}
                input.ActionMapper.MapActionToComponent<CInput>("Jump", player, (_, active) => { if (active) Jump(); }, oneShot: true);
                {{after}}
            }
            """).Fix(new OnPressedFix()), Is.EqualTo("no fix"));

    [TestCase("(input, active) => input.Up = active", TestName = "a callback that uses the state")]
    [TestCase("(input, active) => { if (active) input.Up = true; }", TestName = "a callback that needs its component")]
    [TestCase("(_, active) => { if (active) Jump(); else paused = false; }", TestName = "a callback that handles the release")]
    [TestCase("(_, active) => { if (active || paused) Jump(); }", TestName = "a condition that can hold on release")]
    [TestCase("(_, active) => { if (active) Jump(); paused = active; }", TestName = "a callback that does something else as well")]
    public void OneShotIsNotReportedFor(string callback) => Assert.That(Binding(callback).Diagnose(), Is.Empty);

    [TestCase("")]
    [TestCase(", oneShot: false")]
    public void AHeldActionIsNotReported(string options) =>
        Assert.That(Binding("(_, active) => { if (active) Jump(); }", options).Diagnose(), Is.Empty);
}
