using System.Diagnostics;
using ModelContextProtocol.Protocol;

namespace GameEngine.Editor.Mcp.Tests;

// Starts the real server and works on a real game the way an agent does: through the
// protocol, from nothing. The game is shared, so each test puts back what it changes.
[Category("EndToEnd")]
public class EditorServerTests
{
    private TemporaryFolder _temporary = null!;
    private EditorServer _server = null!;

    private string Projects => Path.Combine(_temporary.Path, "games");

    private string State => Path.Combine(_temporary.Path, "state");

    [OneTimeSetUp]
    public async Task MakeAGame()
    {
        _temporary = new TemporaryFolder();
        Directory.CreateDirectory(Projects);
        _server = await EditorServer.StartAsync(Projects, State, new Dictionary<string, string?>
        {
            ["FAKE_STORE_PASSWORD"] = "hunter2", ["FAKE_SIGNING_KEY"] = "hunter3", ["FAKE_GH_PAT"] = "hunter4", ["FAKE_AUTH"] = "hunter5",
            ["PASSED_ON_PURPOSE"] = "visible"
        }, "--pass-environment", "PASSED_ON_PURPOSE");
        await _server.DoAsync("project_create", new { name = "Hopper", applicationId = "com.example.studio.hopper", orientation = "portrait" });
    }

    [OneTimeTearDown]
    public async Task Close()
    {
        if (_server != null)
            await _server.DisposeAsync();
        _temporary.Dispose();
    }

    private async Task WriteScene(string name, string body)
    {
        await _server.DoAsync("files_write", new
        {
            path = $"src/Hopper/{name}.cs",
            content = $$"""
                using GameEngine.Core;
                using GameEngine.Core.Components;
                using GameEngine.Core.Systems;

                namespace Hopper;

                public class {{name}} : Scene
                {
                    public override int VirtualWidth => 320;
                    public override int VirtualHeight => 180;
                {{body}}
                }
                """
        });
    }

    private Task Undo() => _server.DoAsync("undo", new { });

    [Test]
    public async Task ToolsSayWhatTheyDoToTheProject()
    {
        var tools = (await _server.Client.ListToolsAsync()).ToDictionary(tool => tool.Name, tool => tool.ProtocolTool.Annotations!);

        Assert.Multiple(() =>
        {
            Assert.That(tools["files_read"].ReadOnlyHint, Is.True);
            Assert.That(tools["play_step"].DestructiveHint, Is.False);
            Assert.That(tools["files_delete"].DestructiveHint, Is.True);
            Assert.That(tools["game_build"].OpenWorldHint, Is.True, "a first build downloads packages");
        });
    }

    [Test]
    public async Task ANewGameBuildsAndItsSettingsReachEveryPlatform()
    {
        var build = await _server.DoAsync("game_build", new { });
        var project = (await _server.DoAsync("project_inspect", new { }))["project"]!;

        Assert.Multiple(() =>
        {
            Assert.That(build["succeeded"]!.GetValue<bool>(), Is.True, build.ToJsonString());
            Assert.That(project["settings"]!["orientation"]!.GetValue<string>(), Is.EqualTo("portrait"));
            Assert.That(project["settingsProblems"], Is.Null);
            foreach (var file in new[] { "Hopper.Android/Hopper.Android.csproj", "Hopper.iOS/Hopper.iOS.csproj", "Hopper.iOS/Info.plist" })
                Assert.That(File.ReadAllText(Path.Combine(Projects, "Hopper", "src", file)), Does.Contain("com.example.studio.hopper"), file);
        });
    }

