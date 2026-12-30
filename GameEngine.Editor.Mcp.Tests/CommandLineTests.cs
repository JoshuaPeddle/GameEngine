using System.Diagnostics;
using System.Text.Json.Nodes;

namespace GameEngine.Editor.Mcp.Tests;

[Category("EndToEnd")]
public class CommandLineTests
{
    private TemporaryFolder _temporary = null!;
    private string _packages = null!;

    [OneTimeSetUp]
    public async Task Prepare()
    {
        _temporary = new TemporaryFolder();
        _packages = await EditorServer.PackagesAsync();
    }

    [OneTimeTearDown]
    public void Clean() => _temporary.Dispose();

    private (int ExitCode, JsonNode Answer) Run(string? project, string operation, string? arguments = null)
    {
        using var process = Begin(Path.Combine(_temporary.Path, "images"), project, operation, arguments);
        return Finish(process);
    }

    private static (int ExitCode, JsonNode Answer) Finish(Process process)
    {
        _ = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, JsonNode.Parse(output)!);
    }

    private Process Begin(string images, string? project, string? operation, string? arguments = null)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "GameEngine.Editor.Mcp.dll"),
                     "--projects", Path.Combine(_temporary.Path, "games"), "--state", Path.Combine(_temporary.Path, "state"),
                     "--engine-packages", _packages, "--images", images
                 })
            start.ArgumentList.Add(argument);
        if (project != null)
        {
            start.ArgumentList.Add("--project");
            start.ArgumentList.Add(project);
        }

        if (operation != null)
            start.ArgumentList.Add(operation);
        if (arguments != null)
            start.ArgumentList.Add(arguments);

        return Process.Start(start)!;
    }

    [Test]
    public void AGameIsMadeAndPlayedOneCommandAtATime()
    {
        var made = Run(null, "project_create", """{ "name": "Typed" }""");
        var played = Run("Typed", "play_start", """{ "steps": [{ "hold": ["Right"], "ticks": 20 }] }""");
        var further = Run("Typed", "play_start", """{ "recording": "last", "steps": [{ "ticks": 5 }] }""");

        Assert.Multiple(() =>
        {
            Assert.That(made.ExitCode, Is.Zero, made.Answer.ToJsonString());
            Assert.That(File.Exists(played.Answer["images"]![0]!["file"]!.GetValue<string>()), Is.True);
            Assert.That((played.Answer["tick"]!.GetValue<int>(), further.Answer["tick"]!.GetValue<int>()), Is.EqualTo((20, 25)));
        });
    }

    [Test]
    public void ARefusalIsJsonAndAnExitCode()
    {
        var (code, answer) = Run(null, "project_open", """{ "name": "Nowhere" }""");

        Assert.That((code, answer["error"]!.GetValue<string>()), Is.EqualTo((1, answer["error"]!.GetValue<string>())));
        Assert.That(answer["error"]!.GetValue<string>(), Does.Contain("There is no project 'Nowhere'"));
    }

    [Test]
    public void OperationsDescribeThemselves()
    {
        var one = Run(null, "operations", "level_edit").Answer;

        Assert.That(one["arguments"]!["properties"]!["changes"], Is.Not.Null);
    }

    // A shell goes on after '&&' when the exit code is 0, so a build that failed must not say 0.
    [Test]
    public void WorkThatFailedDoesNotExitAsIfItHadSucceeded()
    {
        Run(null, "project_create", """{ "name": "Broken" }""");
        var source = Path.Combine(_temporary.Path, "games", "Broken", "src", "Broken", "Bad.cs");
        File.WriteAllText(source, "this is not C#");

        var results = new[] { "game_build", "tests_run", "play_start" }.Select(operation => (operation, Run("Broken", operation))).ToArray();

        Assert.Multiple(() =>
        {
            var check = Run("Broken", "release_check", """{ "platforms": ["android"] }""");
            Assert.That((check.ExitCode, check.Answer["ready"]!.GetValue<bool>()), Is.EqualTo((1, false)), "a script goes on to release otherwise");
            foreach (var (operation, (code, answer)) in results)
                Assert.That((code, answer["succeeded"]?.GetValue<bool>()), Is.EqualTo((1, (bool?)false)), $"{operation}: {answer.ToJsonString()}");
        });
    }

    [Test]
    public void ASceneThatThrowsIsAFailureToo()
    {
        Run(null, "project_create", """{ "name": "Faulty" }""");
        var scene = Path.Combine(_temporary.Path, "games", "Faulty", "src", "Faulty", "MainScene.cs");
        File.WriteAllText(scene, """
            using GameEngine.Core;
            namespace Faulty;
            public class MainScene : Scene { public override void Update(float deltaTime) => throw new System.InvalidOperationException("no"); }
            """);

        var (code, answer) = Run("Faulty", "play_start", """{ "steps": [{ "ticks": 2 }] }""");

        Assert.That(code, Is.EqualTo(1), answer.ToJsonString());
    }

    [Test]
    public void APlaceThatCannotBeWrittenToIsReportedBeforeAnythingIsDone()
    {
        var file = _temporary.Write("a-file", "x");
        using var process = Begin(Path.Combine(file, "images"), null, "project_create", """{ "name": "Never" }""");
        var (code, answer) = Finish(process);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(1));
            Assert.That(answer["error"]!.GetValue<string>(), Does.Contain("--images"));
            Assert.That(Directory.Exists(Path.Combine(_temporary.Path, "games", "Never")), Is.False);
        });
    }

    private static (int ExitCode, string Output, string Errors) Program(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "GameEngine.Editor.Mcp.dll"), .. arguments])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, errors.Result);
    }

    [Test]
    public void AnUnknownWordIsAnErrorInJsonAndNotAServer()
    {
        var (code, output, _) = Program("paly_start", "--projects", Path.Combine(_temporary.Path, "games"));

        Assert.That((code, JsonNode.Parse(output)!["error"]!.GetValue<string>()), Is.EqualTo((1, JsonNode.Parse(output)!["error"]!.GetValue<string>())));
        Assert.That(output, Does.Contain("There is no operation 'paly_start'"));
    }

    [Test]
    public void AskingAboutTheEngineNeedsNoFolderOfGames()
    {
        var (code, output, _) = Program("engine_reference", """{ "topics": ["overview"] }""");

        Assert.That((code, output.Contains("Complete example")), Is.EqualTo((0, true)));
    }

    [Test]
    public void SetupShowsACompleteEntryAndChangesNothing()
    {
        var (code, output, _) = Program("setup", "json", "--projects", _temporary.Path);
        var entry = JsonNode.Parse(output)!["mcpServers"]!["gameengine"]!;
        var arguments = entry["args"]!.AsArray().Select(argument => argument!.GetValue<string>()).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero);
            Assert.That(Path.IsPathFullyQualified(entry["command"]!.GetValue<string>()), Is.True, "a client has no PATH to look in");
            Assert.That(arguments[^3..], Is.EqualTo(new[] { "mcp", "--projects", _temporary.Path }));
            Assert.That(Program("setup").Output, Does.Contain("claude mcp add gameengine").And.Contain("codex mcp add gameengine").And.Contain("\"mcpServers\""));
            Assert.That(Program("setup", "emacs").ExitCode, Is.EqualTo(1));
        });
    }

    [Test]
    public void SetupAddsToAFileOnlyWhenAskedAndKeepsWhatWasThere()
    {
        var file = _temporary.Write("client.json", """{ "theme": "dark", "mcpServers": { "other": { "command": "x" } } }""");
        var broken = _temporary.Write("broken.json", "{ not json");

        Assert.That(Program("setup", "json", "--write", file, "--projects", _temporary.Path).ExitCode, Is.Zero);
        var (code, _, errors) = Program("setup", "json", "--write", broken);

        var written = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Multiple(() =>
        {
            Assert.That((written["theme"]!.GetValue<string>(), written["mcpServers"]!["other"]!["command"]!.GetValue<string>()), Is.EqualTo(("dark", "x")));
            Assert.That(written["mcpServers"]!["gameengine"]!["command"], Is.Not.Null);
            Assert.That(File.Exists(file + ".before"), Is.True);
            Assert.That((code, File.ReadAllText(broken)), Is.EqualTo((1, "{ not json")), errors);
        });
    }

    // Ctrl+C takes the same way. It has no case here because a shell makes the jobs it runs in the
    // background ignore it, and so would everything this test starts.
    [TestCase("-TERM", 143)]
    [Platform(Exclude = "Win", Reason = "There are no such signals there.")]
    public void ASignalStopsTheWorkAndStillAnswers(string signal, int expected)
    {
        var name = "Stopped" + expected;
        Run(null, "project_create", $$"""{ "name": "{{name}}" }""");
        File.WriteAllText(Path.Combine(_temporary.Path, "games", name, "Directory.Build.targets"),
            $"""<Project><Target Name="Wait" BeforeTargets="CoreCompile"><Exec Command="sleep {expected}.5" /></Target></Project>""");

        using var process = Begin(Path.Combine(_temporary.Path, "images"), name, "game_build");
        Assert.That(() => Sleeping(expected), Is.True.After(90_000, 200), "the build has to be under way");
        using (var kill = Process.Start("kill", [signal, process.Id.ToString()]))
            kill.WaitForExit();
        var (code, answer) = Finish(process);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(expected));
            Assert.That(answer["error"]!.GetValue<string>(), Does.Contain("stopped"));
            Assert.That(() => Sleeping(expected), Is.False.After(10_000, 200), "the build ends with the command");
        });
    }

    private static bool Sleeping(int seconds)
    {
        var start = new ProcessStartInfo("ps", ["-axo", "command="]) { RedirectStandardOutput = true };
        using var list = Process.Start(start)!;
        return list.StandardOutput.ReadToEnd().Split('\n').Any(line => line.Trim() == $"sleep {seconds}.5");
    }
}
