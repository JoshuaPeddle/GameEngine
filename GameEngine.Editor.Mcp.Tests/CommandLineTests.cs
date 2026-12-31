using System.Diagnostics;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations;
using GameEngine.Editor.Operations.Play;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Mcp.Tests;

[Category("EndToEnd")]
public class CommandLineTests
{
    private TemporaryFolder _temporary = null!;
    private string _packages = null!;

    [OneTimeSetUp]
    public async Task Prepare()
    {
        _temporary = new TemporaryFolder();
        _packages = await EditorServer.PackagesAsync();
    }

    [OneTimeTearDown]
    public void Clean() => _temporary.Dispose();

    private (int ExitCode, JsonNode Answer) Run(string? project, string operation, string? arguments = null)
    {
        using var process = Begin(Path.Combine(_temporary.Path, "images"), project, operation, arguments);
        return Finish(process);
    }

    private static (int ExitCode, JsonNode Answer) Finish(Process process)
    {
        _ = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, JsonNode.Parse(output)!);
    }

    private Process Begin(string images, string? project, string? operation, string? arguments = null)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "GameEngine.Editor.Mcp.dll"),
                     "--projects", Path.Combine(_temporary.Path, "games"), "--state", Path.Combine(_temporary.Path, "state"),
                     "--engine-packages", _packages, "--images", images
                 })
            start.ArgumentList.Add(argument);
        if (project != null)
        {
            start.ArgumentList.Add("--project");
            start.ArgumentList.Add(project);
        }

        if (operation != null)
            start.ArgumentList.Add(operation);
        if (arguments != null)
            start.ArgumentList.Add(arguments);

        return Process.Start(start)!;
    }

    [Test]
    public void AGameIsMadeAndPlayedOneCommandAtATime()
    {
        var made = Run(null, "project_create", """{ "name": "Typed" }""");
        var played = Run("Typed", "play_start", """{ "steps": [{ "hold": ["Right"], "ticks": 20 }] }""");
        var further = Run("Typed", "play_start", """{ "recording": "last", "steps": [{ "ticks": 5 }] }""");

        Assert.Multiple(() =>
        {
            Assert.That(made.ExitCode, Is.Zero, made.Answer.ToJsonString());
            Assert.That(File.Exists(played.Answer["images"]![0]!["file"]!.GetValue<string>()), Is.True);
            Assert.That((played.Answer["tick"]!.GetValue<int>(), further.Answer["tick"]!.GetValue<int>()), Is.EqualTo((20, 25)));
        });
    }

    [Test]
    public void ARefusalIsJsonAndAnExitCode()
    {
        var (code, answer) = Run(null, "project_open", """{ "name": "Nowhere" }""");

        Assert.That((code, answer["error"]!.GetValue<string>()), Is.EqualTo((1, answer["error"]!.GetValue<string>())));
        Assert.That(answer["error"]!.GetValue<string>(), Does.Contain("There is no project 'Nowhere'"));
    }

    [Test]
    public void OperationsDescribeThemselves()
    {
        var one = Run(null, "operations", "level_edit").Answer;

        Assert.That(one["arguments"]!["properties"]!["changes"], Is.Not.Null);
    }

    // A shell goes on after '&&' when the exit code is 0, so a build that failed must not say 0.
    [Test]
    public void WorkThatFailedDoesNotExitAsIfItHadSucceeded()
    {
        Run(null, "project_create", """{ "name": "Broken" }""");
        var source = Path.Combine(_temporary.Path, "games", "Broken", "src", "Broken", "Bad.cs");
        File.WriteAllText(source, "this is not C#");

        var results = new[] { "game_build", "tests_run", "play_start" }.Select(operation => (operation, Run("Broken", operation))).ToArray();

        Assert.Multiple(() =>
        {
            var check = Run("Broken", "release_check", """{ "platforms": ["android"] }""");
            Assert.That((check.ExitCode, check.Answer["ready"]!.GetValue<bool>()), Is.EqualTo((1, false)), "a script goes on to release otherwise");
            foreach (var (operation, (code, answer)) in results)
                Assert.That((code, answer["succeeded"]?.GetValue<bool>()), Is.EqualTo((1, (bool?)false)), $"{operation}: {answer.ToJsonString()}");
        });
    }

    [Test]
    public void ASceneThatThrowsIsAFailureToo()
    {
        Run(null, "project_create", """{ "name": "Faulty" }""");
        var scene = Path.Combine(_temporary.Path, "games", "Faulty", "src", "Faulty", "MainScene.cs");
        File.WriteAllText(scene, """
            using GameEngine.Core;
            namespace Faulty;
            public class MainScene : Scene { public override void Update(float deltaTime) => throw new System.InvalidOperationException("no"); }
            """);

        var (code, answer) = Run("Faulty", "play_start", """{ "steps": [{ "ticks": 2 }] }""");

        Assert.That(code, Is.EqualTo(1), answer.ToJsonString());
    }

    [Test]
    public void APlaceThatCannotBeWrittenToIsReportedBeforeAnythingIsDone()
    {
        var file = _temporary.Write("a-file", "x");
        using var process = Begin(Path.Combine(file, "images"), null, "project_create", """{ "name": "Never" }""");
        var (code, answer) = Finish(process);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(1));
            Assert.That(answer["error"]!.GetValue<string>(), Does.Contain("--images"));
            Assert.That(Directory.Exists(Path.Combine(_temporary.Path, "games", "Never")), Is.False);
        });
    }

    private static (int ExitCode, string Output, string Errors) Program(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "GameEngine.Editor.Mcp.dll"), .. arguments])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, errors.Result);
    }

    [Test]
    public void AnUnknownWordIsAnErrorInJsonAndNotAServer()
    {
        var (code, output, _) = Program("paly_start", "--projects", Path.Combine(_temporary.Path, "games"));

        Assert.That((code, JsonNode.Parse(output)!["error"]!.GetValue<string>()), Is.EqualTo((1, JsonNode.Parse(output)!["error"]!.GetValue<string>())));
        Assert.That(output, Does.Contain("There is no operation 'paly_start'"));
    }

    [Test]
    public void AskingAboutTheEngineNeedsNoFolderOfGames()
    {
        var (code, output, _) = Program("engine_reference", """{ "topics": ["overview"] }""");

        Assert.That((code, output.Contains("Complete example")), Is.EqualTo((0, true)));
    }

    [Test]
    public void SetupShowsACompleteEntryAndChangesNothing()
    {
        var (code, output, _) = Program("setup", "json", "--projects", _temporary.Path);
        var entry = JsonNode.Parse(output)!["mcpServers"]!["gameengine"]!;
        var arguments = entry["args"]!.AsArray().Select(argument => argument!.GetValue<string>()).ToArray();

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.Zero);
            Assert.That(Path.IsPathFullyQualified(entry["command"]!.GetValue<string>()), Is.True, "a client has no PATH to look in");
            Assert.That(arguments[^3..], Is.EqualTo(new[] { "mcp", "--projects", _temporary.Path }));
            Assert.That(Program("setup").Output, Does.Contain("claude mcp add gameengine").And.Contain("codex mcp add gameengine").And.Contain("\"mcpServers\""));
            Assert.That(Program("setup", "emacs").ExitCode, Is.EqualTo(1));
        });
    }

    [Test]
    public void SetupAddsToAFileOnlyWhenAskedAndKeepsWhatWasThere()
    {
        var file = _temporary.Write("client.json", """{ "theme": "dark", "mcpServers": { "other": { "command": "x" } } }""");
        var broken = _temporary.Write("broken.json", "{ not json");

        Assert.That(Program("setup", "json", "--write", file, "--projects", _temporary.Path).ExitCode, Is.Zero);
        var (code, _, errors) = Program("setup", "json", "--write", broken);

        var written = JsonNode.Parse(File.ReadAllText(file))!;
        Assert.Multiple(() =>
        {
            Assert.That((written["theme"]!.GetValue<string>(), written["mcpServers"]!["other"]!["command"]!.GetValue<string>()), Is.EqualTo(("dark", "x")));
            Assert.That(written["mcpServers"]!["gameengine"]!["command"], Is.Not.Null);
            Assert.That(File.Exists(file + ".before"), Is.True);
            Assert.That((code, File.ReadAllText(broken)), Is.EqualTo((1, "{ not json")), errors);
        });
    }

    // As someone writes it by hand, with what strict JSON does not allow.
    private const string HandWritten = """
        // My settings
        {
            "theme": "dark",   // easier on the eyes
            "mcpServers": {
                /* do not touch */
                "other": { "command": "x", "args": [1, 2], },
            },
        }

        """;

    private static string Bare(string text) => text.Replace("\n", string.Empty).Replace(" ", string.Empty);

    [Test]
    public void SetupLeavesEverythingElseInAFileAsItWasWritten()
    {
        var file = _temporary.Write("hand/client.json", HandWritten);

        var first = Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var added = File.ReadAllText(file);
        var again = Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var moved = Program("setup", "json", "--write", file, "--projects", Path.Combine(_temporary.Path, "elsewhere"));
        var changed = File.ReadAllText(file);
        var removed = Program("setup", "json", "--remove", file);

        Assert.Multiple(() =>
        {
            Assert.That(first.ExitCode, Is.Zero, first.Errors);
            foreach (var line in HandWritten.Split('\n'))
                Assert.That(added.Split('\n'), Does.Contain(line));
            Assert.That(again.Output, Does.Contain("already has"));
            Assert.That(moved.ExitCode, Is.Zero, moved.Errors);
            Assert.That(changed, Does.Contain("elsewhere").And.Contain("/* do not touch */"));
            Assert.That(removed.ExitCode, Is.Zero, removed.Errors);
            Assert.That(Bare(File.ReadAllText(file)), Is.EqualTo(Bare(HandWritten)));
            Assert.That(File.ReadAllText(file + ".before"), Is.EqualTo(HandWritten), "the copy is from before the first change, not the last");
            Assert.That(Directory.EnumerateFiles(Path.GetDirectoryName(file)!).Count(), Is.EqualTo(2), "nothing half written stays");
            Assert.That(Program("setup", "json", "--remove", file).Output, Does.Contain("has no 'gameengine'"));
        });
    }

    [TestCase("{}")]
    [TestCase("")]
    [TestCase("{ \"mcpServers\": {} }")]
    [TestCase("{\"a\":1}")]
    [TestCase("{\r\n\t\"mcpServers\": {\r\n\t\t\"b\": {}\r\n\t}\r\n}\r\n")]
    public void SetupGoesInAndOutOfAnyLayout(string text)
    {
        var file = _temporary.Write("client.json", text);

        var added = Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var written = File.ReadAllText(file);
        var removed = Program("setup", "json", "--remove", file);

        Assert.Multiple(() =>
        {
            Assert.That((added.ExitCode, removed.ExitCode), Is.EqualTo((0, 0)), added.Errors + removed.Errors);
            Assert.That(JsonNode.Parse(written)!["mcpServers"]!["gameengine"]!["command"], Is.Not.Null);
            Assert.That(written.Replace("\r\n", string.Empty).Contains('\n'), Is.EqualTo(!text.Contains('\r')), "one kind of line ending");
            Assert.That(JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["gameengine"], Is.Null);
        });
    }

    [TestCase("[]")]
    [TestCase("{ \"mcpServers\": [] }")]
    [TestCase("{ \"mcpServers\": {} } trailing")]
    public void SetupLeavesAFileItDoesNotUnderstand(string text)
    {
        var file = _temporary.Write("odd/client.json", text);

        var (code, _, errors) = Program("setup", "json", "--write", file);

        Assert.That((code, File.ReadAllText(file), File.Exists(file + ".before")), Is.EqualTo((1, text, false)));
        Assert.That(errors, Does.Contain("was left as it is"));
    }

    private const string OnlyRemarks = """
        {
          // Tools of the team
          "mcpServers": { // one entry each
            // "files": {
            //   "command": "C:\\Tools\\files.exe",
            //   "args": ["--root", "C:\\Work"],
            //   "timeoutSeconds": 60
            // },
          }
        }
        """;

    private const string SomeSwitchedOff = """
        {
          "mcpServers": {
            "notes": {
              "command": "C:\\Tools\\notes.exe", // the new one
              "args": [],
              "timeoutSeconds": 30,
            },
            /* "old": { "command": "old.exe" }, */
            // "older": { "command": "older.exe" }
          },
          "model": "large", // and nothing else
        }
        """;

    // Every line that was there is there afterwards, in its order, and taking the entry out again
    // gives back the same bytes.
    [Test]
    public void SetupKeepsRemarksAndWhatIsSwitchedOff(
        [Values(OnlyRemarks, SomeSwitchedOff)] string text, [Values("\n", "\r\n")] string lines, [Values] bool mark)
    {
        var original = System.Text.Encoding.UTF8.GetPreamble().Take(mark ? 3 : 0).Concat(System.Text.Encoding.UTF8.GetBytes(text.ReplaceLineEndings(lines))).ToArray();
        var file = _temporary.Write("custom/client.json", string.Empty);
        File.Delete(file + ".before");
        File.WriteAllBytes(file, original);

        var added = Program("setup", "json", "--write", file, "--projects", _temporary.Path, "--timeout-key", "timeoutSeconds");
        var written = File.ReadAllBytes(file);
        var after = File.ReadAllText(file).Split(lines);
        var removed = Program("setup", "json", "--remove", file);

        var kept = 0;
        foreach (var line in after)
            kept += kept < text.ReplaceLineEndings("\n").Split('\n').Length && line == text.ReplaceLineEndings("\n").Split('\n')[kept] ? 1 : 0;
        Assert.Multiple(() =>
        {
            Assert.That((added.ExitCode, removed.ExitCode), Is.EqualTo((0, 0)), added.Errors + removed.Errors);
            Assert.That(kept, Is.EqualTo(text.ReplaceLineEndings("\n").Split('\n').Length), File.ReadAllText(file));
            Assert.That(written.Take(3).SequenceEqual(System.Text.Encoding.UTF8.GetPreamble()), Is.EqualTo(mark));
            Assert.That(string.Join("\n", after), Does.Contain("\"timeoutSeconds\": 330").And.Not.Contain("\r"));
            Assert.That(File.ReadAllBytes(file), Is.EqualTo(original));
            Assert.That(File.ReadAllBytes(file + ".before"), Is.EqualTo(original));
        });
    }

    [Test]
    public void SetupKeepsWhatSomeoneAddedToTheEntry()
    {
        const string own = """
            {
              "mcpServers": {
                "gameengine": {
                  "command": "/old/place/gameengine", // moved since
                  "allow": ["play_start"],
                  "callLimitMs": 1000,
                  "args": ["mcp", "--projects", "/old/Games"],
                }
              }
            }
            """;
        var file = _temporary.Write("own/client.json", own);

        var updated = Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var text = File.ReadAllText(file);
        var again = Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var limited = Program("setup", "json", "--write", file, "--projects", _temporary.Path, "--timeout-key", "callLimitMs");
        var entry = JsonNode.Parse(File.ReadAllText(file), documentOptions: new() { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true })!["mcpServers"]!["gameengine"]!;

        Assert.Multiple(() =>
        {
            Assert.That(updated.ExitCode, Is.Zero, updated.Errors);
            Assert.That(updated.Output, Does.StartWith("Updated 'gameengine' in").And.Contain("args: mcp --projects /old/Games").And.Contain("setup names"));
            Assert.That(text, Does.Contain("// moved since").And.Contain("\"allow\": [\"play_start\"]").And.Contain("\"callLimitMs\": 1000").And.Not.Contain("/old/"));
            Assert.That(again.Output, Does.Contain("already has"));
            Assert.That(limited.ExitCode, Is.Zero, limited.Errors);
            Assert.That((entry["callLimitMs"]!.GetValue<int>(), entry["allow"]!.AsArray().Count, entry["args"]!.AsArray()[^1]!.GetValue<string>()), Is.EqualTo((330_000, 1, _temporary.Path)));
        });
    }

    private JsonNode Entry(string file) => JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["gameengine"]!;

    [Test]
    public void SetupMakesAFileThatIsNotThereYet()
    {
        var file = Path.Combine(_temporary.Path, "new", "folder", "client.json");

        var written = Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var there = File.Exists(file) && Entry(file)["command"] != null && !File.Exists(file + ".before");
        var removed = Program("setup", "json", "--remove", file);

        Assert.That((written.ExitCode, there, removed.ExitCode), Is.EqualTo((0, true, 0)), written.Errors + removed.Errors);
        Assert.That(written.Output, Does.Contain("to the new file"));
        Assert.That((File.Exists(file), File.Exists(file + ".before")), Is.EqualTo((false, false)), "nothing is left of what it made");
    }

    [Test]
    public void SetupDoesNotTurnAServerElsewhereIntoOneHere()
    {
        const string text = """{ "mcpServers": { "gameengine": { "command": "ssh", "args": ["studio", "/home/me/.dotnet/tools/gameengine", "mcp", "--projects", "/home/me/Games"] } } }""";
        var file = _temporary.Write("elsewhere/client.json", text);

        var (code, _, errors) = Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var untouched = File.ReadAllText(file);
        var replaced = Program("setup", "json", "--write", file, "--projects", _temporary.Path, "--replace");

        Assert.That((code, untouched, replaced.ExitCode), Is.EqualTo((1, text, 0)));
        Assert.That(errors, Does.Contain("ssh studio").And.Contain("--replace"));
        Assert.That(Entry(file)["command"]!.GetValue<string>(), Is.Not.EqualTo("ssh"));
    }

    [Test]
    public async Task AnEngineMovesOnlyWhatIsReallyListed()
    {
        const string list = """
            <Project>
              <ItemGroup>
                <!-- <PackageVersion Include="SkiaSharp" Version="4.1.0" /> -->
                <PackageVersion Version="0.0.9" Include="GameEngine.Core" />
                <PackageVersion Version="4.151.1" Include="SkiaSharp" />
                <PackageVersion Include="SkiaSharp.NativeAssets.Linux" Version="$(SkiaVersion)" />
                <PackageVersion Include="Avalonia" Version="[12.0.0,13)" />
              </ItemGroup>
            </Project>
            """;
        _temporary.Write("listed/Listed/Listed.slnx", "<Solution />");
        _temporary.Write("listed/Listed/Listed.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        _temporary.Write("listed/Listed/engine-packages/GameEngine.Core.0.0.9.nupkg", "old");
        var file = _temporary.Write("listed/Listed/Directory.Packages.props", list);
        await using var session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = Path.Combine(_temporary.Path, "listed"), StateFolder = Path.Combine(_temporary.Path, "listed-state"), EnginePackages = _packages
        });
        var project = await session.OpenAsync("Listed");
        var raised = new List<string>();

        var changes = EngineUpgrade.Change(project, session.Packages!, raised);
        var after = System.Text.Encoding.UTF8.GetString(changes.Single(change => change.Path == "Directory.Packages.props").Content!);

        Assert.Multiple(() =>
        {
            Assert.That(EngineUpgrade.VersionOf(project), Is.EqualTo("0.0.9"));
            Assert.That(after, Does.Contain("<!-- <PackageVersion Include=\"SkiaSharp\" Version=\"4.1.0\" /> -->"));
            Assert.That(after, Does.Contain($"Version=\"{session.Packages!.Version}\" Include=\"GameEngine.Core\""));
            Assert.That(after, Does.Not.Contain("4.151.1").And.Contain("$(SkiaVersion)").And.Contain("[12.0.0,13)"));
            Assert.That(raised, Has.Count.EqualTo(3).And.One.StartsWith("SkiaSharp went from 4.151.1").And.One.StartsWith("SkiaSharp.NativeAssets.Linux stays at $(SkiaVersion)").And.One.StartsWith("Avalonia stays at [12.0.0,13)"));
        });
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "Links are different there.")]
    public void SetupFollowsARelativeLinkGivenByARelativePath()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temporary.Path, "linked", "settings")).FullName;
        File.WriteAllText(Path.Combine(folder, "real.json"), "{}");
        File.CreateSymbolicLink(Path.Combine(_temporary.Path, "linked", "client.json"), "settings/real.json");
        File.CreateSymbolicLink(Path.Combine(_temporary.Path, "linked", "dangling.json"), "settings/later.json");
        var here = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(Path.Combine(_temporary.Path, "linked"));
            foreach (var link in new[] { "client.json", "dangling.json" })
            {
                var (code, _, errors) = Program("setup", "json", "--write", link, "--projects", _temporary.Path);
                Assert.That(code, Is.Zero, errors);
                Assert.That(new FileInfo(link).LinkTarget, Does.StartWith("settings/"), "it is still a link");
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(here);
        }

        Assert.That(Entry(Path.Combine(folder, "real.json"))["command"], Is.Not.Null);
        Assert.That(Entry(Path.Combine(folder, "later.json"))["command"], Is.Not.Null);
    }

    [Test]
    public void SetupKeepsTheOptionsSomeoneGaveTheServer()
    {
        var file = _temporary.Write("options/client.json", """{ "mcpServers": { "gameengine": { "command": "/old/gameengine", "args": ["mcp", "--pass-environment", "MY_SDK", "--projects", "/their/Games"] } } }""");
        string[] Arguments() => [.. Entry(file)["args"]!.AsArray().Select(argument => argument!.GetValue<string>()).SkipWhile(argument => argument != "mcp")];

        var moved = Program("setup", "json", "--write", file);
        var kept = Arguments();
        Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var asked = Arguments();
        var again = Program("setup", "json", "--write", file);
        Program("setup", "json", "--write", file, "--projects", _temporary.Path, "--replace");
        var replaced = Arguments();
        File.WriteAllText(file, """{ "mcpServers": { "gameengine": { "command": "C:\\Tools\\gameengine.exe", "args": ["mcp", "--projects"] } } }""");
        Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var withoutFolder = Arguments();
        File.WriteAllText(file, """{ "mcpServers": { "gameengine": { "command": "wrapper", "args": ["--quiet"] } } }""");
        var (code, _, errors) = Program("setup", "json", "--write", file);

        Assert.Multiple(() =>
        {
            Assert.That(kept, Is.EqualTo(new[] { "mcp", "--pass-environment", "MY_SDK", "--projects", "/their/Games" }), moved.Errors);
            Assert.That(moved.Output, Does.Contain("command: /old/gameengine").And.Contain("nothing else"));
            Assert.That(asked, Is.EqualTo(new[] { "mcp", "--pass-environment", "MY_SDK", "--projects", _temporary.Path }));
            Assert.That(again.Output, Does.Contain("already has"));
            Assert.That(replaced, Is.EqualTo(new[] { "mcp", "--projects", _temporary.Path }));
            Assert.That((code, File.ReadAllText(file).Contains("wrapper")), Is.EqualTo((1, true)));
            Assert.That(withoutFolder, Is.EqualTo(new[] { "mcp", "--projects", _temporary.Path }));
            Assert.That(errors, Does.Contain("--quiet").And.Contain("--replace"));
        });
    }

    [TestCase("{ \"a\": 1, \"a\": 2 }")]
    [TestCase("{ \"mcpServers\": { \"x\": { \"command\": \"1\", \"command\": \"2\" } } }")]
    [TestCase("{ \"mcpServers\": { \"gameengine\": {}, \"gameengine\": {} } }")]
    public void SetupSaysWhenANameIsThereTwice(string text)
    {
        var file = _temporary.Write("twice/client.json", text);

        foreach (var way in new[] { "--write", "--remove" })
        {
            var (code, _, errors) = Program("setup", "json", way, file);
            Assert.That((code, File.ReadAllText(file)), Is.EqualTo((1, text)));
            Assert.That(errors, Does.Contain("was left as it is").And.Not.Contain("Unhandled"));
        }

        Assert.That(Program("doctor", "--config", file).Output, Does.StartWith("missing  entry"));
    }

    [Test]
    public void SetupTouchesOnlyWhatItPutsInWhenLineEndingsAreMixed()
    {
        const string text = "{\r\n  \"a\": 1,\n  \"b\": 2\r\n}\n";
        var file = _temporary.Write("mixed/client.json", text);

        Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        var written = File.ReadAllText(file);
        Program("setup", "json", "--remove", file);

        Assert.That(written, Does.EndWith("  \"a\": 1,\n  \"b\": 2\r\n}\n"));
        Assert.That(File.ReadAllText(file), Is.EqualTo(text), "the list of servers was not there before, and is gone again");
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "Links and modes are different there.")]
    public void SetupRespectsReadOnlyFilesAndOtherNames()
    {
        var locked = _temporary.Write("other/locked.json", "{}");
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        var file = _temporary.Write("other/client.json", "{}");
        var other = Path.Combine(_temporary.Path, "other", "same.json");
        using (var link = Process.Start("ln", [file, other]))
            link.WaitForExit();

        var refused = Program("setup", "json", "--write", locked);
        Program("setup", "json", "--write", file, "--projects", _temporary.Path);
        File.SetAttributes(locked, FileAttributes.Normal);

        Assert.That((refused.ExitCode, File.ReadAllText(locked)), Is.EqualTo((1, "{}")));
        Assert.That(refused.Errors, Does.Contain("read-only"));
        Assert.That(File.ReadAllText(other), Is.EqualTo(File.ReadAllText(file)).And.Contain("gameengine"));
    }

    [Test]
    [Platform("MacOsX", Reason = "The system keeps such things about a file there.")]
    public void SetupKeepsWhatTheSystemKnowsAboutAFile()
    {
        var file = _temporary.Write("tagged/client.json", "{}");
        using (var tag = Process.Start("xattr", ["-w", "com.example.tag", "mine", file]))
            tag.WaitForExit();

        Program("setup", "json", "--write", file, "--projects", _temporary.Path);

        using var read = Process.Start(new ProcessStartInfo("xattr", ["-p", "com.example.tag", file]) { RedirectStandardOutput = true })!;
        Assert.That(read.StandardOutput.ReadToEnd().Trim(), Is.EqualTo("mine"));
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "HOME means nothing there.")]
    public void TheStateFolderIsInTheHomeOfWhoeverRunsIt()
    {
        var (home, data, configured) = (Environment.GetEnvironmentVariable("HOME"), Environment.GetEnvironmentVariable("XDG_DATA_HOME"), Environment.GetEnvironmentVariable(ProjectState.FolderVariable));
        try
        {
            var fresh = Directory.CreateDirectory(Path.Combine(_temporary.Path, "home")).FullName;
            Environment.SetEnvironmentVariable("HOME", fresh);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", null);
            Environment.SetEnvironmentVariable(ProjectState.FolderVariable, null);
            Assert.That(ProjectState.DefaultFolder(), Does.StartWith(fresh + Path.DirectorySeparatorChar), "also when nobody has used it yet");

            Environment.SetEnvironmentVariable("HOME", _temporary.Write("home-that-is-a-file", string.Empty));
            Assert.That(ProjectState.DefaultFolder(), Does.StartWith(Path.GetTempPath()));
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", home);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", data);
            Environment.SetEnvironmentVariable(ProjectState.FolderVariable, configured);
        }
    }

    [TestCase("{ \"servers\": { \"a\": { \"command\": \"x\" } } }", null, "servers")]
    [TestCase("{ \"servers\": [\"one.example\"] }", null, "mcpServers")]
    [TestCase("{ \"servers\": { \"port\": 80 } }", null, "mcpServers")]
    [TestCase("{ \"servers\": { \"a\": { \"command\": \"x\" } }, \"mcpServers\": {} }", null, "mcpServers")]
    [TestCase("{}", "tools", "tools")]
    public void SetupFindsWhereAFileKeepsItsServers(string text, string? key, string expected)
    {
        var file = _temporary.Write("key/client.json", text);

        Program(["setup", "json", "--write", file, "--projects", _temporary.Path, .. key == null ? Array.Empty<string>() : ["--key", key]]);

        Assert.That(JsonNode.Parse(File.ReadAllText(file))![expected]!["gameengine"], Is.Not.Null);
    }

    [Test]
    public void ATimeLimitIsOnlyWrittenUnderTheNameGiven()
    {
        JsonObject Entry(params string[] more) => JsonNode.Parse(Program(["setup", "json", "--projects", _temporary.Path, .. more]).Output)!["mcpServers"]!["gameengine"]!.AsObject();

        Assert.That(Entry().Select(property => property.Key), Is.EqualTo(new[] { "command", "args" }));
        Assert.That(Entry("--timeout-key", "timeoutSeconds")["timeoutSeconds"]!.GetValue<int>(), Is.EqualTo(330));
        Assert.That(Entry("--timeout-key", "timeoutMs")["timeoutMs"]!.GetValue<int>(), Is.EqualTo(330_000));
    }

    [Test]
    public void EveryToolNameIsPrintedForAClientThatAllowsThemOneByOne()
    {
        var lines = Program("setup", "names", "--prefix", "gameengine__").Output.TrimEnd().ReplaceLineEndings("\n").Split('\n');

        Assert.That(lines[..^2], Has.Length.EqualTo(29).And.Contain("gameengine__play_start").And.All.StartsWith("gameengine__"));
        Assert.That(lines[^1].Split(','), Is.EqualTo(lines[..^2]));
    }

    [Test]
    public void DoctorStartsTheServerFromAClientsFile()
    {
        var file = _temporary.Write("check/client.json", SomeSwitchedOff);
        var games = Directory.CreateDirectory(Path.Combine(_temporary.Path, "check", "games")).FullName;

        var without = Program("doctor", "--config", file);
        Program("setup", "json", "--write", file, "--projects", games);
        var good = Program("doctor", "--config", file);
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"--projects\"", "\"--project-folder\""));
        var wrongOption = Program("doctor", "--config", file);
        File.WriteAllText(file, """{ "mcpServers": { "gameengine": { "command": "~/bin/nothing-here", "args": [] } } }""");
        var wrongPath = Program("doctor", "--config", file);

        Assert.Multiple(() =>
        {
            Assert.That((without.ExitCode, without.Output), Is.EqualTo((1, without.Output)));
            Assert.That(without.Output, Does.Contain("has no \"gameengine\", only notes").And.Contain("setup json --write"));
            Assert.That(good.ExitCode, Is.Zero, good.Output + good.Errors);
            Assert.That(good.Output, Does.Contain("tools: 29").And.Contain("client's own rules").And.Contain("project_open says:").And.Contain("60,000 characters"));
            Assert.That((wrongOption.ExitCode, wrongOption.Output), Is.EqualTo((1, wrongOption.Output)));
            Assert.That(wrongOption.Output, Does.Contain("start:").And.Contain("--project-folder"), "what the server said about it");
            Assert.That(wrongPath.ExitCode, Is.EqualTo(1));
            Assert.That(wrongPath.Output, Does.Contain("~ and variables are not filled in"));
        });
    }

    [Test]
    [Platform(Exclude = "Win", Reason = "Links and modes are different there.")]
    public void SetupFollowsALinkAndKeepsWhoMayRead()
    {
        if (OperatingSystem.IsWindows())
            return;

        var real = _temporary.Write("dotfiles/client.json", "{}");
        File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var link = Path.Combine(_temporary.Path, "linked.json");
        File.CreateSymbolicLink(link, real);

        Program("setup", "json", "--write", link, "--projects", _temporary.Path);

        Assert.That(new FileInfo(link).LinkTarget, Is.EqualTo(real));
        Assert.That(File.ReadAllText(real), Does.Contain("gameengine"));
        Assert.That(File.GetUnixFileMode(real), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Test]
    public async Task WhereGamesCannotBeKeptApartSomeoneAgreesOnceForEachProject()
    {
        _temporary.Write("agreed/One/One.slnx", "<Solution />");
        _temporary.Write("agreed/One/One.csproj", "<Project><ItemGroup><PackageReference Include=\"GameEngine.Core\" /></ItemGroup></Project>");
        await using var session = new EditorSession(new EditorSessionOptions
        {
            ProjectsFolder = Path.Combine(_temporary.Path, "agreed"), StateFolder = Path.Combine(_temporary.Path, "agreed-state")
        });
        var project = await session.OpenAsync("One");
        var before = OwnSaves.SystemDecides;
        try
        {
            OwnSaves.SystemDecides = true;
            Assert.That(() => OwnSaves.Choose(project, null), Throws.TypeOf<OperationException>().With.Message.Contains("\"saves\":\"real\""));
            Assert.That(() => OwnSaves.Choose(project, PlaySaves.Fresh), Throws.TypeOf<OperationException>());
            Assert.That(OwnSaves.Choose(project, PlaySaves.Real), Is.EqualTo(PlaySaves.Real));
            Assert.That(OwnSaves.Choose(project, null), Is.EqualTo(PlaySaves.Real), "it was agreed to");
            Assert.That(() => OwnSaves.Choose(project, PlaySaves.Fresh), Throws.TypeOf<OperationException>(), "what cannot be is still not promised");
            Assert.That(() => OwnSaves.Choose(project, null), Throws.TypeOf<OperationException>(), "asking for a folder of its own takes the agreement back");

            OwnSaves.SystemDecides = false;
            Assert.That(OwnSaves.Choose(project, null), Is.EqualTo(PlaySaves.Fresh), "agreeing means nothing where games are kept apart");
        }
        finally
        {
            OwnSaves.SystemDecides = before;
        }
    }

    // An update deletes the folder of the version before it, and an assistant that was told to start the
    // file in there could not start anything any more.
    [Test]
    public void AnAssistantIsToldTheCommandAndNotTheFolderOfAVersion()
    {
        var command = OperatingSystem.IsWindows() ? "gameengine.exe" : "gameengine";
        var behind = _temporary.Write("tools/.store/gameengine.tool/0.1.0/gameengine.tool.any/0.1.0/tools/GameEngine.Editor.Mcp", "");
        var alone = SetupCommand.Installed(behind);
        var installed = _temporary.Write($"tools/{command}", "");

        Assert.Multiple(() =>
        {
            Assert.That(alone, Is.EqualTo(behind), "without the command there is nothing better");
            Assert.That(SetupCommand.Installed(behind), Is.EqualTo(installed));
            Assert.That(SetupCommand.Installed(installed), Is.EqualTo(installed));
        });
    }

    [Test]
    public void AnEntryOfVersion010IsPutRight()
    {
        var file = _temporary.Write("old/client.json", """{ "mcpServers": { "gameengine": { "command": "/home/me/.dotnet/tools/.store/x/0.1.0/x.linux-x64/0.1.0/tools/net10.0/linux-x64/GameEngine.Editor.Mcp", "args": ["mcp", "--projects", "/home/me/Mine", "--read-only"] } } }""");

        Program("setup", "json", "--write", file);

        var entry = JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["gameengine"]!;
        Assert.That(entry["command"]!.GetValue<string>(), Does.Not.Contain(".store"));
        Assert.That(entry["args"]!.ToJsonString(), Does.Contain("/home/me/Mine").And.Contain("--read-only"));
    }

    [Test]
    [Platform(Include = "MacOsX")]
    public void AMacNamesOneFolderInTwoWays()
    {
        Assert.Multiple(() =>
        {
            Assert.That(GameFolders.IsBelow("/private/tmp/state/play", "/tmp/state/play/home/Library/Application Support"), Is.True);
            Assert.That(GameFolders.IsBelow("/tmp/state/play", "/private/tmp/state/play/temp/"), Is.True);
            Assert.That(GameFolders.IsBelow("/private/tmp/state/play", "/tmp/state/player/home"), Is.False);
            Assert.That(GameFolders.IsBelow("/private/tmp/state/play", "/Users/somebody/Library/Application Support"), Is.False);
        });
    }

    [Test]
    public void AnotherBuildUnderTheSameVersionIsNoticed()
    {
        var packages = EnginePackages.Find(_packages)!;
        var ours = packages.ForProjects.First();
        var name = Path.GetFileName(ours)[..^$".{packages.Version}.nupkg".Length].ToLowerInvariant();
        var cache = Path.Combine(_temporary.Path, "cache");
        var checksum = $"cache/{name}/{packages.Version}/{name}.{packages.Version}.nupkg.sha512";

        var empty = packages.Overshadowed(cache);
        _temporary.Write(checksum, Convert.ToBase64String(System.Security.Cryptography.SHA512.HashData(File.ReadAllBytes(ours))));
        var same = packages.Overshadowed(cache);
        _temporary.Write(checksum, "another build");
        var other = packages.Overshadowed(cache);

        Assert.That((empty, same), Is.EqualTo(((string?)null, (string?)null)));
        Assert.That(other, Does.Contain($"another build of engine {packages.Version}").And.Contain(Path.Combine(cache, name)));
    }

    [TestCase("1.0.0", "1.0.1", true)]
    [TestCase("1.9.0", "1.10.0", true)]
    [TestCase("1.0.0-beta.2", "1.0.0-beta.10", true)]
    [TestCase("1.0.0-beta", "1.0.0", true)]
    [TestCase("1.0.0", "1.0.0-beta", false)]
    [TestCase("2.0.0", "1.9.9", false)]
    [TestCase("1.0.0", "1.0.0", false)]
    public void VersionsAreComparedByTheirRules(string version, string than, bool older) =>
        Assert.That(EngineUpgrade.IsOlder(version, than), Is.EqualTo(older));

    // Ctrl+C takes the same way. It has no case here because a shell makes the jobs it runs in the
    // background ignore it, and so would everything this test starts.
    [TestCase("-TERM", 143)]
    [Platform(Exclude = "Win", Reason = "There are no such signals there.")]
    public void ASignalStopsTheWorkAndStillAnswers(string signal, int expected)
    {
        var name = "Stopped" + expected;
        Run(null, "project_create", $$"""{ "name": "{{name}}" }""");
        File.WriteAllText(Path.Combine(_temporary.Path, "games", name, "Directory.Build.targets"),
            $"""<Project><Target Name="Wait" BeforeTargets="CoreCompile"><Exec Command="sleep {expected}.5" /></Target></Project>""");

        using var process = Begin(Path.Combine(_temporary.Path, "images"), name, "game_build");
        Assert.That(() => Sleeping(expected), Is.True.After(90_000, 200), "the build has to be under way");
        using (var kill = Process.Start("kill", [signal, process.Id.ToString()]))
            kill.WaitForExit();
        var (code, answer) = Finish(process);

        Assert.Multiple(() =>
        {
            Assert.That(code, Is.EqualTo(expected));
            Assert.That(answer["error"]!.GetValue<string>(), Does.Contain("stopped"));
            Assert.That(() => Sleeping(expected), Is.False.After(10_000, 200), "the build ends with the command");
        });
    }

    private static bool Sleeping(int seconds)
    {
        var start = new ProcessStartInfo("ps", ["-axo", "command="]) { RedirectStandardOutput = true };
        using var list = Process.Start(start)!;
        return list.StandardOutput.ReadToEnd().Split('\n').Any(line => line.Trim() == $"sleep {seconds}.5");
    }
}
