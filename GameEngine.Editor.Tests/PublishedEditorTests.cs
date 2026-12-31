using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.Services;

namespace GameEngine.Editor.Tests;

/// <summary>
/// Makes games the way a published editor does, from the engine packages beside it. CI publishes one
/// and names its folder. Elsewhere the template of whoever runs the tests would answer, so it is left out.
/// </summary>
public class PublishedEditorTests
{
    private string _folder = null!;
    private EnginePackages _packages = null!;

    [SetUp]
    public void FindPackages()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(EnginePackages.FolderVariable)))
            Assert.Ignore($"Set {EnginePackages.FolderVariable} to the engine-packages folder of a published editor.");

        _packages = EnginePackages.Find(null)!;
        _folder = Directory.CreateTempSubdirectory("ge-published-").FullName;
    }

    [TearDown]
    public void RemoveFolder()
    {
        if (_folder != null)
            Directory.Delete(_folder, recursive: true);
    }

    private static IEnumerable<SampleGame> Samples => SampleGames.All;

    [TestCaseSource(nameof(Samples))]
    public async Task ASampleBuildsWithTheEngineOfTheEditor(SampleGame sample) =>
        await BuildsAsync(await SampleGames.PrepareAsync(sample, _folder, _packages));

    [Test]
    public async Task ANewGameBuildsWithTheEngineOfTheEditor() =>
        await BuildsAsync(await ProjectCreator.CreateAsync(_folder, "Fresh", _packages));

    private async Task BuildsAsync(NewProjectResult made)
    {
        Assert.That(made.Success, Is.True, made.Message);
        await PackageRestore.RunAsync(made.ProjectPath!);

        var project = Path.GetDirectoryName(made.ProjectPath)!;
        var built = await ProcessRunner.RunAsync(ProcessRunner.DotNet, ["build", made.ProjectPath!, "--no-restore", "-nologo", "-v", "quiet"],
            project, TimeSpan.FromMinutes(5), default);

        Assert.That(built.ExitCode, Is.Zero, built.Tail(20));
        Assert.That(File.ReadAllText(Path.Combine(project, "obj", "project.assets.json")), Does.Contain($"GameEngine.Core/{_packages.Version}"));
    }
}
