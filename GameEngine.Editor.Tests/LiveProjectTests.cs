using System.Text.Json;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;
using GameEngine.Editor.ViewModels;
using ReactiveUI.Primitives;

namespace GameEngine.Editor.Tests;

// An agent works on a project through the operations library while the editor has the same
// project open. They share nothing but the folder.
public class LiveProjectTests
{
    private string _folder = null!;
    private string _projectFile = null!;
    private EditorSession _agent = null!;
    private Dictionary<string, Operation> _operations = null!;
    private AssetEditorViewModel _editor = null!;

    private string LevelFile => Path.Combine(_folder, "games", "Hop", "src", "Hop", "levels", "level1.json");

    private string SceneFile => Path.Combine(_folder, "games", "Hop", "src", "Hop", "HopScene.cs");

    private LevelDocumentViewModel Level => _editor.LevelEditor.Level;

    [SetUp]
    public async Task OpenTheSameProjectTwice()
    {
        _folder = Directory.CreateTempSubdirectory("ge-live-").FullName;
        Write("games/Hop/Hop.slnx", "<Solution />");
        Write("games/Hop/src/Hop/Hop.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        Write("games/Hop/src/Hop/HopScene.cs", "public class HopScene : Scene\n{\n    public override int VirtualWidth => 400;\n    public override int VirtualHeight => 300;\n}\n");
        Write("games/Hop/src/Hop/assets.json", """{ "textures": {}, "animations": {}, "sounds": {} }""");
        Write("games/Hop/src/Hop/levels/level1.json", """
            { "metadata": { "name": "One" }, "entities": [
              { "tag": "player", "components": [ { "type": "CTransform", "position": { "x": 1, "y": 1 } } ] },
              { "tag": "wall", "components": [ { "type": "CTransform", "position": { "x": 2, "y": 2 } } ] } ] }
            """);

        var state = Path.Combine(_folder, "state");
        _agent = new EditorSession(new EditorSessionOptions { ProjectsFolder = Path.Combine(_folder, "games"), StateFolder = state });
        _operations = OperationCatalog.For(_agent).ToDictionary(operation => operation.Name);
        await Agent("project_open", new { name = "Hop" });

        _projectFile = Path.Combine(_folder, "games", "Hop", "src", "Hop", "Hop.csproj");
        _editor = new AssetEditorViewModel(new StubFilePicker());
        _editor.ProjectEditor.ProjectFolderPath = _projectFile;
        await _editor.ReloadAssetsAsync(Path.GetDirectoryName(_projectFile)!);
        _editor.Live.Open(_projectFile, state);
        Level.SelectedLevelFile = LevelFile;
        Run(Level.LoadLevelFileCommand.Execute());
        Assert.That(Level.LevelEntities, Has.Count.EqualTo(2));
    }

    [TearDown]
    public async Task Close()
    {
        await _agent.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private void Write(string path, string text)
    {
        var full = Path.Combine(_folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private Task<OperationResult> Agent(string operation, object arguments) =>
        _operations[operation].InvokeAsync(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(arguments))!, default);

    private static void Run(IObservable<RxVoid> command) => ObservableExtensions.Subscribe(command);

    private Task AgentAddsACoin() => Agent("level_edit", new
    {
        level = "level1",
        changes = new[] { new { action = "add", tag = "coin", components = new[] { new { type = "CTransform", position = new { x = 5, y = 5 } } } } }
    });

    [Test]
    public async Task AnAgentsEditAppearsInPlaceAndIsHighlighted()
    {
        var wall = Level.LevelEntities[1];
        Level.SelectedLevelEntity = wall;

        await AgentAddsACoin();
        _editor.Live.Tick();

        Assert.Multiple(() =>
        {
            Assert.That(Level.LevelEntities.Select(entity => entity.Tag), Is.EqualTo(new[] { "player", "wall", "coin" }));
            Assert.That(Level.LevelEntities.Select(entity => entity.RecentlyChanged), Is.EqualTo(new[] { false, false, true }));
            Assert.That(Level.SelectedLevelEntity, Is.SameAs(wall), "what the person was looking at stays selected");
            Assert.That(Level.HasUnsavedChanges, Is.False);
            Assert.That(_editor.Live.Activity[0].Text, Does.StartWith("Added 1 entity"));
        });
    }

    [Test]
    public async Task AHighlightFades()
    {
        await AgentAddsACoin();
        _editor.Live.Tick();

        Level.ExpireHighlights(DateTime.UtcNow.AddSeconds(1));

        Assert.That(Level.HighlightedIds, Is.Empty);
    }

    [Test]
    public async Task TheEditorsOwnUndoTakesAnAgentsEditBack()
    {
        await AgentAddsACoin();
        _editor.Live.Tick();

        Run(Level.UndoCommand.Execute());
        Run(Level.SaveLevelFileCommand.Execute());
        var seen = await Agent("level_read", new { level = "level1" });

        Assert.Multiple(() =>
        {
            Assert.That(Level.LevelEntities, Has.Count.EqualTo(2));
            Assert.That(seen.Data["entities"]!.AsArray(), Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task UnsavedEditsAreNeverReplacedAndNeverSilentlyWin()
    {
        Run(Level.AddEntityCommand.Execute());
        await AgentAddsACoin();
        _editor.Live.Tick();
        var afterTheAgent = await File.ReadAllTextAsync(LevelFile);

        Run(Level.SaveLevelFileCommand.Execute());
        var refused = await File.ReadAllTextAsync(LevelFile);

        Assert.Multiple(() =>
        {
            Assert.That(Level.ChangedOnDisk, Is.True);
            Assert.That(Level.LevelEntities.Select(entity => entity.Tag), Does.Contain("entity1").And.Not.Contain("coin"));
            Assert.That(refused, Is.EqualTo(afterTheAgent));
            Assert.That(_editor.LevelEditor.Status.Message, Does.Contain("changed outside the editor"));
        });

        Run(Level.KeepMineCommand.Execute());
        Run(Level.SaveLevelFileCommand.Execute());
        Assert.That(await File.ReadAllTextAsync(LevelFile), Does.Contain("entity1").And.Not.Contain("coin"));
    }

    [Test]
    public async Task APersonCanTakeTheAgentsVersionInstead()
    {
        Run(Level.AddEntityCommand.Execute());
        await AgentAddsACoin();
        _editor.Live.Tick();

        Run(Level.TakeTheirsCommand.Execute());

        Assert.Multiple(() =>
        {
            Assert.That(Level.LevelEntities.Select(entity => entity.Tag), Is.EqualTo(new[] { "player", "wall", "coin" }));
            Assert.That((Level.ChangedOnDisk, Level.HasUnsavedChanges), Is.EqualTo((false, false)));
        });
    }

    [Test]
    public async Task AnAgentCannotOverwriteWhatAPersonSavedMeanwhile()
    {
        var read = await Agent("level_read", new { level = "level1" });
        Run(Level.AddEntityCommand.Execute());
        Run(Level.SaveLevelFileCommand.Execute());

        Assert.That(async () => await Agent("level_edit", new
        {
            level = "level1",
            revision = read.Data["revision"]!.GetValue<string>(),
            changes = new[] { new { action = "remove", entity = 1 } }
        }), Throws.TypeOf<OperationException>().With.Message.Contains("has changed since"));

        var history = await Agent("history", new { });
        Assert.That(history.ToJson(), Does.Contain("Saved src/Hop/levels/level1.json in the editor."));
    }

    [Test]
    public async Task EditedCodeIsReloadedWithItsChangedLinesMarked()
    {
        _editor.Code.Show(SceneFile);
        await _editor.Code.Document!.InitializeAsync();

        await Agent("files_edit", new
        {
            path = "src/Hop/HopScene.cs", edits = new[] { new { find = "=> 300;", replace = "=> 200;\n    public int Lives => 3;" } }
        });
        _editor.Live.Tick();

        Assert.Multiple(() =>
        {
            Assert.That(_editor.Code.Document!.SourceCode, Does.Contain("Lives => 3"));
            Assert.That(_editor.Code.Document!.ChangedLines, Is.EqualTo(new[] { new CodeEditorViewModel.LineRange(4, 2) }));
            Assert.That(_editor.Code.Document!.IsDirty, Is.False);
        });
    }

    [TestCase("a\nb\nc\nd\ne", "a\nB\nc\nd\nE", "2+1 5+1")]
    [TestCase("a\nb\nc", "a\nx\ny\nb\nc", "2+2")]
    [TestCase("a\nb\nc\nd", "a\nd", "2+1")]
    [TestCase("a\nb", "a\nb", "")]
    [TestCase("a\nb\nc\nd\ne\nf", "a\nc\nd\ne2\nf", "2+1 4+1")]
    public void OnlyTheLinesThatDifferAreMarked(string before, string after, string expected)
    {
        var ranges = CodeEditorViewModel.Difference(before, after);

        Assert.That(string.Join(' ', ranges.Select(range => $"{range.First}+{range.Count}")), Is.EqualTo(expected));
    }

    [Test]
    public async Task FollowingBringsTheChangedPartToTheFrontAndNotFollowingDoesNot()
    {
        await Agent("files_edit", new { path = "src/Hop/HopScene.cs", edits = new[] { new { find = "400", replace = "420" } } });
        _editor.Live.Tick();
        Assert.That(_editor.SelectedTab, Is.EqualTo((int)EditorTab.Project));

        _editor.Live.Follow = true;
        await Agent("files_edit", new { path = "src/Hop/HopScene.cs", edits = new[] { new { find = "420", replace = "440" } } });
        _editor.Live.Tick();
        await _editor.Code.Document!.InitializeAsync();
        Assert.That(_editor.SelectedTab, Is.EqualTo((int)EditorTab.Code));
        Assert.That(() => _editor.Code.Document!.ChangedLines, Is.EqualTo(new[] { new CodeEditorViewModel.LineRange(3, 1) }).After(2000, 20),
            "the file was not open when it changed, so the change is worked out from the history");

        await Agent("level_edit", new
        {
            level = "level2", create = true, changes = new[] { new { action = "add", tag = "goal", components = Array.Empty<object>() } }
        });
        _editor.Live.Tick();
        Assert.That((_editor.SelectedTab, Path.GetFileName(Level.LevelFilePath)), Is.EqualTo(((int)EditorTab.Level, "level2.json")));
        Assert.That(Level.HighlightedIds, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task SavingTheProjectDoesNotDropAssetsAnAgentAdded()
    {
        await Agent("files_edit", new
        {
            path = "src/Hop/assets.json", edits = new[] { new { find = "\"sounds\": {}", replace = "\"sounds\": { \"Hit\": \"sounds/hit.wav\" }" } }
        });

        await _editor.ProjectEditor.SaveProject();

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(_projectFile)!, "assets.json")), Does.Contain("Hit"));
            Assert.That(_editor.SharedSounds.Select(sound => sound.Name), Does.Contain("Hit"));
        });
    }

    [Test]
    public async Task OpeningLaterShowsWhatWasDoneWhileNobodyWatched()
    {
        await AgentAddsACoin();

        var later = new AssetEditorViewModel(new StubFilePicker());
        later.Live.Open(_projectFile, Path.Combine(_folder, "state"));

        Assert.That(later.Live.Activity.Select(item => (item.Text.StartsWith("Added 1 entity"), item.IsNew)), Does.Contain((true, false)));
    }
}
