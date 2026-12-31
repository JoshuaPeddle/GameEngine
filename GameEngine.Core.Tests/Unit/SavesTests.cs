namespace GameEngine.Core.Tests.Unit;

public class SavesTests
{
    private string _folder = null!;

    [SetUp]
    public void Make() => _folder = Directory.CreateTempSubdirectory("ge-saves-").FullName;

    [TearDown]
    public void Clean() => Directory.Delete(_folder, recursive: true);

    private Saves InFolder() => new(new FolderSaveStore(Path.Combine(_folder, "game", "saves")));

    private string FileOf(string name) => Path.Combine(_folder, "game", "saves", $"save-{name}.txt");

    private string[] Files() => [.. Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName).Order()!];

    [TestCase(true)]
    [TestCase(false)]
    public void WhatIsWrittenIsReadAgainAndListed(bool folder)
    {
        var saves = folder ? InFolder() : new Saves(new MemorySaveStore());

        Assert.That((saves.Read("progress"), saves.Problem, saves.Names.Count), Is.EqualTo(((string?)null, (string?)null, 0)), "nothing yet is no problem");
        Assert.That(saves.Write("progress", "{\"level\":3,\"name\":\"Zoë\"}"), Is.True);
        Assert.That(saves.Write("progress", "{\"level\":4,\"name\":\"Zoë\"}"), Is.True);
        Assert.That(saves.Write("settings-2", string.Empty), Is.True);
        Assert.That(saves.Read("progress"), Is.EqualTo("{\"level\":4,\"name\":\"Zoë\"}"));
        Assert.That(saves.Read("settings-2"), Is.Empty);
        Assert.That(saves.Names, Is.EqualTo(new[] { "progress", "settings-2" }));
        Assert.That((saves.Delete("progress"), saves.Delete("progress"), saves.Read("progress")), Is.EqualTo((true, true, (string?)null)));
        Assert.That(saves.Failures, Is.Empty);
        if (folder)
            Assert.That(Files(), Is.EqualTo(new[] { "save-settings-2.txt" }), "nothing half written stays");
    }

    [TestCase("")]
    [TestCase("Progress")]
    [TestCase("a b")]
    [TestCase("../progress")]
    [TestCase("a/b")]
    [TestCase("a.b")]
    [TestCase("é")]
    [TestCase("a234567890123456789012345678901234567890123456789012345678901234x")]
    public void ANameThatWouldNotWorkEverywhereIsTheAuthorsMistake(string name)
    {
        var saves = InFolder();

        Assert.Throws<ArgumentException>(() => saves.Write(name, "x"));
        Assert.Throws<ArgumentException>(() => saves.Read(name));
        Assert.Throws<ArgumentException>(() => saves.Delete(name));
        Assert.That(Files(), Is.Empty);
    }

    [Test]
    public void SoIsATextThatNoStoreCouldKeep()
    {
        var saves = InFolder();
        saves.Write("progress", "old");

        Assert.Throws<ArgumentNullException>(() => saves.Write("progress", null!));
        Assert.Throws<ArgumentException>(() => saves.Write("progress", new string('é', Saves.MostBytes / 2 + 1)));
        Assert.Throws<ArgumentException>(() => saves.Write("progress", "a\0b"));
        Assert.That(() => saves.Write("progress", "half a letter: \ud83d"), Throws.InstanceOf<ArgumentException>());
        Assert.That(saves.Read("progress"), Is.EqualTo("old"));
        Assert.That(saves.Write("largest", new string('é', Saves.MostBytes / 2)), Is.True);
    }

    [TestCase("con")]
    [TestCase("nul")]
    [TestCase("com1")]
    public void NamesThatWindowsKeepsForItselfWork(string name)
    {
        var saves = InFolder();

        Assert.That((saves.Write(name, "x"), saves.Read(name)), Is.EqualTo((true, "x")));
    }

    // The dangerous case: a game takes "cannot be read" for a new player and starts over.
    [TestCase(new byte[] { 0x7b, 0xff, 0xfe })]
    [TestCase(new byte[] { 0, 0, 0, 0 })]
    public void ASaveThatCannotBeReadIsKeptWhenTheGameStartsOver(byte[] damaged)
    {
        var saves = InFolder();
        saves.Write("progress", "x");
        File.WriteAllBytes(FileOf("progress"), damaged);

        Assert.That((saves.Read("progress"), saves.Problem != null), Is.EqualTo(((string?)null, true)), "not the same as none");
        Assert.That(File.ReadAllBytes(FileOf("progress")), Is.EqualTo(damaged), "reading changes nothing");
        Assert.That(saves.Write("progress", "a new player"), Is.True);
        saves.Write("progress", "a new player, later");

        Assert.That(saves.Read("progress"), Is.EqualTo("a new player, later"));
        Assert.That(File.ReadAllBytes(FileOf("progress").Replace(".txt", ".unreadable")), Is.EqualTo(damaged));
        Assert.That(saves.Names, Is.EqualTo(new[] { "progress" }));

        File.WriteAllBytes(FileOf("progress"), [.. damaged, 0]);
        saves.Read("progress");
        saves.Write("progress", "and again");
        Assert.That(Files(), Is.EqualTo(new[] { "save-progress.txt", "save-progress.unreadable", "save-progress.unreadable2" }), "the first one is still there");
    }

    [Test]
    public void WhatCannotBeSetAsideIsNotWrittenOver()
    {
        var store = new Stubborn { Damaged = true };
        var saves = new Saves(store);

        saves.Read("progress");
        Assert.That(saves.Write("progress", "a new player"), Is.False);
        Assert.That((saves.Problem!.Contains("no room"), store.Written), Is.EqualTo((true, 0)));

        store.Damaged = false;
        Assert.That(saves.Read("progress"), Is.EqualTo("old"), "it was only for a moment");
        Assert.That(saves.Write("progress", "new"), Is.True);
        Assert.That(store.Written, Is.EqualTo(1), "and nothing had to be set aside");
    }

    // A folder in place of the file cannot be replaced by one, whoever runs this.
    [Test]
    public void AFailedWriteSaysSoAndLeavesNothingBehind()
    {
        var saves = InFolder();
        Directory.CreateDirectory(Path.Combine(FileOf("progress"), "inside"));

        Assert.That(saves.Write("progress", "x"), Is.False);
        Assert.That(saves.Problem, Does.StartWith("The save 'progress' could not be written: "));
        saves.Write("progress", "x");
        Assert.That(saves.Failures, Has.Count.EqualTo(1), "the same thing is said once");
        Assert.That(Files(), Is.Empty);
        Assert.That((saves.Write("other", "x"), saves.Problem), Is.EqualTo((true, (string?)null)));
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "Permissions are different there.")]
    public void AFolderThatMayNotBeLookedIntoIsNotANewPlayer()
    {
        if (OperatingSystem.IsWindows())
            return;
        if (Environment.UserName == "root")
            Assert.Ignore("root may read everything.");

        var saves = InFolder();
        saves.Write("progress", "old");
        var folder = Path.GetDirectoryName(FileOf("progress"))!;
        File.SetUnixFileMode(folder, UnixFileMode.None);
        try
        {
            Assert.That((saves.Read("progress"), saves.Problem != null), Is.EqualTo(((string?)null, true)));
            Assert.That(saves.Write("progress", "a new player"), Is.False);
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.That(saves.Read("progress"), Is.EqualTo("old"));
    }

    [Test]
    public void AGameCanSetAsideWhatItDoesNotUnderstand()
    {
        var saves = InFolder();
        saves.Write("progress", "{\"version\":9}");

        Assert.That((saves.SetAside("progress"), saves.Read("progress"), saves.Problem), Is.EqualTo((true, (string?)null, (string?)null)));
        Assert.That(saves.SetAside("progress"), Is.True, "nothing there is nothing to do");
        Assert.That(File.ReadAllText(FileOf("progress").Replace(".txt", ".unreadable")), Is.EqualTo("{\"version\":9}"));
    }

    [Test]
    public void AToolComesBeforeTheHostAndTheHostBeforeThePlatform()
    {
        var before = Environment.GetEnvironmentVariable(Saves.FolderVariable);
        var own = new FolderSaveStore(Path.Combine(_folder, "host"));
        try
        {
            Environment.SetEnvironmentVariable(Saves.FolderVariable, Path.Combine(_folder, "tool"));
            var tool = Chosen(new HostServices { Saves = own });
            var memory = Chosen(new HostServices { Saves = new MemorySaveStore() });
            Environment.SetEnvironmentVariable(Saves.FolderVariable, null);
            var host = Chosen(new HostServices { Saves = own });
            var named = Chosen(new HostServices { ApplicationId = "com.example.saves" });
            var unnamed = Chosen(new HostServices());

            Assert.Multiple(() =>
            {
                Assert.That((tool.ChosenBy, tool.Place), Is.EqualTo((SavesPlace.Variable, Path.Combine(_folder, "tool"))));
                Assert.That((memory.ChosenBy, memory.Place), Is.EqualTo((SavesPlace.Host, "memory")), "it reaches nobody's files");
                Assert.That((host.ChosenBy, host.Place), Is.EqualTo((SavesPlace.Host, Path.Combine(_folder, "host"))));
                Assert.That((named.ChosenBy, named.Place), Is.EqualTo((SavesPlace.Platform, Saves.UsualFolder("com.example.saves"))));
                Assert.That(unnamed.Place, Is.EqualTo(Saves.UsualFolder("GameEngine.Core")), "the assembly of the scene, or of the engine without one");
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(Saves.FolderVariable, before);
        }
    }

    private static Saves Chosen(HostServices host) => new Engine(null, audioEnabled: false, assetSource: null, host).Saves;

    [TestCase("com.example.game", "com.example.game")]
    [TestCase("My Game/../x", "My_Game_.._x")]
    [TestCase("..", "_")]
    [TestCase("aux.studio.game", "_aux.studio.game")]
    public void AnIdentifierIsOneFolder(string id, string expected)
    {
        var folder = Saves.UsualFolder(id);

        Assert.That(Path.GetFileName(folder), Is.EqualTo("saves"));
        Assert.That(Path.GetFileName(Path.GetDirectoryName(folder)), Is.EqualTo(expected));
        Assert.That(Directory.Exists(folder), Is.False, "asking makes nothing");
    }

    [Test]
    public void ASceneSavesThroughTheEngine()
    {
        var engine = new Engine(null, audioEnabled: false, assetSource: null, new HostServices { Saves = new MemorySaveStore() });
        engine.ChangeScene(new Counts());
        engine.Tick(1.0 / 60);
        engine.NotifyFirstPresent();
        engine.ChangeScene(new Counts());
        engine.Tick(1.0 / 60);

        Assert.That(engine.Fault, Is.Null);
        Assert.That(engine.Saves.Read("starts"), Is.EqualTo("2"), "the next scene finds what the last one saved");
    }

    private sealed class Counts : Scene
    {
        public override void Initialize(EntityManager entities, InputManager input, Core.Systems.AudioSystem? audio, Action<Scene?> resetScene) =>
            Assert.That(Saves.Write("starts", (int.Parse(Saves.Read("starts") ?? "0") + 1).ToString()), Is.True);
    }

    private sealed class Stubborn : ISaveStore
    {
        public bool Damaged { get; set; }
        public int Written { get; private set; }
        public string Place => "nowhere";
        public IReadOnlyList<string> Names => [];
        public string? Read(string name) => Damaged ? throw new IOException("damaged") : "old";
        public void Write(string name, string text) => Written++;
        public void Delete(string name) { }
        public void SetAside(string name) => throw new IOException("no room");
    }
}
