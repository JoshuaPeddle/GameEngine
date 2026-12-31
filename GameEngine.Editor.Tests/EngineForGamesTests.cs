using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.Services;

namespace GameEngine.Editor.Tests;

public class EngineForGamesTests
{
    private string _folder = null!;

    [SetUp]
    public void MakeFolder() => _folder = Directory.CreateTempSubdirectory("ge-from-source-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    // Somebody who starts the editor from the engine's source code, as from an IDE, got a game that asked
    // for an engine that nobody has published, and 42 errors.
    [Test]
    public async Task AnEditorStartedFromSourceMakesAGameThatBuilds()
    {
        var said = new List<string>();
        var packages = await EngineForGames.FindAsync(said.Add, AppContext.BaseDirectory);
        var made = await ProjectCreator.CreateAsync(_folder, "Fresh", packages);
        Assert.That(made.Success, Is.True, made.Message);

        var built = await ProcessRunner.RunAsync(ProcessRunner.DotNet, ["build", made.ProjectPath!, "-nologo", "-v", "quiet"],
            _folder, TimeSpan.FromMinutes(5), default);

        Assert.That(built.ExitCode, Is.Zero, built.Tail(20));
        Assert.That(said, Is.EqualTo(new[] { "Packing the engine from its source code. This takes a moment." }));
    }

    [Test]
    public void WithoutAnEngineNoGameIsMade() =>
        Assert.That(async () => await EngineForGames.FindAsync(_ => { }, _folder),
            Throws.TypeOf<OperationException>().With.Message.Contains("came without the engine"));
}
