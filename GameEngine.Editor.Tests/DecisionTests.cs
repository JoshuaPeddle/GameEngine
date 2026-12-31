using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;
using GameEngine.Editor.ViewModels;
using ReactiveUI.Primitives;

namespace GameEngine.Editor.Tests;

// The places where somebody has to say what becomes of work: leaving a level, a game or the
// editor with unsaved edits, and taking back what an assistant did.
public class DecisionTests
{
    private string _folder = null!;
    private AssetEditorViewModel _editor = null!;

    private LevelDocumentViewModel Level => _editor.LevelEditor.Level;

    private string Project(string name) => Path.Combine(_folder, "games", name, "src", name, name + ".csproj");

    private string LevelFile(string name, string level) => Path.Combine(Path.GetDirectoryName(Project(name))!, "levels", level + ".json");

    private string State => Path.Combine(_folder, "state");

    [SetUp]
    public async Task OpenAGame()
    {
        _folder = Directory.CreateTempSubdirectory("ge-decide-").FullName;
        Environment.SetEnvironmentVariable("GAMEENGINE_STATE_FOLDER", State);
        foreach (var name in new[] { "Hop", "Skip" })
        {
            Write(Path.Combine(_folder, "games", name, name + ".slnx"), "<Solution />");
            Write(Project(name), "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
            Write(Path.Combine(Path.GetDirectoryName(Project(name))!, name + "Scene.cs"), $"public class {name}Scene : Scene\n{{\n}}\n");
            Write(Path.Combine(Path.GetDirectoryName(Project(name))!, "assets.json"), """{ "textures": {}, "animations": {}, "sounds": {} }""");
            Write(LevelFile(name, "level1"), """{ "entities": [ { "tag": "player", "components": [] } ] }""");
            Write(LevelFile(name, "level2"), """{ "entities": [ { "tag": "goal", "components": [] } ] }""");
        }

        _editor = new AssetEditorViewModel(new StubFilePicker());
        await _editor.ProjectEditor.OpenAsync(Project("Hop"));
        _editor.LevelEditor.OpenChosenLevel();
        Assert.That(Path.GetFileName(Level.LevelFilePath), Is.EqualTo("level1.json"));
    }

    [TearDown]
    public void Close()
    {
        Environment.SetEnvironmentVariable("GAMEENGINE_STATE_FOLDER", null);
        Directory.Delete(_folder, recursive: true);
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void Run(IObservable<RxVoid> command) => ObservableExtensions.Subscribe(command);

    private void EditLevel() => Run(Level.AddEntityCommand.Execute());

    private IEnumerable<string> Tags => Level.LevelEntities.Select(entity => entity.Tag);

    private void Choose(string level)
    {
        Level.SelectedLevelFile = LevelFile("Hop", level);
        _editor.LevelEditor.OpenChosenLevel();
    }

    [Test]
    public void ChoosingALevelOpensIt()
    {
        Choose("level2");

        Assert.That(Tags, Is.EqualTo(new[] { "goal" }));
    }

    [Test]
    public void ANewLevelIsEmptyAndOpenAndLeavesUnsavedWorkAlone()
    {
        Run(_editor.LevelEditor.NewLevelCommand.Execute());
        Assert.Multiple(() =>
        {
            Assert.That(Path.GetFileName(Level.LevelFilePath), Is.EqualTo("level3.json"));
            Assert.That(Level.SelectedLevelFile, Is.EqualTo(Level.LevelFilePath));
            Assert.That(Level.LevelEntities, Is.Empty);
            Assert.That(Level.LevelFileOptions.Select(Path.GetFileName), Is.EqualTo(new[] { "level1.json", "level2.json", "level3.json" }));
        });

        EditLevel();
        Run(_editor.LevelEditor.NewLevelCommand.Execute());
        Assert.That((Path.GetFileName(Level.LevelFilePath), Tags.Single()), Is.EqualTo(("level3.json", "entity1")));

        Run(Level.SaveLevelFileCommand.Execute());
        Assert.That(File.ReadAllText(LevelFile("Hop", "level3")), Does.Contain("entity1"));
    }

    [Test]
    public void ChoosingALevelNeverDropsUnsavedEdits()
    {
        EditLevel();
        Choose("level2");

        Assert.Multiple(() =>
        {
            Assert.That(Tags, Is.EqualTo(new[] { "player", "entity1" }));
            Assert.That(_editor.LevelEditor.WaitingLevel, Is.EqualTo(LevelFile("Hop", "level2")));
            Assert.That(Level.SelectedLevelFile, Is.EqualTo(Level.LevelFilePath), "the list shows the level that is open");
        });
    }

    [Test]
    public void TheEditsCanBeSavedOnTheWayOrLeftBehind([Values] bool save)
    {
        EditLevel();
        Choose("level2");
        Run((save ? _editor.LevelEditor.SaveAndSwitchCommand : _editor.LevelEditor.DropAndSwitchCommand).Execute());

        Assert.Multiple(() =>
        {
            Assert.That(Tags, Is.EqualTo(new[] { "goal" }));
            Assert.That(File.ReadAllText(LevelFile("Hop", "level1")).Contains("entity1"), Is.EqualTo(save));
            Assert.That(_editor.LevelEditor.WaitingLevel, Is.Null);
        });
    }

    [Test]
    public void SavingOnTheWayStaysWhenSomebodyElseChangedTheLevel()
    {
        EditLevel();
        Write(LevelFile("Hop", "level1"), """{ "entities": [ { "tag": "theirs", "components": [] } ] }""");
        Choose("level2");
        Run(_editor.LevelEditor.SaveAndSwitchCommand.Execute());

        Assert.Multiple(() =>
        {
            Assert.That(Tags, Does.Contain("entity1"));
            Assert.That(Level.ChangedOnDisk, Is.True);
            Assert.That(File.ReadAllText(LevelFile("Hop", "level1")), Does.Contain("theirs"));
        });
    }

    [Test]
    public async Task OpeningAnotherGameNeverDropsUnsavedWork([Values("level", "code")] string kind)
    {
        if (kind == "level")
            EditLevel();
        else
        {
            _editor.Code.Show(Path.Combine(Path.GetDirectoryName(Project("Hop"))!, "HopScene.cs"));
            await _editor.Code.Document!.InitializeAsync();
            _editor.Code.Document.SourceCode = "// mine";
        }

        await _editor.ProjectEditor.OpenAsync(Project("Skip"));
        Assert.Multiple(() =>
        {
            Assert.That(_editor.ProjectEditor.ProjectName, Is.EqualTo("Hop"));
            Assert.That(_editor.ProjectEditor.WaitingProject, Is.EqualTo(Project("Skip")));
            Assert.That(_editor.ProjectEditor.WaitingText, Does.Contain(kind == "level" ? "level1.json" : "HopScene.cs"));
            Assert.That(kind == "level" ? Tags.Last() : _editor.Code.Document!.SourceCode, Is.EqualTo(kind == "level" ? "entity1" : "// mine"));
        });

        Run(_editor.ProjectEditor.DropAndOpenCommand.Execute());
        Assert.That(() => _editor.ProjectEditor.ProjectName, Is.EqualTo("Skip").After(2000, 20));
    }

    [Test]
    public async Task UnsavedWorkCanBeSavedOnTheWayToAnotherGameUnlessItCannot([Values] bool changedByOthers)
    {
        EditLevel();
        if (changedByOthers)
            Write(LevelFile("Hop", "level1"), """{ "entities": [ { "tag": "theirs", "components": [] } ] }""");
        await _editor.ProjectEditor.OpenAsync(Project("Skip"));

        Run(_editor.ProjectEditor.SaveAndOpenCommand.Execute());

        Assert.That(() => _editor.ProjectEditor.WaitingProject, Is.Null.After(2000, 20));
        Assert.Multiple(() =>
        {
            Assert.That(_editor.ProjectEditor.ProjectName, Is.EqualTo(changedByOthers ? "Hop" : "Skip"));
            Assert.That(File.ReadAllText(LevelFile("Hop", "level1")), Does.Contain(changedByOthers ? "theirs" : "entity1"));
            Assert.That(Level.HasUnsavedChanges, Is.EqualTo(changedByOthers));
        });
    }

    [Test]
    public async Task PlaySavesWhatWasEditedSoThatItIsInTheGame()
    {
        EditLevel();

        await _editor.Game.PlayAsync();

        Assert.That(File.ReadAllText(LevelFile("Hop", "level1")), Does.Contain("entity1"));
        Assert.That(Level.CanUndo, Is.True, "and can still be taken back");
    }

    [Test]
    public async Task PlayNeverSavesOverWhatSomebodyElseWroteMeanwhile([Values("level", "code")] string kind)
    {
        var scene = Path.Combine(Path.GetDirectoryName(Project("Hop"))!, "HopScene.cs");
        var file = kind == "level" ? LevelFile("Hop", "level1") : scene;
        const string theirs = """{ "entities": [ { "tag": "theirs", "components": [] } ] }""";
        if (kind == "level")
            EditLevel();
        else
        {
            _editor.Code.Show(scene);
            await _editor.Code.Document!.InitializeAsync();
            _editor.Code.Document.SourceCode = "// mine";
        }

        // Straight to the disk, and with no tick of the live view between, which is the narrowest moment.
        Write(file, theirs);
        await _editor.Game.PlayAsync();

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(file), Is.EqualTo(theirs), "what they wrote is still there");
            Assert.That(kind == "level" ? Level.ChangedOnDisk : _editor.Code.Document!.ChangedOnDisk, Is.True, "the person is asked");
            Assert.That(kind == "level" ? Tags.Last() : _editor.Code.Document!.SourceCode, Is.EqualTo(kind == "level" ? "entity1" : "// mine"), "and what the person wrote is still there too");
            Assert.That(_editor.HasUnsavedWork, Is.True);
        });
    }

    [Test]
    public void AddingComponentsGoesThroughWhatMostThingsNeed()
    {
        EditLevel();
        for (var time = 0; time < 3; time++)
            Run(Level.AddComponentCommand.Execute());

        Assert.That(Level.SelectedLevelEntity!.Components.Select(component => component.Type), Is.EqualTo(new[] { "CTransform", "CAnimation", "CBoundingBox" }));
    }

    [Test]
    public async Task NothingOfTheOldGameIsLeftInTheNewOne()
    {
        await _editor.ProjectEditor.OpenAsync(Project("Skip"));

        Assert.Multiple(() =>
        {
            Assert.That((Level.LevelFilePath, Level.LevelEntities.Count, Level.HasUnsavedChanges), Is.EqualTo(((string?)null, 0, false)));
            Assert.That(Level.SelectedLevelFile, Is.EqualTo(LevelFile("Skip", "level1")));
            Assert.That(_editor.Code.Files.Select(file => file.Name), Does.Contain("src/Skip/SkipScene.cs").And.Not.Contain("src/Hop/HopScene.cs"));
            Assert.That(_editor.Code.SelectedFile?.Name, Is.EqualTo("src/Skip/SkipScene.cs"), "there is something to read at once");
        });
    }

    [Test]
    public async Task SaveAllSavesEveryKindOfWork()
    {
        EditLevel();
        var scene = Path.Combine(Path.GetDirectoryName(Project("Hop"))!, "HopScene.cs");
        _editor.Code.Show(scene);
        await _editor.Code.Document!.InitializeAsync();
        _editor.Code.Document.SourceCode = "// mine";
        _editor.SharedSounds.Add(new Models.Sound("Hit", Path.Combine(Path.GetDirectoryName(Project("Hop"))!, "assets", "sounds", "hit.wav")));
        _editor.LookForUnsavedWork();
        Assert.That(_editor.UnsavedSummary, Is.EqualTo("Not saved: level1.json and 2 more"));

        Assert.That(await _editor.SaveAllAsync(), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(LevelFile("Hop", "level1")), Does.Contain("entity1"));
            Assert.That(File.ReadAllText(scene), Is.EqualTo("// mine"));
            Assert.That(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Project("Hop"))!, "assets.json")), Does.Contain("Hit"));
            Assert.That(_editor.UnsavedSummary, Is.Empty);
        });
    }

    [AvaloniaTest]
    public async Task TheWindowAsksBeforeUnsavedWorkIsLost()
    {
        var window = new AssetEditorWindow();
        window.Show();
        var editor = (AssetEditorViewModel)window.DataContext!;
        await editor.ProjectEditor.OpenAsync(Project("Hop"));
        editor.LevelEditor.OpenChosenLevel();
        Assert.That(window.MayClose(), Is.True);

        Run(editor.LevelEditor.Level.AddEntityCommand.Execute());
        Assert.That((window.MayClose(), editor.AsksBeforeClosing), Is.EqualTo((false, true)));

        Dispatcher.UIThread.RunJobs();
        var save = window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "SaveAndCloseButton");
        save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Multiple(() =>
        {
            Assert.That(window.IsVisible, Is.False);
            Assert.That(File.ReadAllText(LevelFile("Hop", "level1")), Does.Contain("entity1"));
        });
    }

    private async Task<Dictionary<string, Operation>> ConnectAsync(EditorSession agent)
    {
        var operations = OperationCatalog.For(agent).ToDictionary(operation => operation.Name);
        await Call(operations, "project_open", new { name = "Hop" });
        return operations;
    }

    private static Task<OperationResult> Call(Dictionary<string, Operation> operations, string operation, object arguments) =>
        operations[operation].InvokeAsync(JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(arguments))!, default);

    [Test]
    public async Task ThePersonCanTakeBackWhatAnAssistantDidLast()
    {
        await using var agent = new EditorSession(new EditorSessionOptions { ProjectsFolder = Path.Combine(_folder, "games"), StateFolder = State });
        var operations = await ConnectAsync(agent);
        var before = File.ReadAllText(LevelFile("Hop", "level1"));
        await Call(operations, "level_edit", new { level = "level1", changes = new[] { new { action = "add", tag = "coin", components = Array.Empty<object>() } } });
        _editor.Live.Tick();

        Assert.Multiple(() =>
        {
            Assert.That(Tags, Does.Contain("coin"));
            Assert.That((_editor.Live.LatestItem!.Kind, _editor.Live.IsFresh), Is.EqualTo(("LEVEL", true)));
            Assert.That(_editor.Live.LatestItem!.Files, Is.EqualTo(new[] { "src/Hop/levels/level1.json" }));
            Assert.That(_editor.Live.NextUndo, Is.Not.Null);
        });

        Run(_editor.Live.UndoLatestCommand.Execute());
        Assert.That(() => _editor.Live.Activity[0].Kind, Is.EqualTo("YOU").After(3000, 20));
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(LevelFile("Hop", "level1")), Is.EqualTo(before));
            Assert.That(Tags, Does.Not.Contain("coin"), "the open level shows it at once");
            Assert.That(_editor.Live.NextUndo, Is.Null);
            Assert.That(_editor.Live.LatestItem!.Who, Is.EqualTo("Your latest step"), "what the person does is not told as the assistant's step");
        });

        var history = await Call(operations, "history", new { });
        Assert.That(history.ToJson(), Does.Contain("Undid in the editor"), "the assistant can see it too");
    }

    [Test]
    public async Task TakingBackLeavesAFileAloneThatWasChangedSince()
    {
        await using var agent = new EditorSession(new EditorSessionOptions { ProjectsFolder = Path.Combine(_folder, "games"), StateFolder = State });
        var operations = await ConnectAsync(agent);
        await Call(operations, "level_edit", new { level = "level1", changes = new[] { new { action = "add", tag = "coin", components = Array.Empty<object>() } } });
        _editor.Live.Tick();
        EditLevel();
        Run(Level.SaveLevelFileCommand.Execute());
        var saved = File.ReadAllText(LevelFile("Hop", "level1"));

        Run(_editor.Live.UndoLatestCommand.Execute());

        Assert.That(() => _editor.Live.UndoProblem, Does.StartWith("Not undone").After(3000, 20));
        Assert.That(File.ReadAllText(LevelFile("Hop", "level1")), Is.EqualTo(saved));
    }

    [Test]
    public async Task AStepLeadsToWhatItChanged()
    {
        await using var agent = new EditorSession(new EditorSessionOptions { ProjectsFolder = Path.Combine(_folder, "games"), StateFolder = State });
        var operations = await ConnectAsync(agent);
        await Call(operations, "files_edit", new { path = "src/Hop/HopScene.cs", edits = new[] { new { find = "{\n}", replace = "{\n    // a rule\n}" } } });
        _editor.Live.Tick();
        _editor.SelectedTab = (int)EditorTab.Level;

        ObservableExtensions.Subscribe(_editor.Live.ShowCommand.Execute(_editor.Live.LatestItem!));

        Assert.That((_editor.SelectedTab, _editor.Code.SelectedFile?.Name), Is.EqualTo(((int)EditorTab.Code, "src/Hop/HopScene.cs")));
    }

    [AvaloniaTest]
    public async Task FollowingShowsAPictureAsSoonAsItIsMadeAndAgainWhenItIsReplaced()
    {
        await using var agent = new EditorSession(new EditorSessionOptions { ProjectsFolder = Path.Combine(_folder, "games"), StateFolder = State });
        var operations = await ConnectAsync(agent);
        _editor.Live.Follow = true;

        await Draw(replace: false);
        var first = await Shown(null);
        await Draw(replace: true);
        var second = await Shown(first);

        Assert.Multiple(() =>
        {
            Assert.That(_editor.SelectedTab, Is.EqualTo((int)EditorTab.Textures));
            Assert.That((first.Path, second.Path), Is.EqualTo((second.Path, first.Path)));
        });

        Task Draw(bool replace) => Call(operations, "asset_add", new
        {
            name = "Lamp", replace, shapes = new { width = 8, height = 8, frames = new[] { new[] { new { kind = "circle", cx = 4, cy = 4, r = replace ? 2 : 4, fill = "#ffcc00" } } } }
        });

        async Task<Models.Texture> Shown(Models.Texture? before)
        {
            for (var patience = 0; patience < 200 && (_editor.TextureEditor.SelectedTexture is null || _editor.TextureEditor.SelectedTexture == before); patience++)
            {
                _editor.Live.Tick();
                await Task.Delay(20);
            }

            Assert.That(_editor.TextureEditor.SelectedTexture, Is.Not.Null.And.Not.SameAs(before));
            return _editor.TextureEditor.SelectedTexture!;
        }
    }
}
