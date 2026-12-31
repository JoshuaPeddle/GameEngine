using System.Diagnostics;
using GameEngine.Editor.Graph.Runtime;
using GameEngine.Editor.Graph.Worker;

namespace GameEngine.Editor.Graph.Tests;

// The game runs in a process of its own. Whatever it does there, the editor and the player's own
// files must not notice.
[Parallelizable(ParallelScope.All)]
public class PlayTests
{
    private static async Task<PlayedScene> Start(string body, string members = "")
    {
        var (compilation, scene) = Sources.Scene($$"""
            {{Sources.EmptyInitialize}}
            public string told = "";
            {{members}}
            public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds) { {{body}} }
            """);
        return await TracedScene.Compile(compilation, scene, "").StartAsync(320, 200);
    }

    private static Task<PlayResponse?> Tick(PlayedScene game, int ticks = 1) => game.AskAsync(new PlayRequest { Id = 0, Operation = PlayRequest.Describe, Ticks = Enumerable.Repeat(1 / 60.0, ticks).ToArray() });

    private static string Told(PlayResponse? answer) => answer!.Description!.Split('\n').First(l => l.TrimStart().StartsWith("told: ", StringComparison.Ordinal)).Split(": ", 2)[1];

    [TestCase("new System.Xml.Linq.XDocument(new System.Xml.Linq.XElement(\"a\")).Save(Where(\"a.xml\"));")]
    [TestCase("using (var w = System.Xml.XmlWriter.Create(Where(\"b.xml\"))) w.WriteElementString(\"a\", \"b\");")]
    [TestCase("typeof(System.IO.File).GetMethod(\"WriteAllText\", new[] { typeof(string), typeof(string) })!.Invoke(null, new object[] { Where(\"c.txt\"), \"x\" });")]
    [TestCase("System.IO.File.WriteAllText(\"beside.txt\", \"x\");")]
    [TestCase("System.IO.File.WriteAllText(System.IO.Path.GetTempFileName(), \"x\");")]
    [TestCase("System.IO.File.WriteAllText(System.IO.Path.Combine(AppContext.BaseDirectory, \"base.txt\"), \"x\");")]
    public async Task EveryWayOfSavingEndsUpInTheFoldersOfThisRun(string save)
    {
        if (OperatingSystem.IsWindows() && save.Contains("Where", StringComparison.Ordinal)) Assert.Ignore("Windows gives out its known folders without asking the environment; Play is off there.");
        string mark = "graph-test-" + Guid.NewGuid().ToString("N");
        string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), mark);
        using var game = await Start(save, $$"""
            private static string Where(string name) { var f = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "{{mark}}"); System.IO.Directory.CreateDirectory(f); return System.IO.Path.Combine(f, name); }
            """);
        int before = Directory.EnumerateFiles(game.Folder, "*", SearchOption.AllDirectories).Count();

        await Tick(game);

        Assert.That(game.Problem, Is.Null);
        Assert.That(Directory.EnumerateFiles(game.Folder, "*", SearchOption.AllDirectories).Count(), Is.GreaterThan(before));
        Assert.That(Directory.Exists(real), Is.False);
        game.Dispose();
        await game.Cleanup;
        Assert.That(Directory.Exists(game.Folder), Is.False);
    }

    // Forty million characters and no line break, on both streams, and then the game goes on.
    [Test]
    public async Task OutputWithoutEndDoesNotHoldTheGameUp()
    {
        using var game = await Start("""
            var line = new byte[1 << 20]; System.Array.Fill(line, (byte)'x');
            var output = System.Console.OpenStandardOutput(); var errors = System.Console.OpenStandardError();
            for (int i = 0; i < 40; i++) { output.Write(line); errors.Write(line); }
            output.Flush(); errors.Flush(); told = "yes";
            """);
        for (int i = 0; i < 3; i++) Assert.That(Told(await Tick(game)), Is.EqualTo("yes"), "an answer is found behind whatever the game wrote");
    }

    // What reading takes is counted on this thread alone. The memory of the whole process also has
    // in it what other tests are doing and what the machine has not cleaned up yet.
    [Test]
    public void OutputWithoutEndDoesNotFillTheEditorsMemory()
    {
        const int Length = 40_000_000;
        List<string> said = [], answered = [];
        long bounded = Taken(() => PlayOutput.ReadAsync(new Endless(Length, "@play {\"id\":1}\n"), "@play ", said.Add, answered.Add).GetAwaiter().GetResult());
        long whole = Taken(() => new Endless(Length, "\n").ReadLine());

        TestContext.Out.WriteLine($"{Length} characters take {bounded / 1024.0:0.0} KB, and {whole / 1048576.0:0.0} MB when a line is read whole");
        Assert.That(answered, Is.EqualTo(new[] { "{\"id\":1}" }));
        Assert.That(said, Is.EqualTo(new[] { new string('x', PlayOutput.KeptOfALine) }));
        Assert.That(bounded, Is.LessThan(256 << 10));
        Assert.That(whole, Is.GreaterThan(Length * 2L), "or this would not measure anything");

        static long Taken(Action read)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            read();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    // That many characters and then an end, all of it there at once, so that nothing leaves the thread.
    private sealed class Endless(int length, string end) : TextReader
    {
        private int at;

        public override int Peek() => at < length ? 'x' : at < length + end.Length ? end[at - length] : -1;
        public override int Read() { int next = Peek(); if (next >= 0) at++; return next; }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancel = default)
        {
            int read = 0;
            for (var to = buffer.Span; read < to.Length && Read() is >= 0 and var next; read++) to[read] = (char)next;
            return ValueTask.FromResult(read);
        }
    }

    [Test]
    public async Task AnOverflowNamesTheMethodAndShowsNoStackLines()
    {
        using var game = await Start("Deeper(1);", "private int Deeper(int by) => Deeper(by + 1) + 1;");
        await Tick(game);

        Assert.That(game.Problem, Does.Contain("Deeper").And.Contain("calls itself").And.Not.Contain("   at ").And.Not.Contain("----"));
    }

    // The game's own words are not .NET's.
    [Test]
    public async Task AGameThatOnlyTalksAboutAnOverflowIsBelieved()
    {
        using var game = await Start("System.Console.OpenStandardError().Write(System.Text.Encoding.UTF8.GetBytes(\"Stack overflow.\\nhow deep can it go\\nStack overflow.\\n   at Game.Told(Int32)\\n\")); System.Threading.Thread.Sleep(50); Environment.Exit(1);");
        await Tick(game);

        Assert.That(game.Problem, Does.StartWith("The game closed by itself").And.Contain("how deep can it go"));
    }

    // What the panel tells people on Windows. Should this ever fail, Play can be offered there.
    [Test, Platform("Win")]
    public async Task OnWindowsPlayRefusesByItself()
    {
        var (compilation, scene) = Sources.Scene(Sources.EmptyInitialize);
        var refused = await Assert.ThrowsAsync<TraceException>(async () => (await TracedScene.Compile(compilation, scene, "").StartAsync(320, 200)).Dispose());
        Assert.That(refused!.Message, Does.Contain("your real saves"));
    }

    // The check comes first: by the time a scene exists, its constructor may have written a file.
    [Test]
    public async Task NothingOfTheGameRunsWhereItsFilesCannotBeKeptApart()
    {
        string folder = Directory.CreateTempSubdirectory("graph-test-").FullName, mark = Path.Combine(folder, "ran.txt");
        try
        {
            var (compilation, scene) = Sources.Scene(Sources.EmptyInitialize + " public Probe() { System.IO.File.WriteAllText(@\"" + mark + "\", \"x\"); }");
            string game = TracedScene.Compile(compilation, scene, "").WriteTo(Path.Combine(folder, "game"), default);
            var start = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, ArgumentList = { typeof(PlayRequest).Assembly.Location, game, folder } };
            start.Environment.Remove("SCENE_LOGIC_RUN");
            using var worker = Process.Start(start)!;
            await worker.StandardInput.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new PlayRequest { Id = 1, Operation = PlayRequest.Start, Scene = "Probe" }, PlayJson.Default.PlayRequest));
            string? answer = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            worker.StandardInput.Close();

            Assert.That(answer, Does.Contain("\"wouldUseRealFiles\":true"));
            Assert.That(File.Exists(mark), Is.False);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Test]
    public async Task TheGameSeesNoneOfTheEditorsEnvironmentAndCannotChangeIt()
    {
        string name = "GRAPH_TEST_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, "secret");
        try
        {
            using var game = await Start($"told = Environment.GetEnvironmentVariable(\"{name}\") ?? \"nothing\"; Environment.SetEnvironmentVariable(\"{name}\", \"changed\");");
            Assert.That(Told(await Tick(game)), Is.EqualTo("nothing"));
            Assert.That(Environment.GetEnvironmentVariable(name), Is.EqualTo("secret"));
        }
        finally { Environment.SetEnvironmentVariable(name, null); }
    }

    [TestCase("Environment.Exit(3);", "")]
    [TestCase("Environment.FailFast(\"gone\");", "")]
    [TestCase("Down(1);", "private int Down(int x) => Down(x + 1) + 1;")]
    public async Task AGameThatEndsItsProcessIsReportedAndNothingElseEnds(string body, string members)
    {
        using var game = await Start(body, members);

        Assert.That(await Tick(game), Is.Null);
        Assert.That(game.Problem, Does.StartWith("The game closed by itself").Or.StartWith("The game overflowed its stack"));
        Assert.That(await Tick(game), Is.Null);
    }

    [Test]
    public async Task AGameThatNeverFinishesAStepIsStopped()
    {
        using var game = await Start("while (true) { }");
        game.StepLimit = TimeSpan.FromSeconds(1);
        int id = game.ProcessId;

        Assert.That(await Tick(game), Is.Null);
        Assert.That(game.Problem, Does.Contain("never ends"));
        Assert.That(await Gone(id), Is.True);
    }

    [Test]
    public async Task StoppingEndsAGameThatIsStuck()
    {
        var game = await Start("while (true) { }");
        int id = game.ProcessId;
        var step = Tick(game);

        var clock = Stopwatch.StartNew();
        game.Dispose();
        Assert.That(clock.ElapsedMilliseconds, Is.LessThan(500));
        Assert.That(await step, Is.Null);
        await game.Cleanup;
        Assert.That(await Gone(id), Is.True);
        Assert.That(Directory.Exists(game.Folder), Is.False);
    }

    // What the worker sees when its owner crashes: its input ends.
    [TestCase("")]
    [TestCase("while (true) { }")]
    public async Task TheGameEndsWhenTheEditorDoes(string body)
    {
        using var game = await Start(body);
        int id = game.ProcessId;
        var step = Tick(game);
        await Task.Delay(200);

        game.LetGo();

        Assert.That(await Gone(id), Is.True);
        await step;
    }

    [Test]
    public async Task WhatAnAbandonedRunLeftBehindIsClearedByTheNextOne()
    {
        string left = Path.Combine(Path.GetTempPath(), "scene-logic", $"{int.MaxValue - 7}-left");
        Directory.CreateDirectory(left);

        using var game = await Start("");

        Assert.That(Directory.Exists(left), Is.False);
    }

    [Test]
    public async Task AGameThatPrintsDoesNotConfuseTheEditor()
    {
        using var game = await Start("Console.WriteLine(\"@play {}\"); Console.Error.WriteLine(\"hello\"); told = \"yes\";");

        Assert.That(Told(await Tick(game)), Is.EqualTo("yes"));
        Assert.That(game.Problem, Is.Null);
    }

    [Test]
    public async Task EmberbrookSavesIntoItsOwnFolder()
    {
        string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameEngine", "Emberbrook", "save.json");
        var before = File.Exists(real) ? File.GetLastWriteTimeUtc(real) : (DateTime?)null;
        using var game = await TracedScene.Compile(Sources.Demo.Compilation, Sources.Demo.Extract("SceneEmberbrook"), Sources.Demo.Folder).StartAsync(1280, 800);
        double[] some = Enumerable.Repeat(1 / 60.0, 10).ToArray();
        // "New adventure", then S to save.
        await game.AskAsync(new PlayRequest { Id = 0, Operation = PlayRequest.Advance, Ticks = some });
        await game.AskAsync(new PlayRequest { Id = 0, Operation = PlayRequest.Advance, Ticks = some, Pointer = [new("press", 350, 410), new("release", 350, 410)] });
        await game.AskAsync(new PlayRequest { Id = 0, Operation = PlayRequest.Advance, Ticks = some, KeysDown = ["S"] });

        Assert.That(game.Problem, Is.Null);
        Assert.That(Directory.EnumerateFiles(game.Folder, "save*", SearchOption.AllDirectories), Is.Not.Empty);
        Assert.That(File.Exists(real) ? File.GetLastWriteTimeUtc(real) : (DateTime?)null, Is.EqualTo(before));
    }

    private static async Task<bool> Gone(int id)
    {
        for (int i = 0; i < 50; i++)
        {
            try { using var process = Process.GetProcessById(id); if (process.HasExited) return true; }
            catch (Exception over) when (over is ArgumentException or InvalidOperationException) { return true; }
            await Task.Delay(100);
        }
        return false;
    }
}