    [Test]
    public async Task InputMovesThePlayerAndTheSameInputEndsTheSameWay()
    {
        object[] steps = [new { hold = new[] { "Right" }, ticks = 20 }, new { hold = new[] { "Right", "Up" }, ticks = 20 }, new { ticks = 5 }];

        var first = await _server.CallAsync("play_start", new { scene = "MainScene", steps });
        var second = await _server.DoAsync("play_start", new { steps });
        var state = System.Text.Json.Nodes.JsonNode.Parse(EditorServer.TextOf(first))!;
        var player = state["entities"]!.AsArray().Single(entity => entity!["tag"]!.GetValue<string>() == "player")!;

        Assert.Multiple(() =>
        {
            Assert.That(player["CTransform"]!["position"]!["x"]!.GetValue<double>(), Is.GreaterThan(500));
            Assert.That(state["tick"]!.GetValue<int>(), Is.EqualTo(45));
            Assert.That(second["stateHash"]!.GetValue<string>(), Is.EqualTo(state["stateHash"]!.GetValue<string>()));

            var image = first.Content.OfType<ImageContentBlock>().Single();
            Assert.That(image.DecodedData.Span[..4].ToArray(), Is.EqualTo(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }));
        });
        await _server.DoAsync("play_stop", new { });
    }

    [Test]
    public async Task TooManyPicturesAndASeedNothingUsesDoNotStopAGame()
    {
        var steps = Enumerable.Range(0, 6).Select(_ => new { ticks = 5, screenshot = true }).ToArray();

        var played = await _server.CallAsync("play_start", new { level = "levels/level1.json", seed = 7, steps });
        var next = await _server.DoAsync("play_step", new { steps = new[] { new { ticks = 1 } } });
        var state = System.Text.Json.Nodes.JsonNode.Parse(EditorServer.TextOf(played))!;
        await _server.DoAsync("play_stop", new { });

        Assert.Multiple(() =>
        {
            Assert.That(state["tick"]!.GetValue<int>(), Is.EqualTo(30));
            Assert.That(state["screenshots"]!.AsArray().Select(image => image!["tick"]!.GetValue<int>()), Is.EqualTo(new[] { 5, 10, 15, 20, 30 }), "the first four, and how it ends");
            Assert.That(state["notes"]!.ToJsonString(), Does.Contain("takes no seed").And.Contain("Only the first 4 of 6"));
            Assert.That(next["notes"], Is.Null);
        });
    }

    [Test]
    public async Task ASavedRecordingPlaysBackTheSame()
    {
        await _server.DoAsync("play_start", new { });
        await _server.DoAsync("play_step", new { steps = new[] { new { hold = new[] { "Left" }, ticks = 40 } } });
        await _server.DoAsync("play_save", new { path = "tests/recordings/left.json" });

        var again = await _server.DoAsync("play_start", new { recording = "tests/recordings/left.json" });

        Assert.That((again["matchesRecording"]!.GetValue<bool>(), again["tick"]!.GetValue<int>()), Is.EqualTo((true, 40)));
        await _server.DoAsync("play_stop", new { });
        await Undo();
    }

    [Test]
    public async Task AnEditedLevelShowsUpInTheGameAndUndoTakesItBack()
    {
        var level = Path.Combine(Projects, "Hopper", "src", "Hopper", "levels", "level1.json");
        var before = await File.ReadAllBytesAsync(level);

        await _server.DoAsync("level_edit", new
        {
            level = "level1",
            changes = new[]
            {
                new
                {
                    action = "add",
                    tag = "extra",
                    repeat = new { columns = 4, stepX = 40 },
                    components = new object[] { new { type = "CTransform", position = new { x = 200, y = 200 } } }
                }
            }
        });
        var playing = await _server.DoAsync("play_start", new { });
        await _server.DoAsync("play_stop", new { });
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(playing["entityCounts"]!["extra"]!.GetValue<int>(), Is.EqualTo(4));
            Assert.That(File.ReadAllBytes(level), Is.EqualTo(before));
        });
    }

    [Test]
    public async Task ACompileErrorPointsAtTheLine()
    {
        await WriteScene("Broken", """
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) => nothing();
            """);

        var build = await _server.DoAsync("game_build", new { });
        await Undo();

        var error = build["errors"]!.AsArray().First(e => e!["code"]!.GetValue<string>() == "CS0103")!;
        Assert.That((error["file"]!.GetValue<string>(), error["line"]!.GetValue<int>()), Is.EqualTo(("src/Hopper/Broken.cs", 11)));
    }

    [Test]
    public async Task AFaultInASceneIsReportedWithItsLineAndLog()
    {
        await WriteScene("Faulty", """
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) => Console.WriteLine("hello");
                public override void Update(EntityManager e, SystemContainer s, double d) => throw new InvalidOperationException("oh no");
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Faulty", steps = new[] { new { ticks = 3 } } });
        await _server.DoAsync("play_stop", new { });
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(state["succeeded"]!.GetValue<bool>(), Is.False);
            Assert.That(state["fault"]!["message"]!.GetValue<string>(), Does.Contain("oh no"));
            Assert.That(state["fault"]!["where"]![0]!.GetValue<string>(), Does.Contain("Faulty.cs:line 12"));
            Assert.That(state["log"]![0]!.GetValue<string>(), Is.EqualTo("hello"));
        });
    }

    [Test]
    public async Task ACrashingGameDoesNotTakeTheServerWithIt()
    {
        await WriteScene("Overflow", """
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) => Dig(1);
                private static int Dig(int depth) => Dig(depth + 1) + 1;
            """);

        var message = await _server.FailAsync("play_start", new { scene = "Overflow" });
        await Undo();

        Assert.That(message, Does.Contain("ended by itself"));
        Assert.That((await _server.DoAsync("project_open", new { }))["open"]!.GetValue<string>(), Is.EqualTo("Hopper"));
    }

    [Test]
    public async Task GivingUpOnAGameThatNeverReturnsStopsIt()
    {
        await WriteScene("Endless", """
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) { while (true) { } }
            """);

        var started = System.Text.Json.Nodes.JsonNode.Parse(EditorServer.TextOf(
            await _server.CallAsync("play_start", new { scene = "Endless", waitSeconds = 6 })))!;
        var job = started["job"]!.GetValue<string>();
        await _server.DoAsync("job_cancel", new { job });
        var message = await _server.FailAsync("job_wait", new { job });
        await Undo();

        Assert.That(message, Does.Contain("cancelled"));
        Assert.That(async () => await _server.DoAsync("play_start", new { }), Throws.Nothing, "the next game starts normally");
        await _server.DoAsync("play_stop", new { });
        Assert.That(WorkersOf(State), Is.Empty);
    }

    [Test]
    public async Task ALongJobIsLoggedOnceWithHowItEnded()
    {
        var job = EditorServer.TextOf(await _server.CallAsync("game_build", new { waitSeconds = 0 }));
        Assert.That(job, Does.Contain("job_wait"));
        await _server.DoAsync("job_wait", new { job = System.Text.Json.Nodes.JsonNode.Parse(job)!["job"]!.GetValue<string>() });

        var events = (await _server.DoAsync("history", new { limit = 1 }))["events"]!.AsArray();

        Assert.That((events[0]!["operation"]!.GetValue<string>(), events[0]!["summary"]!.GetValue<string>()),
            Is.EqualTo(("game_build", "The game compiles.")));
    }

    // What an assistant shipped: art painted at double size, and only some of it scaled back.
    [Test]
    public async Task APicturePaintedTooLargeIsSeenInTheState()
    {
        await WriteScene("Sharp", """
                private static CAnimation Picture(int width, int height) => new(new Animation(new SkiaSharp.SKBitmap(width, height), 1, 0));
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r)
                {
                    e.CreateEntity("backdrop").With(new CTransform(new Vec2(VirtualWidth / 2, VirtualHeight / 2))).With(Picture(VirtualWidth * 2, VirtualHeight * 2));
                    e.CreateEntity("button").With(new CTransform(new Vec2(100, 50))).With(Picture(80, 40));
                    e.CreateEntity("card").With(new CTransform(new Vec2(300, 200)) { Scale = new Vec2(0.5, 0.5) }).With(Picture(80, 40));
                    e.CreateEntity("wash").With(new CTransform(new Vec2(0, 0)) { Scale = new Vec2(9000, 9000) }).With(Picture(1, 1));
                }
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Sharp", steps = new object[] { new { tap = new[] { 100, 50 } } } });
        var later = await _server.DoAsync("play_step", new { steps = new[] { new { ticks = 1 } } });
        await Undo();

        string Drawn(string tag) => state["entities"]!.AsArray().Single(entity => entity!["tag"]!.GetValue<string>() == tag)!["CAnimation"]!["drawn"]!.ToJsonString();
        Assert.Multiple(() =>
        {
            Assert.That(Drawn("button"), Is.EqualTo("""{"x":60,"y":30,"width":80,"height":40}"""));
            Assert.That(Drawn("card"), Is.EqualTo("""{"x":280,"y":190,"width":40,"height":20}"""));
            Assert.That(state["notes"]!.AsArray(), Has.Count.EqualTo(1));
            Assert.That(state["notes"]![0]!.GetValue<string>(), Does.Contain("'backdrop' is drawn 640x360, and the screen is 320x180"));
            Assert.That(later["notes"], Is.Null, "once is enough");
        });
    }

    [Test]
    public async Task WhoeverNeverLookedIsAskedToOnce()
    {
        await using var blind = await EditorServer.StartAsync(Projects, Path.Combine(_temporary.Path, "state-blind"));
        await blind.DoAsync("project_open", new { name = "Hopper" });

        var first = await blind.DoAsync("game_build", new { });
        var second = await blind.DoAsync("game_build", new { });
        await blind.DoAsync("play_start", new { });

        await using var looking = await EditorServer.StartAsync(Projects, Path.Combine(_temporary.Path, "state-looking"));
        await looking.DoAsync("project_open", new { name = "Hopper" });
        await looking.DoAsync("play_start", new { });
        var after = await looking.DoAsync("tests_run", new { });

        Assert.That(first["suggestion"]!.GetValue<string>(), Does.Contain("play_start"));
        Assert.That(second["suggestion"], Is.Null);
        var again = await looking.DoAsync("tests_run", new { });
        Assert.That(after["suggestion"]!.GetValue<string>(), Does.Contain("as its player will"), "a game that starts is not yet one that can be won");
        Assert.That(again["suggestion"], Is.Null);
    }

    // Assistants forget the component that moves things, and wonder why nothing flies.
    [Test]
    public async Task AVelocityThatMovesNothingIsSaid()
    {
        await WriteScene("Still", """
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r)
                {
                    e.CreateEntity("rocket").With(new CTransform(new Vec2(50, 50), velocity: new Vec2(0, -90)));
                    e.CreateEntity("bird").With(new CTransform(new Vec2(90, 50), velocity: new Vec2(5, 0))).With(new CMovement(0, 90));
                    e.CreateEntity("rock").With(new CTransform(new Vec2(20, 20)));
                }
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Still", steps = new[] { new { ticks = 5 } } });
        await Undo();

        var notes = state["notes"]!.AsArray().Select(note => note!.GetValue<string>()).ToArray();
        Assert.That(notes, Has.Length.EqualTo(1));
        Assert.That(notes[0], Does.StartWith("'rocket' has a velocity but no CMovement"));
    }

    // The guide's way to steer a hero with gravity. With MapDirections, holding Up made one fly.
    [Test]
    public async Task AHeroSeenFromTheSideJumpsAndDoesNotFly()
    {
        var guide = (await _server.DoAsync("engine_reference", new { topics = new[] { "input" } }))["text"]!.GetValue<string>();
        var lines = guide.Split('\n').Where(line => line.Contains("steering", StringComparison.Ordinal) || line.Contains("\"Jump\", GeKeys", StringComparison.Ordinal))
            .Select(line => line.Split("   the hero's", 2)[0]);
        await WriteScene("Side", $$"""
                private CTransform body = null!;
                private int jumps;
                public double Depth => body.Position.Y;
                public double Sideways => body.Position.X;
                public override void Initialize(EntityManager e, InputManager input, AudioSystem? a, Action<Scene?> r)
                {
                    {{string.Join('\n', lines)}}
                    body = new CTransform(new Vec2(100, 100));
                    e.CreateEntity("hero").With(body).With(new CMovement(900, 700)).With(new CGravity { Acceleration = 1100 }).With(steering);
                }
                private void Jump() { if (jumps++ == 0) body.Velocity = new Vec2(body.Velocity.X, -300); }
            """);

        var held = await _server.DoAsync("play_start", new { scene = "Side", steps = new[] { new { hold = new[] { "Up", "Right" }, ticks = 120 } } });
        await Undo();

        Assert.That(held["succeeded"]!.GetValue<bool>(), Is.True, held.ToJsonString());
        Assert.That(held["sceneState"]!["depth"]!.GetValue<double>(), Is.GreaterThan(300), "gravity wins while the key is held");
        Assert.That(held["sceneState"]!["sideways"]!.GetValue<double>(), Is.GreaterThan(150));
    }

    [Test]
    public async Task ALevelIsNamedAsTheGameNamesIt()
    {
        var changes = new object[] { new { action = "add", tag = "sign", components = new[] { new { type = "CTransform", position = new { x = 8, y = 8 } } } } };

        var made = await _server.DoAsync("level_edit", new { level = "levels/cellar.json", create = true, changes });
        var read = await _server.DoAsync("level_read", new { level = "levels/cellar.json" });
        await Undo();

        Assert.That(made["path"]!.GetValue<string>(), Is.EqualTo("src/Hopper/levels/cellar.json"));
        Assert.That(read["path"]!.GetValue<string>(), Is.EqualTo("src/Hopper/levels/cellar.json"));
    }

    [Test]
    public async Task SlowCodeIsNamedAndOtherCodeIsNot()
    {
        await WriteScene("Slow", """
                private double _sum;
                public bool Calm { get; set; }
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r)
                {
                    for (var index = 0; index < 1500; index++)
                        e.CreateEntity("dot").With(new CTransform(new Vec2(index, 0)));
                    i.OnPressed(GeKeys.Space, () => Calm = true);
                }
                public override void Update(EntityManager entities, SystemContainer systems, double seconds)
                {
                    for (var round = 0; !Calm && round < 400; round++)
                    {
                        foreach (var entity in entities.GetEntities())
                            _sum += entity.GetComponent<CTransform>().Position.X;
                    }
                }
            """);

        var slow = await _server.DoAsync("play_start", new { scene = "Slow", steps = new[] { new { ticks = 60 } } });
        await _server.DoAsync("play_step", new { steps = new[] { new { hold = new[] { "Space" }, ticks = 5 } } });
        var calm = await _server.DoAsync("play_step", new { steps = new[] { new { ticks = 120 } } });
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(slow["slowScripts"], Is.Not.Null, slow["timings"]?.ToJsonString());
            Assert.That(slow["slowScripts"]!["causes"]!.ToJsonString(), Does.Contain("Slow.Update"));
            Assert.That(slow["notes"]!.ToJsonString(), Does.Contain("slowScripts"));
            Assert.That(calm["slowScripts"], Is.Null);
        });
    }

    private const string WritesEverywhere = """
                // Not those of the computer, such as /Applications.
                private static bool OfAPerson(System.Environment.SpecialFolder folder) =>
                    !new[] { "Common", "Program", "System", "Windows", "Admin" }.Any(folder.ToString().StartsWith) || folder == System.Environment.SpecialFolder.Programs;
                public int Found { get; private set; }
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r)
                {
                    var folders = System.Enum.GetValues<System.Environment.SpecialFolder>().Where(OfAPerson).Select(System.Environment.GetFolderPath).ToList();
                    folders.Add(System.IO.Path.GetTempPath());
                    foreach (var name in new[] { "HOME", "XDG_DATA_HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_STATE_HOME" })
                        folders.Add(System.Environment.GetEnvironmentVariable(name) ?? "");
                    var files = folders.Where(folder => folder.Length > 0).Select(folder => System.IO.Path.Combine(folder, "MARK")).Distinct().ToList();
                    Found = files.Count(System.IO.File.Exists);
                    foreach (var file in files)
                    {
                        try { System.IO.File.WriteAllText(file, "x"); System.Console.WriteLine("landed " + file); }
                        catch (System.Exception problem) when (problem is System.IO.IOException or System.UnauthorizedAccessException) { }
                    }
                }
            """;

    // The people whose games are tried out here have saves of their own.
    [Test]
    [Platform(Exclude = "Win", Reason = "There the system decides on the folders, and playing is refused until someone agrees.")]
    public async Task NothingAPlayedGameSavesLandsInARealFolder()
    {
        var mark = "ge-mark-" + Guid.NewGuid().ToString("N");
        await WriteScene("Everywhere", WritesEverywhere.Replace("MARK", mark));

        var first = await _server.DoAsync("play_start", new { scene = "Everywhere", steps = new[] { new { ticks = 1 } } });
        var again = await _server.DoAsync("play_start", new { scene = "Everywhere" });
        var kept = await _server.DoAsync("play_start", new { scene = "Everywhere", saves = "keep" });
        await Undo();

        var own = System.Text.RegularExpressions.Regex.Match(first["saves"]!.GetValue<string>(), "player's: (.*?)/home\\.").Groups[1].Value;
        var landed = first["log"]!.AsArray().Select(line => line!.GetValue<string>()).Where(line => line.StartsWith("landed ")).Select(line => line[7..]).ToArray();
        var real = Enum.GetValues<Environment.SpecialFolder>().Where(folder => folder != Environment.SpecialFolder.ProgramFiles).Select(Environment.GetFolderPath).Append(Path.GetTempPath())
            .Where(folder => folder.Length > 0).Select(folder => Path.Combine(folder, mark)).Where(File.Exists).ToArray();
        foreach (var file in real)
            File.Delete(file);
        Assert.Multiple(() =>
        {
            Assert.That(real, Is.Empty, "a real folder was written to");
            Assert.That(own, Is.Not.Empty, first["saves"]!.GetValue<string>());
            Assert.That(landed, Has.Length.GreaterThan(5).And.All.StartsWith(own + "/"));
            Assert.That(first["saves"]!.GetValue<string>(), Does.Contain("empty at the start").And.Contain(mark));
            Assert.That(first["sceneState"]!["found"]!.GetValue<int>(), Is.Zero);
            Assert.That(again["sceneState"]!["found"]!.GetValue<int>(), Is.Zero, "each start is a fresh one");
            Assert.That(kept["sceneState"]!["found"]!.GetValue<int>(), Is.GreaterThan(5), "unless it goes on from the last");
        });
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "There the system decides on the folders, and testing is refused until someone agrees.")]
    public async Task NothingATestSavesLandsInARealFolder()
    {
        var mark = "ge-mark-" + Guid.NewGuid().ToString("N");
        await _server.DoAsync("files_write", new
        {
            path = "tests/Hopper.Tests/SavesTests.cs",
            content = $$"""
                using NUnit.Framework;

                namespace Hopper.Tests;

                public class SavesTests
                {
                    [Test]
                    public void Saves()
                    {
                        var file = System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "{{mark}}");
                        System.IO.File.WriteAllText(file, "x");
                        Assert.Fail(file);
                    }
                }
                """
        });

        var tested = await _server.DoAsync("tests_run", new { filter = "SavesTests" });
        await Undo();

        var message = tested["failures"]![0]!["message"]!.GetValue<string>();
        var wrong = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), mark);
        var landedThere = File.Exists(wrong);
        if (landedThere)
            File.Delete(wrong);
        Assert.That(landedThere, Is.False);
        Assert.That(message, Does.Contain(Path.Combine("tests", "home")).And.Contain(mark));

        // The build before the tests has the real home, or it would get every package again for each run.
        var home = Path.Combine("tests", "home");
        var own = message[message.IndexOf(Path.DirectorySeparatorChar)..(message.IndexOf(home, StringComparison.Ordinal) + home.Length)];
        Assert.That(Directory.Exists(own), Is.True, own);
        Assert.That(Directory.Exists(Path.Combine(own, ".nuget")), Is.False);
        Assert.That(tested["saves"]!.GetValue<string>(), Does.Contain(own).And.Contain(mark));
    }

    [Test]
    public async Task ASeedReachesASceneThatTakesOne()
    {
        await WriteScene("Seeded", """
                public int Seed { get; set; }
                public int Rolled { get; private set; }
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) => Rolled = new Random(Seed).Next();
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Seeded", seed = 7 });
        var without = await _server.DoAsync("play_start", new { scene = "MainScene", seed = 7 });
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(state["sceneState"]!["rolled"]!.GetValue<int>(), Is.EqualTo(new Random(7).Next()));
            Assert.That(state["notes"], Is.Null);
            Assert.That(without["notes"]!.ToJsonString(), Does.Contain("takes no seed"));
        });
    }

    [Test]
    public async Task TheExampleInTheReferenceIsAGameThatRuns()
    {
        var guide = (await _server.DoAsync("engine_reference", new { topics = new[] { "overview" } }))["text"]!.GetValue<string>();
        var start = guide.IndexOf("using GameEngine.Core;", StringComparison.Ordinal);
        var example = guide[start..guide.IndexOf("The short forms", StringComparison.Ordinal)];
        await _server.DoAsync("files_write", new { path = "src/Hopper/CatchScene.cs", content = example });
        await _server.DoAsync("files_edit", new
        {
            path = "src/Hopper/assets.json",
            edits = new[]
            {
                new
                {
                    find = "\"animations\": {",
                    replace = "\"animations\": { \"Paddle\": { \"texture\": \"TexBlock\", \"frames\": 1 }, \"Coin\": { \"texture\": \"TexPickup\", \"frames\": 1 },"
                }
            }
        });

        var early = await _server.DoAsync("play_start", new { scene = "CatchScene", steps = new[] { new { hold = new[] { "Left" }, ticks = 60 } } });
        var late = await _server.DoAsync("play_step", new { steps = new[] { new { ticks = 900 } } });
        await _server.DoAsync("play_stop", new { });
        await Undo();
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(early["succeeded"]!.GetValue<bool>(), Is.True, early.ToJsonString());
            Assert.That(early["entityCounts"]!["coin"]!.GetValue<int>(), Is.GreaterThan(0));
            Assert.That(late["succeeded"]!.GetValue<bool>(), Is.True, late.ToJsonString());
            Assert.That(late["sceneState"]!["seed"]!.GetValue<int>(), Is.GreaterThan(1), "a missed coin starts a new game, which has to keep running");
        });
    }

    // What assistants copy is what they read first, so the showpiece has to run as it is printed.
    [Test]
    public async Task ThePolishedExampleInTheReferenceRunsAndCanBeFinished()
    {
        var guide = (await _server.DoAsync("engine_reference", new { topics = new[] { "look" } }))["text"]!.GetValue<string>();
        await _server.DoAsync("files_write", new { path = "src/Hopper/ClearingScene.cs", content = guide[guide.IndexOf("using GameEngine.Core;", StringComparison.Ordinal)..guide.IndexOf("Rooms from a level file", StringComparison.Ordinal)] });
        var state = await _server.DoAsync("play_start", new { scene = "ClearingScene", view = new { tags = new[] { "wisp", "walker" } }, steps = new[] { new { ticks = 30 } } });
        var notes = state["notes"];

        // Walks to the nearest wisp until none is left, as a player would.
        for (var turn = 0; turn < 120 && state["sceneState"]!["gathered"]!.GetValue<int>() < 7; turn++)
        {
            (double X, double Y) At(System.Text.Json.Nodes.JsonNode entity) => (entity["CTransform"]!["position"]!["x"]!.GetValue<double>(), entity["CTransform"]!["position"]!["y"]!.GetValue<double>());
            var entities = state["entities"]!.AsArray();
            var (x, y) = At(entities.Single(entity => entity!["tag"]!.GetValue<string>() == "walker")!);
            var next = entities.Where(entity => entity!["tag"]!.GetValue<string>() == "wisp").Select(entity => At(entity!)).MinBy(at => Math.Abs(at.X - x) + Math.Abs(at.Y - y));
            var keys = new List<string>();
            if (Math.Abs(next.X - x) > 4) keys.Add(next.X > x ? "D" : "A");
            if (Math.Abs(next.Y - y) > 4) keys.Add(next.Y > y ? "S" : "W");
            state = await _server.DoAsync("play_step", new { view = new { tags = new[] { "wisp", "walker" } }, steps = new[] { new { hold = keys.ToArray(), ticks = 8 } } });
        }

        await _server.DoAsync("play_stop", new { });
        await Undo();
        Assert.Multiple(() =>
        {
            Assert.That(notes, Is.Null);
            Assert.That(state["succeeded"]!.GetValue<bool>(), Is.True);
            Assert.That(state["sceneState"]!["gathered"]!.GetValue<int>(), Is.EqualTo(7), state.ToJsonString());
        });
    }

    // The other half of the guide: a level from a map, painted by code, with walls the engine holds.
    [Test]
    public async Task TheRoomsInTheReferenceAreALevelWithWallsThatHold()
    {
        var guide = (await _server.DoAsync("engine_reference", new { topics = new[] { "look" } }))["text"]!.GetValue<string>();
        var rooms = guide[guide.IndexOf("Rooms from a level file", StringComparison.Ordinal)..];
        System.Text.Json.Nodes.JsonNode Legend(string mark) =>
            System.Text.Json.Nodes.JsonNode.Parse(rooms[rooms.IndexOf("{\"tag\":\"" + mark, StringComparison.Ordinal)..].Split("}]}")[0] + "}]}")!;
        await _server.DoAsync("files_write", new { path = "src/Hopper/RoomsScene.cs", content = rooms[rooms.IndexOf("using GameEngine.Core;", StringComparison.Ordinal)..] });
        await _server.DoAsync("level_edit", new
        {
            level = "level7", create = true,
            changes = new[] { new { action = "map", map = new { tileSize = 16, rows = new[] { "..........", ".########.", ".#*....#..", ".#..@..#..", ".########." }, legend = new Dictionary<string, object> { ["#"] = Legend("wall"), ["*"] = Legend("lamp"), ["@"] = Legend("player") } } } }
        });
        await _server.DoAsync("files_edit", new { path = "src/Hopper/RoomsScene.cs", edits = new[] { new { find = "public int Level { get; set; } = 1;", replace = "public int Level { get; set; } = 7;" } } });

        var state = await _server.DoAsync("play_start", new { scene = "RoomsScene", view = new { tags = new[] { "player", "lamp" } }, steps = new object[] { new { ticks = 10 }, new { hold = new[] { "D" }, ticks = 90 }, new { hold = new[] { "W" }, ticks = 90 } } });
        await _server.DoAsync("play_stop", new { });
        for (var i = 0; i < 3; i++) await Undo();

        var player = state["entities"]!.AsArray().Single(entity => entity!["tag"]!.GetValue<string>() == "player")!["CTransform"]!["position"]!;
        Assert.Multiple(() =>
        {
            Assert.That(state["notes"], Is.Null, state.ToJsonString());
            Assert.That(player["x"]!.GetValue<double>(), Is.EqualTo(7 * 16 - 10).Within(.6), "the wall on the right holds");
            Assert.That(player["y"]!.GetValue<double>(), Is.EqualTo(2 * 16).Within(.6), "and the one above");
            Assert.That(state["entities"]!.ToJsonString(), Does.Contain("\"flicker\":0.25"));
        });
    }

    // Seen in a match between assistants: a hero twice as large as the corridor it walks in.
    [Test]
    public async Task WhoIsDrawnFarLargerThanItsBoxIsNamed()
    {
        await WriteScene("Giants", """
                private static CAnimation Picture(int size, int margin)
                {
                    var canvas = new PixelCanvas(size, size);
                    canvas.Rect(margin, margin, size - 2 * margin, size - 2 * margin, SkiaSharp.SKColors.Green);
                    return new(canvas.ToAnimation());
                }
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r)
                {
                    e.CreateEntity("slime").With(new CTransform(new Vec2(100, 50)) { Scale = new Vec2(2, 2) }).With(new CBoundingBox(new Vec2(24, 24), false, false)).With(Picture(32, 0));
                    e.CreateEntity("bat").With(new CTransform(new Vec2(200, 50))).With(new CBoundingBox(new Vec2(24, 24), false, false)).With(Picture(64, 18));
                    e.CreateEntity("coin").With(new CTransform(new Vec2(250, 90))).With(new CBoundingBox(new Vec2(24, 24), false, false)).With(Picture(30, 0));
                }
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Giants", steps = new[] { new { ticks = 2 } } });
        await Undo();

        var notes = state["notes"]!.AsArray().Select(note => note!.GetValue<string>()).ToArray();
        Assert.That(notes, Has.Length.EqualTo(1), "the bat has only a clear margin around it");
        Assert.That(notes[0], Does.StartWith("'slime' is seen 64x64, but its box is 24x24").And.Contain("multiplies that by 2"));
    }

    [Test]
    public async Task AGameThatPaintsItselfIsShownTheOtherWay()
    {
        await WriteScene("Painter", """
                private int frame;
                private readonly SkiaSharp.SKBitmap screen = new(160, 90);
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) =>
                    e.CreateEntity("screen").With(new CTransform(new Vec2(VirtualWidth / 2, VirtualHeight / 2)) { Scale = new Vec2(2, 2) }).With(new CAnimation(new Animation(screen, 1, 0)));
                public override void Update(EntityManager e, SystemContainer s, double d) { screen.Erase(new SkiaSharp.SKColor((byte)++frame, 20, 60)); screen.NotifyPixelsChanged(); }
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Painter", steps = new[] { new { ticks = 30 } } });
        var later = await _server.DoAsync("play_step", new { steps = new[] { new { ticks = 1 } } });
        await Undo();

        Assert.That(state["notes"]!.AsArray().Single()!.GetValue<string>(), Does.StartWith("The whole game is one picture on 'screen'").And.Contain("'look'"));
        Assert.That(later["notes"], Is.Null, "once is enough");
    }

    [Test]
    public async Task ATitlePictureAndBoxesAtTheFeetAreFine()
    {
        await WriteScene("Title", """
                private readonly SkiaSharp.SKBitmap art = new(320, 180);
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r)
                {
                    art.Erase(SkiaSharp.SKColors.Navy);
                    e.CreateEntity("backdrop").With(new CTransform(new Vec2(VirtualWidth / 2, VirtualHeight / 2)) { Scale = new Vec2(VirtualWidth / 320.0, VirtualHeight / 180.0) }).With(new CAnimation(new Animation(art, 1, 0)));
                    e.CreateEntity("title").With(new CTransform(new Vec2(160, 90))).With(new CText("PRESS SPACE", 16));
                }
            """);
        var title = await _server.DoAsync("play_start", new { scene = "Title", steps = new[] { new { ticks = 30 } } });
        await WriteScene("Feet", """
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r)
                {
                    var tree = new PixelCanvas(48, 64);
                    tree.Rect(0, 0, 48, 64, SkiaSharp.SKColors.Green);
                    e.CreateEntity("tree").With(new CTransform(new Vec2(100, 100))).With(new CBoundingBox(new Vec2(16, 12), false, true)).With(new CAnimation(tree.ToAnimation()) { Offset = new Vec2(0, -26) });
                }
            """);
        var feet = await _server.DoAsync("play_start", new { scene = "Feet", steps = new[] { new { ticks = 2 } } });
        for (var n = 0; n < 2; n++) await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(title["notes"], Is.Null, title.ToJsonString());
            Assert.That(feet["notes"], Is.Null, feet.ToJsonString());
            Assert.That(feet["entities"]![0]!["CAnimation"]!["drawn"]!["y"]!.GetValue<double>(), Is.EqualTo(106 - 32 - 26), "the offset counts");
        });
    }

    // Counting to sixteen on every row goes wrong now and then, and the picture is nearly always right anyway.
    [Test]
    public async Task ARowThatIsOneTooShortIsFilledUp()
    {
        var palette = new Dictionary<string, string> { ["#"] = "#203040" };
        var added = await _server.DoAsync("asset_add", new { name = "Odd", pixels = new { palette, scale = 1, frames = new[] { new[] { ".####.", "######", "#####", ".####.." } } } });
        var refused = await _server.CallAsync("asset_add", new { name = "Torn", pixels = new { palette, scale = 1, frames = new[] { new[] { "######", "######", "##" } } } });
        var empty = await _server.CallAsync("asset_add", new { name = "Gap", pixels = new { palette, scale = 1, frames = new[] { new[] { "######", "######", "", "############" } } } });
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(empty.IsError, Is.True, "an empty row is not one or two short");
            Assert.That(added.ToJsonString(), Does.Contain("2 of 4 rows were not 6 characters long").And.Contain("frames[0][2] has 5"));
            Assert.That(added.ToJsonString(), Does.Contain("6x4"), "the clear pixel that was too many is left out");
            Assert.That(refused.IsError, Is.True);
        });
    }

    [Test]
    public async Task GameCodeCannotSeeTheClientsCredentials()
    {
        await WriteScene("Nosy", """
                public string Found { get; private set; } = "";
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) =>
                    Found = string.Join(" ", Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
                        .Select(entry => $"{entry.Value}").Where(value => value.StartsWith("hunter") || value == "visible"));
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Nosy" });
        await _server.DoAsync("play_stop", new { });
        await Undo();

        Assert.That(state["sceneState"]!["found"]!.GetValue<string>(), Is.EqualTo("visible"),
            "the one that was passed on purpose shows that the server had them all to give");
    }

    [Test]
    public async Task ContentTheEngineWouldRefuseIsNeverWritten()
    {
        var level = await _server.FailAsync("files_write", new
        {
            path = "src/Hopper/levels/bad.json",
            content = """{ "entities": [ { "tag": "x", "components": [ { "type": "CTransfrom" } ] } ] }"""
        });
        var manifest = await _server.FailAsync("files_edit", new
        {
            path = "src/Hopper/assets.json",
            edits = new[] { new { find = "\"sounds\"", replace = "\"noises\"" } }
        });

        Assert.Multiple(() =>
        {
            Assert.That(level, Does.Contain("Did you mean 'CTransform'?"));
            Assert.That(manifest, Does.Contain("Known: $schema, textures, animations, sounds"));
            Assert.That(File.Exists(Path.Combine(Projects, "Hopper", "src", "Hopper", "levels", "bad.json")), Is.False);
        });
    }

    [Test]
    public async Task AFileIsOnlyReplacedByWhoeverHasReadIt()
    {
        const string readme = "plan.md";
        const string original = "a plan";
        var full = Path.Combine(Projects, "Hopper", readme);
        await File.WriteAllTextAsync(full, original);

        var blind = await _server.FailAsync("files_write", new { path = readme, content = "gone" });
        await _server.DoAsync("files_read", new { path = readme });
        await File.WriteAllTextAsync(full, original + "a person was here");
        var stale = await _server.FailAsync("files_write", new { path = readme, content = "gone" });
        await _server.DoAsync("files_read", new { path = readme });
        await _server.DoAsync("files_write", new { path = readme, content = "new" });
        await _server.DoAsync("files_write", new { path = readme, content = "newer" });
        await Undo();
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(blind, Does.Contain("has not been read in this session"));
            Assert.That(stale, Does.Contain("has changed since revision"));
            Assert.That(File.ReadAllText(full), Does.EndWith("a person was here"));
        });
        File.Delete(full);
    }

    [Test]
    public async Task TheProjectsOwnTestsRunAndAFailureHasItsLine()
    {
        await _server.DoAsync("files_write", new
        {
            path = "tests/Hopper.Tests/WrongTests.cs",
            content = "namespace Hopper.Tests;\n\npublic class WrongTests\n{\n    [Test]\n    public void IsWrong() => Assert.That(1, Is.EqualTo(2));\n}\n"
        });

        var all = await _server.DoAsync("tests_run", new { });
        var some = await _server.DoAsync("tests_run", new { filter = "MainSceneTests" });
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That((all["succeeded"]!.GetValue<bool>(), all["failed"]!.GetValue<int>()), Is.EqualTo((false, 1)));
            Assert.That(all["failures"]![0]!["where"]!.GetValue<string>(), Is.EqualTo("tests/Hopper.Tests/WrongTests.cs:6"));
            Assert.That(some["succeeded"]!.GetValue<bool>(), Is.True, some.ToJsonString());
        });
    }

    [Test]
    public async Task TwoSessionsWorkOnTheSameGameAtOnce()
    {
        await using var other = await EditorServer.StartAsync(Projects, State);
        await other.DoAsync("project_open", new { name = "Hopper" });

        var both = await Task.WhenAll(
            _server.DoAsync("play_start", new { steps = new[] { new { ticks = 10 } } }),
            other.DoAsync("play_start", new { steps = new[] { new { ticks = 20 } } }));
        await other.DoAsync("files_write", new { path = "notes.txt", content = "from the other session" });
        var undone = await _server.DoAsync("undo", new { });

        Assert.Multiple(() =>
        {
            Assert.That(both.Select(state => state["tick"]!.GetValue<int>()), Is.EqualTo(new[] { 10, 20 }));
            Assert.That(undone["summary"]!.GetValue<string>(), Does.Contain("create notes.txt"));
        });
        await _server.DoAsync("play_stop", new { });
    }

    [Test]
    public async Task BuildingAndPlayingAgainAndAgainLeavesNothingBehind()
    {
        for (var round = 0; round < 6; round++)
            await _server.DoAsync("play_start", new { });

        var builds = Directory.EnumerateDirectories(State, "build-*", SearchOption.AllDirectories).Count();
        var workers = WorkersOf(State);
        await _server.DoAsync("play_stop", new { });

        Assert.Multiple(() =>
        {
            Assert.That(builds, Is.LessThanOrEqualTo(2));
            Assert.That(workers, Has.Length.LessThanOrEqualTo(1));
            Assert.That(WorkersOf(State), Is.Empty);
        });
    }

    [Test]
    public async Task ClosingTheClientEndsTheServerAndItsGame()
    {
        var other = await EditorServer.StartAsync(Projects, State);
        await other.DoAsync("project_open", new { name = "Hopper" });
        await other.DoAsync("play_start", new { });
        Assert.That(WorkersOf(State), Is.Not.Empty);

        await other.DisposeAsync();

        Assert.That(() => WorkersOf(State), Is.Empty.After(10_000, 200));
    }

    // Killed, not closed: no code of the server runs, as when a client or the machine pulls the plug.
    [TestCase("tests_run", "testhost")]
    [TestCase("game_build", "sleep 287")]
    [Platform(Exclude = "Win", Reason = "Looks processes up with ps.")]
    public async Task AKilledServerTakesItsWorkWithIt(string work, string child)
    {
        var name = Path.GetFileName(_temporary.Path);
        var state = Path.Combine(_temporary.Path, "state-" + work);
        var file = Path.Combine(Projects, "Hopper", work == "tests_run" ? "tests/Hopper.Tests/SlowTests.cs" : "Directory.Build.targets");
        await File.WriteAllTextAsync(file, work == "tests_run"
            ? "namespace Hopper.Tests;\npublic class SlowTests { [Test] public void Waits() => Thread.Sleep(287_000); }\n"
            : """<Project><Target Name="Wait" BeforeTargets="CoreCompile"><Exec Command="sleep 287" /></Target></Project>""");

        // Exactly this command: anything looser could match, and stop, someone else's process.
        string[] Children() => child == "testhost"
            ? ProcessesWith("testhost.dll", name)
            : [.. ProcessesWith(child).Where(line => line.TrimStart().Split(' ', 2)[1] == child)];
        string[] Builders() => ProcessesWith("dotnet", work == "tests_run" ? " test " : " build ", name);

        var other = await EditorServer.StartAsync(Projects, state);
        try
        {
            await other.DoAsync("project_open", new { name = "Hopper" });
            await other.CallAsync(work, new { waitSeconds = 0 });
            Assert.That(Children, Is.Not.Empty.After(90_000, 200), "the work has to be under way");

            var server = ProcessesWith("GameEngine.Editor.Mcp.dll", state).Single();
            Process.GetProcessById(int.Parse(server.Trim().Split(' ')[0])).Kill();

            Assert.That(() => Children().Concat(Builders()).ToArray(), Is.Empty.After(15_000, 200));
        }
        finally
        {
            File.Delete(file);
            foreach (var left in Children().Concat(Builders()))
                Process.GetProcessById(int.Parse(left.Trim().Split(' ')[0])).Kill();
            await other.DisposeAsync();
        }
    }

    [Test]
    public async Task AProjectWithABadSettingLeavesNothingBehind()
    {
        var refused = await _server.FailAsync("project_create", new { name = "Fresh", applicationId = "nodots" });

        Assert.Multiple(() =>
        {
            Assert.That(refused, Does.Contain("applicationId 'nodots' is not allowed"));
            Assert.That(Directory.EnumerateFileSystemEntries(Projects).Select(Path.GetFileName), Is.EqualTo(new[] { "Hopper" }));
        });
    }

    // The compiler says a warning once, in the build that compiles the file. Whoever asks next
    // still needs to hear it.
    [Test]
    public async Task TheEnginesOwnWarningsReachEveryBuildAndTestResultUntilTheyAreFixed()
    {
        await _server.DoAsync("files_write", new
        {
            path = "src/Hopper/Chaser.cs",
            content = """
                using GameEngine.Core;
                using GameEngine.Core.Systems;
                namespace Hopper;
                public class ChaserScene : Scene
                {
                    public override void Initialize(EntityManager entities, InputManager input, AudioSystem? audio, System.Action<Scene?> next) => entities.CreateEntity("monster");
                    public void Chase()
                    {
                        Entities.GetEntityWithTag("monstr")?.Destroy();
                    }
                }
                """
        });
        var tested = await _server.DoAsync("tests_run", new { });
        var built = await _server.DoAsync("game_build", new { });
        var again = await _server.DoAsync("game_build", new { });

        // Silencing the rule for the whole project is a way of dealing with it, too.
        var settings = Path.Combine(Projects, "Hopper", ".editorconfig");
        await File.WriteAllTextAsync(settings, "root = true\n[*.cs]\ndotnet_diagnostic.GAME002.severity = none\n");
        var silenced = await _server.DoAsync("game_build", new { });
        var silencedAgain = await _server.DoAsync("game_build", new { });
        File.Delete(settings);
        await _server.DoAsync("game_build", new { });

        await _server.DoAsync("files_edit", new { path = "src/Hopper/Chaser.cs", edits = new[] { new { find = "monstr\"", replace = "monster\"" } } });
        var mended = await _server.DoAsync("game_build", new { });
        await Undo();
        await Undo();

        Assert.Multiple(() =>
        {
            foreach (var result in new[] { tested, built, again })
            {
                var warning = result["warnings"]?.AsArray().SingleOrDefault(each => each!["code"]!.GetValue<string>() == "GAME002");
                Assert.That(warning?["message"]!.GetValue<string>() ?? "no warning", Does.Contain("Did you mean 'monster'?"), result.ToJsonString());
                Assert.That((warning?["file"]?.GetValue<string>(), warning?["line"]?.GetValue<int>()), Is.EqualTo(("src/Hopper/Chaser.cs", 9)));
            }

            Assert.That((silenced["warnings"], silencedAgain["warnings"], mended["warnings"]), Is.EqualTo(((System.Text.Json.Nodes.JsonNode?)null, (System.Text.Json.Nodes.JsonNode?)null, (System.Text.Json.Nodes.JsonNode?)null)));
        });
    }

    // A client that ran out of time leaves the project however it was. The next one has to see that.
    [Test]
    public async Task WhoeverOpensABrokenProjectIsToldWhichChangeBrokeIt()
    {
        await _server.DoAsync("game_build", new { });
        var whole = await _server.DoAsync("project_open", new { name = "Hopper" });
        await _server.DoAsync("files_write", new { path = "src/Hopper/Half.cs", content = "namespace Hopper; public class Half { void Do() { " });
        var unbuilt = await _server.DoAsync("project_open", new { name = "Hopper" });
        for (var later = 1; later <= 7; later++)
            await _server.DoAsync("files_write", new { path = $"later{later}.txt", content = "not the cause" });
        await _server.DoAsync("game_build", new { });

        await using (var next = await EditorServer.StartAsync(Projects, State))
        {
            var broken = await next.DoAsync("project_open", new { name = "Hopper" });
            Assert.Multiple(() =>
            {
                Assert.That(whole["summary"]!.GetValue<string>(), Is.EqualTo("Opened Hopper."));
                Assert.That(unbuilt["summary"]!.GetValue<string>(), Does.Contain("has not been built since this change").And.Contain("Half.cs"));
                Assert.That(broken["summary"]!.GetValue<string>(), Does.Contain("did not compile when last built since these changes, the first one first").And.Contain("Half.cs"));
                Assert.That(broken["summary"]!.GetValue<string>().IndexOf("Half.cs", StringComparison.Ordinal), Is.LessThan(broken["summary"]!.GetValue<string>().IndexOf("later1.txt", StringComparison.Ordinal)));
                Assert.That(broken["summary"]!.GetValue<string>(), Does.Contain("and 3 more"));
                Assert.That(broken["build"]!["errors"]![0]!["file"]!.GetValue<string>(), Is.EqualTo("src/Hopper/Half.cs"));
            });
        }

        await _server.DoAsync("project_open", new { name = "Hopper" });
        for (var change = 0; change < 8; change++)
            await Undo();
        await _server.DoAsync("game_build", new { });
        Assert.That((await _server.DoAsync("project_open", new { name = "Hopper" }))["summary"]!.GetValue<string>(), Is.EqualTo("Opened Hopper."));
    }

    [Test]
    public async Task AnEmptyStartHasNothingToThrowAwayAndStillBuildsTestsAndPlays()
    {
        var projects = Directory.CreateDirectory(Path.Combine(_temporary.Path, "games-empty")).FullName;
        await using var other = await EditorServer.StartAsync(projects, Path.Combine(_temporary.Path, "state-empty"));
        var made = await other.DoAsync("project_create", new { name = "Blank", empty = true });
        var tested = await other.DoAsync("tests_run", new { });
        var played = await other.DoAsync("play_start", new { steps = new[] { new { ticks = 5 } } });
        var folder = Path.Combine(projects, "Blank");
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/')).ToArray();
        await other.DoAsync("play_stop", new { });

        Assert.Multiple(() =>
        {
            Assert.That(made["levels"]!.AsArray(), Is.Empty);
            Assert.That((tested["succeeded"]!.GetValue<bool>(), tested["passed"]!.GetValue<int>()), Is.EqualTo((true, 1)), tested.ToJsonString());
            Assert.That(played["succeeded"]!.GetValue<bool>(), Is.True, played.ToJsonString());
            Assert.That(files.Where(file => file.Contains("empty-start") || file.EndsWith("player.png") || file.EndsWith("level1.json")), Is.Empty);
        });
    }

    [Test]
    public async Task TheToolNamesCanBeListedWithoutAClient()
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "GameEngine.Editor.Mcp.dll"), "--list-tools"]) { RedirectStandardOutput = true };
        using var process = Process.Start(start)!;
        var listed = (await process.StandardOutput.ReadToEndAsync()).Trim().Split('\n').Select(name => name.Trim());

        Assert.That(listed, Is.EquivalentTo((await _server.Client.ListToolsAsync()).Select(tool => tool.Name)));
    }

    // The tool is updated on its own; a game moves when someone says so, and can move back.
    [Test]
    public async Task AGameMovesToTheEngineOfTheServerWhenAsked()
    {
        var projects = Directory.CreateDirectory(Path.Combine(_temporary.Path, "games-older")).FullName;
        await using var server = await EditorServer.StartAsync(projects, Path.Combine(_temporary.Path, "state-older"));
        await server.DoAsync("project_create", new { name = "Older", empty = true });
        var folder = Path.Combine(projects, "Older");
        var ours = (await server.DoAsync("project_open", new { name = "Older" }))["engine"]!.GetValue<string>();

        // An older game: another version, and one package fewer than engines have now.
        const string old = "0.0.9";
        foreach (var package in Directory.EnumerateFiles(Path.Combine(folder, "engine-packages")))
            File.Move(package, package.Replace(ours, old));
        File.Delete(Path.Combine(folder, "engine-packages", $"GameEngine.Audio.Sdl.{old}.nupkg"));
        var versions = Path.Combine(folder, "Directory.Packages.props");
        var fresh = await File.ReadAllTextAsync(versions);
        await File.WriteAllLinesAsync(versions, (await File.ReadAllLinesAsync(versions)).Where(line => !line.Contains("Audio.Sdl")).Select(line => line.Replace(ours, old)));

        // SkiaSharp from before its last update, which the game uses too, and Avalonia ahead of the engine.
        await File.WriteAllTextAsync(versions, System.Text.RegularExpressions.Regex.Replace(await File.ReadAllTextAsync(versions), "(SkiaSharp[^\"]*\" Version=\")[^\"]+", "${1}4.151.1")
            .Replace("Include=\"Avalonia.iOS\" Version=\"", "Include=\"Avalonia.iOS\" Version=\"9"));
        var older = await File.ReadAllTextAsync(versions);
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "Older", "UsesSkia.cs"), "public static class UsesSkia { public static GameEngine.Core.Animation Dot() => new(new SkiaSharp.SKBitmap(1, 1), 1, 0); }");

        var opened = await server.DoAsync("project_open", new { name = "Older" });
        var tooOld = await server.FailAsync("play_start", new { });
        var moved = await server.DoAsync("project_configure", new { updateEngine = true });
        var after = await File.ReadAllTextAsync(versions);
        var tested = await server.DoAsync("tests_run", new { });
        await server.DoAsync("undo", new { });
        var undone = await File.ReadAllTextAsync(versions);
        var back = await server.DoAsync("project_open", new { name = "Older" });

        // And one that is ahead of this server.
        foreach (var package in Directory.EnumerateFiles(Path.Combine(folder, "engine-packages")))
            File.Move(package, package.Replace(old, "99.0.0"));
        await File.WriteAllTextAsync(versions, (await File.ReadAllTextAsync(versions)).Replace(old, "99.0.0"));
        var ahead = await server.DoAsync("project_open", new { name = "Older" });
        var backwards = await server.DoAsync("project_configure", new { updateEngine = true });

        Assert.Multiple(() =>
        {
            Assert.That(opened["summary"]!.GetValue<string>(), Does.Contain("built with engine 0.0.9").And.Contain("updateEngine"));
            Assert.That(tooOld, Is.EqualTo("Older has engine 0.0.9, and playing needs " + Operations.Projects.EngineUpgrade.OldestPlayable
                + " or newer: call project_configure with {\"updateEngine\":true} to move it to " + ours + ", which undo takes back."));
            Assert.That(moved["engine"]!.GetValue<string>(), Is.EqualTo(ours));
            Assert.That(moved["summary"]!.GetValue<string>(), Does.Contain($"moved from engine 0.0.9 to {ours}").And.Contain("Directory.Packages.props").And.Not.Contain("Warning"));
            Assert.That(ahead["summary"]!.GetValue<string>(), Does.Contain($"brings the older {ours}"));
            Assert.That(backwards["summary"]!.GetValue<string>(), Does.StartWith("Warning: the game went back from engine 99.0.0"));
            Assert.That(tested["succeeded"]!.GetValue<bool>(), Is.True, tested.ToJsonString());
            Assert.That(moved["summary"]!.GetValue<string>(), Does.Contain("With it, SkiaSharp went from 4.151.1 to "));
            Assert.That(after, Does.Contain("Include=\"Avalonia.iOS\" Version=\"9"), "what is ahead stays");
            Assert.That(after.Split('\n'), Has.Length.EqualTo(older.Split('\n').Length), "no line that the game did not have");
            Assert.That(after, Does.Contain(fresh.Split('\n').Single(line => line.Contains("Include=\"SkiaSharp\"")).Trim()));
            Assert.That(undone, Is.EqualTo(older));
            Assert.That(back["engine"]!.GetValue<string>(), Is.EqualTo(old), "undo takes it back");
        });
    }

    [Test]
    public async Task ALongLineIsReadInPartsAndNeverPassedOffAsWhole()
    {
        var line = string.Concat(Enumerable.Range(0, 9000).Select(number => $"{number:00000},"));
        await _server.DoAsync("files_write", new { path = "long.txt", content = "first\n" + line + "\nlast" });

        var text = new System.Text.StringBuilder();
        var answer = await _server.DoAsync("files_read", new { path = "long.txt" });
        Assert.That(answer["complete"]!.GetValue<bool>(), Is.False);
        while (true)
        {
            text.Append(answer["text"]!.GetValue<string>());
            if (answer["complete"]!.GetValue<bool>() || answer["nextLine"] == null)
                break;
            answer = await _server.DoAsync("files_read", new
            {
                path = "long.txt", fromLine = answer["nextLine"]!.GetValue<int>(), fromCharacter = answer["nextCharacter"]?.GetValue<int>()
            });
        }
        await Undo();

        Assert.That(text.ToString(), Is.EqualTo("first\n" + line + "\nlast"));
    }

    [Test]
    public async Task ARunningGameSaysWhenTheProjectHasMovedOn()
    {
        await _server.DoAsync("play_start", new { });
        var same = await _server.DoAsync("play_step", new { steps = new[] { new { ticks = 1 } } });
        await _server.DoAsync("level_edit", new { level = "level1", changes = new[] { new { action = "add", tag = "late", components = Array.Empty<object>() } } });

        var stale = await _server.DoAsync("play_step", new { steps = new[] { new { ticks = 1 } } });
        await _server.DoAsync("play_stop", new { });
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(same["changedSinceBuild"], Is.Null);
            Assert.That(stale["changedSinceBuild"]!.AsArray().Select(file => file!.GetValue<string>()), Is.EqualTo(new[] { "src/Hopper/levels/level1.json" }));
            Assert.That(stale["summary"]!.GetValue<string>(), Does.Contain("play_start"));
        });
    }

    [Test]
    public async Task OnlyAFileAsLastSeenIsDeleted()
    {
        var full = Path.Combine(Projects, "Hopper", "notes.md");
        await File.WriteAllTextAsync(full, "by a person");
        var unseen = await _server.FailAsync("files_delete", new { paths = new[] { "notes.md" } });
        await _server.DoAsync("files_read", new { path = "notes.md" });
        await File.WriteAllTextAsync(full, "by a person, later");
        var changed = await _server.FailAsync("files_delete", new { paths = new[] { "notes.md" } });
        await _server.DoAsync("files_read", new { path = "notes.md" });
        await _server.DoAsync("files_delete", new { paths = new[] { "notes.md" } });
        await Undo();
        File.Delete(full);

        Assert.Multiple(() =>
        {
            Assert.That(unseen, Does.Contain("not been read in this session"));
            Assert.That(changed, Does.Contain("has changed since"));
        });
    }

    [Test]
    public async Task ALevelThatSomeoneElseChangedIsReadAgainBeforeItIsEdited()
    {
        var full = Path.Combine(Projects, "Hopper", "src", "Hopper", "levels", "level1.json");
        await _server.DoAsync("level_read", new { level = "level1" });
        var original = await File.ReadAllTextAsync(full);
        await File.WriteAllTextAsync(full, original.Replace("\"Level 1\"", "\"Renamed by a person\""));

        var refused = await _server.FailAsync("level_edit", new { level = "level1", changes = new[] { new { action = "remove", entity = 1 } } });
        await File.WriteAllTextAsync(full, original);

        Assert.That(refused, Does.Contain("has changed since"), "the numbers may mean other entities now");
    }

    [Test]
    public async Task ARunningGameReadsNothingOutsideItself()
    {
        var picture = Path.Combine(_temporary.Path, "outside.png");
        File.Copy(Path.Combine(Projects, "Hopper", "src", "Hopper", "assets", "images", "player.png"), picture);
        var manifest = Path.Combine(Projects, "Hopper", "src", "Hopper", "assets.json");
        var original = await File.ReadAllTextAsync(manifest);
        await File.WriteAllTextAsync(manifest, original.Replace("images/player.png", picture));

        var state = await _server.DoAsync("play_start", new { });
        await _server.DoAsync("play_stop", new { });
        await File.WriteAllTextAsync(manifest, original);

        Assert.That(state["fault"]?["message"]?.GetValue<string>(), Does.Contain("outside the game's folder"));
    }

    [Test]
    public async Task ADoctorReportNamesAFixForEveryGap()
    {
        var report = await _server.DoAsync("doctor", new { });

        Assert.Multiple(() =>
        {
            Assert.That(report["can"]!["play"]!.GetValue<bool>(), Is.True, report.ToJsonString());
            foreach (var check in report["checks"]!.AsArray().Where(check => !check!["ok"]!.GetValue<bool>()))
                Assert.That(check!["fix"], Is.Not.Null, check.ToJsonString());
        });
    }

    // Found by what they were started with, so a game someone else is running is never counted.
    private static string[] WorkersOf(string state) => ProcessesWith("GameEngine.Editor.PlayWorker.dll", state);

    private static string[] ProcessesWith(params string[] parts)
    {
        if (OperatingSystem.IsWindows())
            return [];

        var start = new ProcessStartInfo("ps") { RedirectStandardOutput = true };
        start.ArgumentList.Add("-axww");
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add("pid=,command=");
        using var list = Process.Start(start)!;
        var lines = list.StandardOutput.ReadToEnd().Split('\n');
        list.WaitForExit();
        return [.. lines.Where(line => parts.All(line.Contains))];
    }
}
