using System.Text.Json;
using Avalonia.Headless.NUnit;
using GameEngine.Editor.Models;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Catalog;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.ViewModels;
using ReactiveUI.Primitives;
using SkiaSharp;

namespace GameEngine.Editor.Tests;

// Every panel that can hold work a person has not saved, while an agent changes the same
// thing on disk. The rule is the same everywhere: nothing unsaved is replaced, the person is
// told, and nothing of either side is lost without someone choosing it.
public class UnsavedWorkTests
{
    private string _folder = null!;
    private EditorSession _agent = null!;
    private Dictionary<string, Operation> _operations = null!;
    private AssetEditorViewModel _editor = null!;

    private string Game => Path.Combine(_folder, "games", "Hop", "src", "Hop");

    private string State => Path.Combine(_folder, "state");

    private string Manifest => File.ReadAllText(Path.Combine(Game, "assets.json"));

    private async Task Open()
    {
        _folder = Directory.CreateTempSubdirectory("ge-unsaved-").FullName;
        Write("Hop.slnx", "<Solution />");
        Write("src/Hop/Hop.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        Write("src/Hop/HopScene.cs", "public class HopScene : Scene\n{\n}\n");
        Write("src/Hop/assets.json", """
            { "textures": { "TexHero": "images/hero.png" }, "animations": { "Hero": { "texture": "TexHero", "frames": 1, "frameDelayMs": 0 } }, "sounds": { "Hit": "sounds/hit.wav" } }
            """);
        Write("src/Hop/levels/level1.json", """{ "entities": [ { "tag": "player", "components": [] } ] }""");
        Paint("hero.png", SKColors.Red);

        _agent = new EditorSession(new EditorSessionOptions { ProjectsFolder = Path.Combine(_folder, "games"), StateFolder = State });
        _operations = OperationCatalog.For(_agent).ToDictionary(operation => operation.Name);
        await Agent("project_open", new { name = "Hop" });

        _editor = new AssetEditorViewModel(new StubFilePicker());
        _editor.ProjectEditor.ProjectFolderPath = Path.Combine(Game, "Hop.csproj");
        await _editor.ReloadAssetsAsync(Game);
        _editor.Live.Open(_editor.ProjectEditor.ProjectFolderPath, State);
    }

    [TearDown]
    public async Task Close()
    {
        await _agent.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private void Write(string path, string text)
    {
        var full = Path.Combine(_folder, "games", "Hop", path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private void Paint(string name, SKColor color)
    {
        Directory.CreateDirectory(Path.Combine(Game, "assets", "images"));
        using var bitmap = new SKBitmap(8, 8);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(Game, "assets", "images", name), data.ToArray());
    }

    private Task<OperationResult> Agent(string operation, object arguments) =>
        _operations[operation].InvokeAsync(
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(arguments))!, default);

    private Task AgentAddsASound() => Agent("files_edit", new
    {
        path = "src/Hop/assets.json", edits = new[] { new { find = "\"sounds\": {", replace = "\"sounds\": { \"Theirs\": \"sounds/theirs.wav\"," } }
    });

    // Reading pictures takes the editor a moment, and waiting for it must not stop it.
    private static async Task Until(Func<bool> condition, string what)
    {
        for (var patience = 0; patience < 200 && !condition(); patience++)
            await Task.Delay(20);
        Assert.That(condition(), Is.True, what);
    }

    private static void Run(IObservable<RxVoid> command) => ObservableExtensions.Subscribe(command);

    private void Add(string kind)
    {
        switch (kind)
        {
            case "texture":
                Paint("mine.png", SKColors.Blue);
                var file = Path.Combine(Game, "assets", "images", "mine.png");
                _editor.SharedTextures.Add(new Texture("Mine", file, Task.FromResult(new Avalonia.Media.Imaging.Bitmap(file))));
                break;
            case "animation":
                _editor.AnimationEditor.SelectedTexture = _editor.SharedTextures[0];
                _editor.AnimationEditor.AnimationName = "Mine";
                _editor.AnimationEditor.FrameCount = 1;
                Run(_editor.AnimationEditor.SaveAnimationCommand.Execute());
                break;
            default:
                _editor.SharedSounds.Add(new Sound("Mine", Path.Combine(Game, "assets", "sounds", "mine.wav")));
                break;
        }
    }

    private string[] Names() =>
    [
        .. _editor.SharedTextures.Select(texture => texture.Name),
        .. _editor.SharedAnimations.Select(animation => animation.Name),
        .. _editor.SharedSounds.Select(sound => sound.Name)
    ];

    [AvaloniaTest]
    [TestCase("texture")]
    [TestCase("animation")]
    [TestCase("sound")]
    public async Task AnUnsavedAssetIsKeptAndThePersonDecides(string kind)
    {
        await Open();
        Add(kind);
        await AgentAddsASound();
        _editor.Live.Tick();

        Assert.That(Names(), Does.Contain("Mine").And.Not.Contain("Theirs"));
        Assert.That(_editor.AssetsChangedOutside, Is.True);

        await _editor.ProjectEditor.SaveProject();
        Assert.That(Manifest, Does.Contain("Theirs").And.Not.Contain("Mine"), "saving waits for the decision");

        Run(_editor.KeepMyAssetsCommand.Execute());
        await Until(() => !_editor.AssetsChangedOutside, "the decision is carried out");
        await _editor.ProjectEditor.SaveProject();
        Assert.Multiple(() =>
        {
            Assert.That(_editor.AssetsChangedOutside, Is.False);
            Assert.That(Manifest, Does.Contain("Mine").And.Contain("Theirs"), "keeping mine does not throw away what was added meanwhile");
        });
    }

    [AvaloniaTest]
    public async Task SomethingAddedWhileTheListsAreBeingReadIsKeptToo()
    {
        await Open();
        await AgentAddsASound();

        _editor.Live.Tick();
        Add("sound");
        await Until(() => _editor.AssetsChangedOutside, "the person is asked");

        Assert.That(Names(), Does.Contain("Mine").And.Not.Contain("Theirs"));
    }

    [AvaloniaTest]
    public async Task ThePersonCanTakeTheOtherAssetsInstead()
    {
        await Open();
        Add("sound");
        await AgentAddsASound();
        _editor.Live.Tick();

        Run(_editor.TakeTheirAssetsCommand.Execute());

        await Until(() => Names().Contains("Theirs") && !Names().Contains("Mine") && !_editor.AssetsChangedOutside, "theirs replace mine");
    }

    [AvaloniaTest]
    public async Task AHalfFilledAnimationFormSurvivesAnUpdate()
    {
        await Open();
        _editor.AnimationEditor.SelectedTexture = _editor.SharedTextures[0];
        _editor.AnimationEditor.AnimationName = "Walk";

        await AgentAddsASound();
        _editor.Live.Tick();
        await Until(() => Names().Contains("Theirs"), "the new sound is shown");

        Assert.Multiple(() =>
        {
            Assert.That(_editor.SharedTextures, Does.Contain(_editor.AnimationEditor.SelectedTexture),
                "a list that shows the same picture as a new object drops the selection made in it");
        });
    }

    [AvaloniaTest]
    public async Task PicturesCanStillBeShownAfterSaving()
    {
        await Open();
        Add("texture");

        await _editor.ProjectEditor.SaveProject();

        foreach (var texture in _editor.SharedTextures)
            Assert.That((await texture.Bitmap!).PixelSize.Width, Is.EqualTo(8), texture.Name);
    }

    [AvaloniaTest]
    public async Task AssetsThatCannotBeReadLeaveTheListsAndTheFileAlone()
    {
        await Open();
        Write("src/Hop/assets/images/hero.png", "not a picture");
        await AgentAddsASound();
        var theirs = Manifest;

        _editor.Live.Tick();
        await Until(() => _editor.AssetsProblem != null, "the person is told");
        Add("sound");
        await _editor.ProjectEditor.SaveProject();

        Assert.Multiple(() =>
        {
            Assert.That(Names(), Does.Contain("Hero"));
            Assert.That(Manifest, Is.EqualTo(theirs), "what could not be read must not be overwritten");
        });
    }

    [AvaloniaTest]
    public async Task ARenamedEntityIsUnsavedWork()
    {
        await Open();
        var level = _editor.LevelEditor.Level;
        level.SelectedLevelFile = Path.Combine(Game, "levels", "level1.json");
        Run(level.LoadLevelFileCommand.Execute());
        level.LevelEntities[0].Tag = "hero";

        await Agent("level_edit", new { level = "level1", changes = new[] { new { action = "add", tag = "coin", components = Array.Empty<object>() } } });
        _editor.Live.Tick();

        Assert.Multiple(() =>
        {
            Assert.That(level.HasUnsavedChanges, Is.True);
            Assert.That(level.LevelEntities[0].Tag, Is.EqualTo("hero"));
            Assert.That(level.ChangedOnDisk, Is.True);
        });

        Run(level.UndoCommand.Execute());
        Assert.That(level.LevelEntities[0].Tag, Is.EqualTo("player"));
    }

    [AvaloniaTest]
    public async Task UnsavedCodeIsKeptAndItsSaveWaitsForADecision()
    {
        await Open();
        var file = Path.Combine(Game, "HopScene.cs");
        _editor.Code.Show(file);
        var document = _editor.Code.Document!;
        await document.InitializeAsync();
        document.SourceCode += "// mine";

        await Agent("files_edit", new { path = "src/Hop/HopScene.cs", edits = new[] { new { find = "{", replace = "{ // theirs" } } });
        _editor.Live.Tick();
        Run(document.SaveCommand.Execute());

        Assert.Multiple(() =>
        {
            Assert.That(document.ChangedOnDisk, Is.True);
            Assert.That(document.SourceCode, Does.Contain("// mine").And.Not.Contain("// theirs"));
            Assert.That(File.ReadAllText(file), Does.Contain("// theirs").And.Not.Contain("// mine"));
        });

        document.KeepMine();
        Run(document.SaveCommand.Execute());
        Assert.That(() => File.ReadAllText(file), Does.Contain("// mine").After(2000, 20));
    }

    [AvaloniaTest]
    public async Task UnsavedCodeStaysReachableWhenItsFileIsDeleted()
    {
        await Open();
        var file = Path.Combine(Game, "HopScene.cs");
        _editor.Code.Show(file);
        await _editor.Code.Document!.InitializeAsync();
        _editor.Code.Document.SourceCode += "// mine";

        File.Delete(file);
        for (var tick = 0; tick < 6; tick++)
            _editor.Live.Tick();

        Assert.That(_editor.Code.Files.Select(code => Path.GetFileName(code.Path)), Does.Contain("HopScene.cs"));
        Assert.That(_editor.Code.Document?.SourceCode, Does.Contain("// mine"));
    }

    [AvaloniaTest]
    public async Task ASaveWaitsItsTurnBehindAnAgentsWrite()
    {
        await Open();
        var level = _editor.LevelEditor.Level;
        level.SelectedLevelFile = Path.Combine(Game, "levels", "level1.json");
        Run(level.LoadLevelFileCommand.Execute());
        Run(level.AddEntityCommand.Execute());
        var before = File.ReadAllText(Path.Combine(Game, "levels", "level1.json"));

        using (await new ProjectState(State, ConfinedFolder.RealPath(Path.Combine(_folder, "games", "Hop"))).LockAsync("files", TimeSpan.Zero, default))
            Run(level.SaveLevelFileCommand.Execute());

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(Path.Combine(Game, "levels", "level1.json")), Is.EqualTo(before));
            Assert.That(level.HasUnsavedChanges, Is.True);
        });

