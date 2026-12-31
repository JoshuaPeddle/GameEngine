using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Mcp.Tests;

public class BuildingTests
{
    // An assistant opened from the Dock found no dotnet, and nothing could be built.
    [Test]
    public void DotNetIsFoundWithoutThePathOfATerminal()
    {
        using var temporary = new TemporaryFolder();
        var home = Path.GetDirectoryName(temporary.Write("net/dotnet", ""))!;
        var other = Path.GetDirectoryName(temporary.Write("other/dotnet", ""))!;
        var bare = string.Join(Path.PathSeparator, "/usr/bin-none", "/bin-none");

        Assert.Multiple(() =>
        {
            Assert.That(ProcessRunner.FindDotNet("dotnet", null, bare, home), Is.EqualTo(Path.Combine(home, "dotnet")));
            Assert.That(ProcessRunner.FindDotNet("dotnet", null, null, home), Is.EqualTo(Path.Combine(home, "dotnet")));
            Assert.That(ProcessRunner.FindDotNet("dotnet", null, other, home), Is.EqualTo(Path.Combine(other, "dotnet")), "the person's own choice comes first");
            Assert.That(ProcessRunner.WithDotNet(bare, Path.Combine(home, "dotnet")), Is.EqualTo(bare + Path.PathSeparator + home));
            Assert.That(ProcessRunner.WithDotNet(other, Path.Combine(home, "dotnet")), Is.EqualTo(other));
        });
    }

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
    public void ChildProcessesSeeOnlyWhatIsKnownToBeHarmless()
    {
        string[] names = ["MY_API_TOKEN", "FAKE_SIGNING_KEY", "GH_PAT", "SOME_AUTH", "RestoreConfigFile", "MSBuildSDKsPath", "ANYTHING_ELSE", "LC_TIME", "NUGET_PACKAGES"];
        var before = names.ToDictionary(name => name, Environment.GetEnvironmentVariable);
        foreach (var name in names)
            Environment.SetEnvironmentVariable(name, "value");
        Environment.SetEnvironmentVariable("HTTPS_PROXY", "http://user:password@proxy");

        try
        {
            var environment = ProcessRunner.Prepare("dotnet", [], Path.GetTempPath()).Environment;
            Assert.That(names.Append("HTTPS_PROXY").Where(environment.ContainsKey), Is.EqualTo(new[] { "LC_TIME", "NUGET_PACKAGES" }));
        }
        finally
        {
            foreach (var (name, value) in before)
                Environment.SetEnvironmentVariable(name, value);
            Environment.SetEnvironmentVariable("HTTPS_PROXY", null);
        }
    }

    [Test]
    public void AProgramThatIsNotInstalledIsNamed()
    {
        Assert.That(async () => await ProcessRunner.RunAsync("no-such-program", [], Path.GetTempPath(), TimeSpan.FromSeconds(30), default),
            Throws.TypeOf<OperationException>().With.Message.Contains("'no-such-program' could not be started"));
    }

    [Test]
    public async Task ALongJobAnswersWithAnIdAndGivesItsResultLater()
    {
        await using var jobs = new JobBoard(SigningFiles.None);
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
        await using var jobs = new JobBoard(SigningFiles.None);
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
        await using (var jobs = new JobBoard(SigningFiles.None))
            await jobs.RunAsync("Baking", temporary.Path, 10, (_, _) => Task.FromResult(OperationResult.Of("Baked.")), default);

        var id = Path.GetFileNameWithoutExtension(Directory.EnumerateFiles(temporary.Path).Single());
        await using var later = new JobBoard(SigningFiles.None);
        var found = await later.WaitAsync(id, temporary.Path, 0, default);

        Assert.That(found.ToJson(), Does.Contain("Baked."));
    }
}
