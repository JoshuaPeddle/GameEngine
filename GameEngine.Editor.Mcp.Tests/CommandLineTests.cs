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
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "GameEngine.Editor.Cli.dll"),
                     "--projects", Path.Combine(_temporary.Path, "games"), "--state", Path.Combine(_temporary.Path, "state"),
                     "--engine-packages", _packages, "--images", Path.Combine(_temporary.Path, "images")
                 })
            start.ArgumentList.Add(argument);
        if (project != null)
        {
            start.ArgumentList.Add("--project");
            start.ArgumentList.Add(project);
        }

        start.ArgumentList.Add(operation);
        if (arguments != null)
            start.ArgumentList.Add(arguments);

        using var process = Process.Start(start)!;
        _ = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, JsonNode.Parse(output)!);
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
}