        Run(level.SaveLevelFileCommand.Execute());
        Assert.That(level.HasUnsavedChanges, Is.False);
    }

    // Scene code can hang or exit the process it runs in, and this one holds unsaved work.
    [AvaloniaTest]
    public async Task FollowingAnAgentShowsItsGameWithoutRunningItHere()
    {
        await Open();
        _editor.Live.Follow = true;
        var state = new ProjectState(State, ConfinedFolder.RealPath(Path.Combine(_folder, "games", "Hop")));
        Paint("seen.png", SKColors.Lime);
        File.Copy(Path.Combine(Game, "assets", "images", "seen.png"), state.LastPicture);
        new ActivityLog(state, "agent").Record("play_start", true, "Playing HopScene: tick 0, 1 entities.", []);

        _editor.Live.Tick();
        await Task.Delay(300);

        Assert.Multiple(() =>
        {
            Assert.That(_editor.LevelEditor.SceneCatalog.IsBusy, Is.False);
            Assert.That(_editor.LevelEditor.SceneCatalog.Scenes, Is.Empty, "nothing was compiled or loaded");
            Assert.That(_editor.SelectedTab, Is.EqualTo((int)EditorTab.Level));
            Assert.That(_editor.Live.AgentPicture, Is.Not.Null);
        });
    }
}
