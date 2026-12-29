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
        _server = await EditorServer.StartAsync(Projects, State, new Dictionary<string, string?> { ["FAKE_STORE_PASSWORD"] = "hunter2" });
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

    [Test]
    public async Task ASeedReachesASceneThatTakesOne()
    {
        await WriteScene("Seeded", """
                public int Seed { get; set; }
                public int Rolled { get; private set; }
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) => Rolled = new Random(Seed).Next();
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Seeded", seed = 7 });
        var refusal = await _server.FailAsync("play_start", new { scene = "MainScene", seed = 7 });
        await Undo();

        Assert.Multiple(() =>
        {
            Assert.That(state["sceneState"]!["rolled"]!.GetValue<int>(), Is.EqualTo(new Random(7).Next()));
            Assert.That(refusal, Does.Contain("takes no seed"));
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

    [Test]
    public async Task GameCodeCannotSeeTheClientsCredentials()
    {
        await WriteScene("Nosy", """
                public string Found { get; private set; } = "";
                public override void Initialize(EntityManager e, InputManager i, AudioSystem? a, Action<Scene?> r) =>
                    Found = Environment.GetEnvironmentVariable("FAKE_STORE_PASSWORD") ?? "nothing";
            """);

        var state = await _server.DoAsync("play_start", new { scene = "Nosy" });
        await _server.DoAsync("play_stop", new { });
        await Undo();

        Assert.That(state["sceneState"]!["found"]!.GetValue<string>(), Is.EqualTo("nothing"));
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
        const string readme = "README.md";
        var full = Path.Combine(Projects, "Hopper", readme);
        var original = await File.ReadAllTextAsync(full);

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
        await File.WriteAllTextAsync(full, original);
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
    private static string[] WorkersOf(string state)
    {
        if (OperatingSystem.IsWindows())
            return [];

        var start = new ProcessStartInfo("ps") { RedirectStandardOutput = true };
        start.ArgumentList.Add("-axww");
        start.ArgumentList.Add("-o");
        start.ArgumentList.Add("command");
        using var list = Process.Start(start)!;
        var lines = list.StandardOutput.ReadToEnd().Split('\n');
        list.WaitForExit();
        return [.. lines.Where(line => line.Contains("GameEngine.Editor.PlayWorker.dll") && line.Contains(state))];
    }
}
