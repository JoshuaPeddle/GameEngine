using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Mcp.Tests;

public class BuildingTests
{
    [Test]
    public void ReadsCompilerNuGetAndMsBuildMessages()
    {
        using var temporary = new TemporaryFolder();
        var files = new ConfinedFolder(temporary.Path);
        var root = files.Root;

        var diagnostics = BuildDiagnostic.Parse(
        [
            $"{root}/src/Game/Scene.cs(12,5): warning CS0168: The variable 'x' is declared but never used [{root}/src/Game/Game.csproj]",
            $"{root}/src/Game/Scene.cs(18,21): error CS0103: The name 'y (z)' does not exist: really [{root}/src/Game/Game.csproj]",
            $"{root}/src/Game/Scene.cs(18,21): error CS0103: The name 'y (z)' does not exist: really [{root}/src/Game/Game.csproj]",
            $"{root}/src/Game/Game.csproj : error NU1101: Unable to find package Foo.",
            "MSBUILD : error MSB1009: Project file does not exist.",
            $"/usr/share/dotnet/packs/Some.targets(25,3): error : This version requires Xcode 26.6. [{root}/src/Game/Game.csproj]",
            "  Game -> /somewhere/Game.dll",
            "Build error log: nothing"
        ], files);

        Assert.That(diagnostics, Is.EqualTo(new[]
        {
            new BuildDiagnostic("error", "CS0103", "The name 'y (z)' does not exist: really", "src/Game/Scene.cs", 18, 21),
            new BuildDiagnostic("error", "NU1101", "Unable to find package Foo.", "src/Game/Game.csproj"),
            new BuildDiagnostic("error", "MSB1009", "Project file does not exist."),
            new BuildDiagnostic("error", "BUILD", "This version requires Xcode 26.6.", "Some.targets", 25, 3),
            new BuildDiagnostic("warning", "CS0168", "The variable 'x' is declared but never used", "src/Game/Scene.cs", 12, 5)
        }));
    }

    [Test]
    public void ChildProcessesDoNotInheritCredentialsOrBuildOverrides()
    {
        string[] names = ["MY_API_TOKEN", "STORE_PASSWORD", "RestoreConfigFile", "MSBuildSDKsPath", "HARMLESS"];
        foreach (var name in names)
            Environment.SetEnvironmentVariable(name, "value");

        try
        {
            var environment = ProcessRunner.Prepare("dotnet", [], Path.GetTempPath()).Environment;
            Assert.That(names.Where(environment.ContainsKey), Is.EqualTo(new[] { "HARMLESS" }));
        }
        finally
        {
            foreach (var name in names)
                Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Test]
    public async Task ALongJobAnswersWithAnIdAndGivesItsResultLater()
    {
        await using var jobs = new JobBoard();
        var finish = new TaskCompletionSource();

        var first = await jobs.RunAsync("Baking", null, 0, async (progress, _) =>
        {
            progress.Latest = "Half way.";
            await finish.Task;
            return OperationResult.Of("Baked.");
        }, default);
        var id = first.Data["job"]!.GetValue<string>();
        finish.SetResult();
        var second = await jobs.WaitAsync(id, null, 10, default);

        Assert.That((first.Data["status"]!.GetValue<string>(), second.Summary), Is.EqualTo(("running", "Baked.")));
    }

    [Test]
    public async Task ACancelledJobStopsItsWork()
    {
        await using var jobs = new JobBoard();
        var (working, stopped) = (new TaskCompletionSource(), new TaskCompletionSource());

        var started = await jobs.RunAsync("Baking", null, 0, async (_, cancellation) =>
        {
            working.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellation);
            }
            finally
            {
                stopped.SetResult();
            }
            return OperationResult.Of("Baked.");
        }, default);
        var id = started.Data["job"]!.GetValue<string>();
        await working.Task.WaitAsync(TimeSpan.FromSeconds(10));
        jobs.Cancel(id);

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(async () => await jobs.WaitAsync(id, null, 10, default),
            Throws.TypeOf<OperationException>().With.Message.Contains("was cancelled"));
    }

    [Test]
    public async Task AResultOutlivesTheSessionThatMadeIt()
    {
        using var temporary = new TemporaryFolder();
        await using (var jobs = new JobBoard())
            await jobs.RunAsync("Baking", temporary.Path, 10, (_, _) => Task.FromResult(OperationResult.Of("Baked.")), default);

        var id = Path.GetFileNameWithoutExtension(Directory.EnumerateFiles(temporary.Path).Single());
        await using var later = new JobBoard();
        var found = await later.WaitAsync(id, temporary.Path, 0, default);

        Assert.That(found.ToJson(), Does.Contain("Baked."));
    }
}
