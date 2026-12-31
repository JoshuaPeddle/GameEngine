using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Editor.Operations.Art;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Play;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Operations.Surface;

internal sealed class RunOperations(EditorSession session)
{
    private const int MaxDiagnostics = 50;
    private const int DefaultPlaySeconds = 60;

    [Operation("game_build", "Compile and check the game", OpenWorld = true, Idempotent = true)]
    [Description("Compiles the game with the real compiler and checks every level and asset. Returns errors and warnings with file, line and column. The first build of a project downloads its packages from nuget.org.")]
    public Task<OperationResult> Build(
        [Description(Waiting)] int? waitSeconds = null, CancellationToken cancellation = default)
    {
        var project = session.Require();
        project.Refresh();
        return session.Jobs.RunAsync("Compiling", project.State.Jobs, waitSeconds, async (progress, stop) =>
        {
            var outcome = await project.Builder.BuildAsync(progress, stop);
            return SuggestLooking(project, DescribeBuild(outcome, ContentCheck.Run(project)));
        }, cancellation);
    }

    [Operation("play_start", "Start playing a scene or level", OpenWorld = true,
        Example = """{"steps":[{"hold":["Right"],"ticks":60},{"hold":["Space"],"ticks":5},{"ticks":30,"screenshot":true}]}""")]
    [Description("Builds the game and starts a scene in a separate process with no window, paused at tick 0, then runs any steps given. Returns a screenshot and the game's state: scene properties, entities (values at their usual default are left out), faults, log output, sounds played, timings, and which code is slow when some is. Without a scene it starts the one the game ships with. A level starts on its own, without scene code. Time only passes in steps, so the same steps give the same result. Replaces a game that is already running.")]
    public Task<OperationResult> Start(
        [Description("Scene class name.")] string? scene = null,
        [Description("Level to show without a scene, like levels/level1.json.")] string? level = null,
        [Description("Steps to run straight away.")] PlayStep[]? steps = null,
        [Description("Set on the scene's 'public int Seed { get; set; }' before it starts, for repeatable randomness.")] int? seed = null,
        [Description("A recording made by play_save to run again instead, as a path in the project, or 'last' for the most recent game played in this project. Any steps given are played after it.")] string? recording = null,
        [Description("Simulated ticks per second, 10 to 240. Defaults to 60.")] int? tickRate = null,
        [Description("Width of a level shown on its own. Defaults to the start scene's.")] int? width = null,
        [Description("Height of a level shown on its own. Defaults to the start scene's.")] int? height = null,
        [Description("Where the game saves. fresh (the default): in a folder of its own that is empty at the start, so that the same steps end the same way. keep: in that folder as the last play left it, to try out loading. real: in the player's real folders, which can change or lose their progress.")] PlaySaves? saves = null,
        PlayView? view = null,
        [Description("Take a screenshot at the end. Defaults to true.")] bool? screenshot = null,
        [Description(Waiting)] int? waitSeconds = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        project.Refresh();
        var plan = recording == null
            ? new PlayRecording
            {
                Scene = scene ?? (level == null ? project.Game.StartScene() : null),
                Level = level == null ? null : LevelPath(project, level),
                Seed = seed,
                Width = width ?? (level == null ? null : project.Game.DesignSize()?.Width),
                Height = height ?? (level == null ? null : project.Game.DesignSize()?.Height),
                TickRate = tickRate ?? 60,
                Steps = steps ?? []
            }
            : Recorded(project, recording, scene ?? level ?? (object?)seed ?? tickRate ?? width ?? height, steps ?? []);

        project.Player.Check(plan);
        var savesTo = OwnSaves.Choose(project, saves);
        EngineUpgrade.RequirePlayable(project, session.Packages);
        return session.Jobs.RunAsync("Starting the game", project.State.Jobs, waitSeconds, async (progress, stop) =>
        {
            var sources = SourceState.Of(project);
            var build = await project.Builder.BuildAsync(progress, stop);
            if (build.Assembly == null)
                return DescribeBuild(build, []);

            await project.Builder.FetchWhatPlayingNeedsAsync(build.Assembly, progress, stop);
            progress.Latest = "Running the game.";
            var response = await project.Player.StartAsync(
                build.Assembly, plan, view ?? new PlayView(), screenshot ?? true, TimeSpan.FromSeconds(DefaultPlaySeconds), stop, sources, savesTo);
            project.Player.RememberRecording();

            var what = plan.Level ?? response.State!["scene"]!.GetValue<string>();
            return DescribePlay(project, $"Playing {what}", response, plan.StateHash);
        }, cancellation);
    }

    [Operation("play_step", "Advance the running game",
        Example = """{"steps":[{"hold":["Right"],"ticks":30},{"tap":{"x":100,"y":80}},{"drag":{"from":{"x":100,"y":200},"to":{"x":300,"y":200}},"ticks":12},{"ticks":60,"screenshot":true}]}""")]
    [Description("Plays the running game forward with scripted input (keys held, taps, and drags for swiping or pulling) and returns the new state and a screenshot. The game stays the one play_start built: 'changedSinceBuild' names files that have changed since, which only another play_start picks up.")]
    public async Task<OperationResult> Step(
        PlayStep[] steps,
        PlayView? view = null,
        [Description("Take a screenshot at the end. Defaults to true.")] bool? screenshot = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        var response = await project.Player.AdvanceAsync(
            steps, view ?? new PlayView(), screenshot ?? true, TimeSpan.FromSeconds(DefaultPlaySeconds), cancellation);
        project.Player.RememberRecording();
        return DescribePlay(project, "Played", response, null);
    }

    [Operation("play_save", "Save what was played as a recording", Destructive = false)]
    [Description("Saves the running game's scene, seed and every input so far as a file in the project. play_start can run it again and says whether it ended the same way. Undoable.")]
    public async Task<OperationResult> Save(
        [Description("Where to save it, like tests/recordings/win.json. An existing file is not replaced.")] string path,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        var recording = project.Player.Recording ?? throw new OperationException("No game is running, so there is nothing to save.");
        if (File.Exists(project.Files.ResolveForWriting(path)))
            throw new OperationException($"{path} already exists.");

        var response = await project.Player.AdvanceAsync([], new PlayView { Limit = 0 }, false, TimeSpan.FromSeconds(DefaultPlaySeconds), cancellation);
        recording = recording with { StateHash = response.State!["stateHash"]!.GetValue<string>() };

        var json = JsonSerializer.Serialize(recording, new JsonSerializerOptions(OperationJson.Options) { WriteIndented = true }) + "\n";
        await project.Journal.CommitAsync($"save recording {path}", [new FileChange(path, Encoding.UTF8.GetBytes(json))], cancellation);
        return OperationResult.Of($"Saved {recording.Steps.Length} steps to {path}.", new { path, recording.StateHash });
    }

    [Operation("play_stop", "Stop the running game", Idempotent = true)]
    [Description("Ends the running game's process. Nothing in the project changes.")]
    public async Task<OperationResult> Stop() =>
        OperationResult.Of(await session.Require().Player.StopAsync() ? "Stopped the game." : "No game was running.");

    [Operation("tests_run", "Run the project's tests", OpenWorld = true, Idempotent = true)]
    [Description("Builds and runs the project's own tests. Returns counts, and for each failure its message and the file and line. Compile errors come back as diagnostics. What the tests save goes to a folder of their own, empty at the start, and not to the player's real ones.")]
    public Task<OperationResult> Tests(
        [Description("Only tests whose full name contains this.")] string? filter = null,
        [Description("Stop the tests after this long, 10 to 1800 seconds. Defaults to 300.")] int? timeoutSeconds = null,
        [Description("Where the game saves while it is tested: fresh, keep or real, as in play_start.")] PlaySaves? saves = null,
        [Description(Waiting)] int? waitSeconds = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        project.Refresh();
        if (timeoutSeconds is < 10 or > 1800)
            throw new OperationException($"timeoutSeconds must be from 10 to 1800, but was {timeoutSeconds}.");
        var savesTo = OwnSaves.Choose(project, saves);

        return session.Jobs.RunAsync("Running the tests", project.State.Jobs, waitSeconds, async (progress, stop) =>
        {
            var outcome = await TestRunner.RunAsync(project, filter, TimeSpan.FromSeconds(timeoutSeconds ?? 300), progress, stop, savesTo);
            var summary = outcome.Errors.Count > 0 ? $"The tests did not compile: {Count(outcome.Errors.Count, "error")}."
                : outcome.Succeeded ? $"All {Count(outcome.Passed, "test")} passed."
                : $"{outcome.Failed} of {outcome.Passed + outcome.Failed} tests failed.";
            return SuggestLooking(project, OperationResult.Of(summary, new
            {
                outcome.Succeeded,
                outcome.Passed,
                outcome.Failed,
                outcome.Skipped,
                outcome.Seconds,
                outcome.Saves,
                failures = outcome.Failures.Count > 0 ? outcome.Failures : null,
                failuresNotShown = NotShown(outcome.Failed, outcome.Failures.Count),
                errors = outcome.Errors.Count > 0 ? outcome.Errors.Take(MaxDiagnostics) : null,
                errorsNotShown = NotShown(outcome.Errors.Count, MaxDiagnostics),
                warnings = outcome.Warnings.Count > 0 ? outcome.Warnings.Take(MaxDiagnostics) : null,
                warningsNotShown = NotShown(outcome.Warnings.Count, MaxDiagnostics)
            }), isTested: true);
        }, cancellation);
    }

    [Operation("job_wait", "Wait for a running job", ReadOnly = true, Idempotent = true)]
    [Description("Waits for a job that an earlier call reported as still running, and returns its result as that call would have. Also finds results of jobs that finished in an earlier session.")]
    public Task<OperationResult> Wait(
        [Description("The job id.")] string job,
        [Description("Seconds to wait before reporting that it is still running, 0 to 300. Defaults to 45.")] int? waitSeconds = null,
        CancellationToken cancellation = default) =>
        session.Jobs.WaitAsync(job, session.Current?.State.Jobs, waitSeconds, cancellation);

    [Operation("job_cancel", "Stop a running job", Idempotent = true)]
    [Description("Stops a running build, test run or package job and the processes it started.")]
    public OperationResult Cancel([Description("The job id.")] string job) => session.Jobs.Cancel(job);

    // Tests and compilers pass a game whose parts lie on top of each other. Said once, because more
    // would only be in the way.
    private static OperationResult SuggestLooking(OpenProject project, OperationResult result, bool isTested = false)
    {
        if (result.Data["succeeded"]?.GetValue<bool>() != true)
            return result;

        // The next reminder, once it has been seen: assistants stop when a game starts, and its player
        // finds the coin that cannot be reached.
        if (project.Player.WasSeen && isTested && !project.Player.WasAskedToFinish)
        {
            project.Player.WasAskedToFinish = true;
            result.Data["suggestion"] = "Before you call the game done, play it as its player will: from the start to the end and into a second round, with every key and touch it has. "
                + "Show from the state that the goal can be reached and that each rule does what it says. Then think of what a player cannot see or would not know, and say what you did not check.";
            return result;
        }

        if (project.Player.WasSeen || project.Player.WasAskedToLook)
            return result;

        project.Player.WasAskedToLook = true;
        result.Data["suggestion"] = "Nobody has looked at this game in this session. play_start plays it and returns a picture, which shows what a compiler and tests cannot.";
        return result;
    }

    private const string Waiting =
        "Seconds to wait before answering that the job is still running, 0 to 300. Defaults to 45. Then ask job_wait.";

    private static OperationResult DescribeBuild(BuildOutcome outcome, IReadOnlyList<ContentProblem> content)
    {
        var errors = outcome.Diagnostics.Where(diagnostic => diagnostic.IsError).ToArray();
        var warnings = outcome.Diagnostics.Where(diagnostic => !diagnostic.IsError).ToArray();
        var succeeded = outcome.Succeeded && content.Count == 0;
        var summary = (outcome.Succeeded ? "The game compiles" : $"The game does not compile: {Count(errors.Length, "error")}")
            + (content.Count > 0 ? $"; {Count(content.Count, "content problem")}." : ".");

        return OperationResult.Of(summary, new
        {
            succeeded,
            errors = errors.Length > 0 ? errors.Take(MaxDiagnostics) : null,
            errorsNotShown = NotShown(errors.Length, MaxDiagnostics),
            warnings = warnings.Length > 0 ? warnings.Take(MaxDiagnostics) : null,
            warningsNotShown = NotShown(warnings.Length, MaxDiagnostics),
            contentProblems = content.Count > 0 ? content.Take(MaxDiagnostics) : null,
            contentProblemsNotShown = NotShown(content.Count, MaxDiagnostics),
            outcome.Seconds
        });
    }

    private static OperationResult DescribePlay(OpenProject project, string what, PlayResponse response, string? recordedHash)
    {
        var state = response.State!;
        var summary = $"{what}: tick {state["tick"]}, {state["entityCounts"]!.AsObject().Sum(tag => tag.Value!.GetValue<int>())} entities"
            + (state["fault"] is { } fault ? $". It faulted: {fault["message"]}"
                : state["problem"] is { } problem ? $". {problem}" : ".");

        var changed = project.Player.ChangedSinceBuild();
        if (changed.Count > 0)
            summary += " The project has changed since this game was built; play_start builds and plays it as it is now.";

        var data = new JsonObject { ["succeeded"] = state["healthy"]!.GetValue<bool>() };
        if (recordedHash != null)
            data["matchesRecording"] = state["stateHash"]!.GetValue<string>() == recordedHash;
        foreach (var (name, value) in state.ToArray())
        {
            state.Remove(name);
            if (name != "healthy")
                data[name] = value;
        }

        if (project.Player.Saves is { } saves)
            data["saves"] = saves;
        if (changed.Count > 0)
            data["changedSinceBuild"] = new JsonArray([.. changed.Select(file => JsonValue.Create(file))]);

        if (response.Images.Length > 0)
        {
            project.Player.WasSeen = true;
            ChangeJournal.Replace(project.State.LastPicture, response.Images[^1].Png);
            data["screenshots"] = JsonSerializer.SerializeToNode(
                response.Images.Select(image => new { image.Tick, looks = PictureInWords.Of(image.Png) }), OperationJson.Options);
        }

        return OperationResult.Of(summary, data,
            [.. response.Images.Select(image => new OperationImage($"Tick {image.Tick}", image.Png, "image/png"))]);
    }

    private static PlayRecording Recorded(OpenProject project, string recording, object? alsoGiven, PlayStep[] steps)
    {
        if (alsoGiven != null)
            throw new OperationException("A recording already says what to play. Leave out scene, level, seed, tickRate, width and height.");

        var recorded = recording == "last"
            ? project.Player.ReadLastRecording()
            : GamePlayer.ParseRecording(File.ReadAllText(FileOperations.Existing(project, recording)));

        // A recording is a file anyone can write, so what it names is checked like any argument.
        if (recorded.Level != null)
            recorded = recorded with { Level = LevelPath(project, recorded.Level) };

        // With more to play, it is no longer expected to end where the recording did.
        return steps.Length == 0 ? recorded : recorded with { Steps = [.. recorded.Steps, .. steps], StateHash = null };
    }

    // Levels are found beside the built game, where the project's own folder is not part of the path.
    private static string LevelPath(OpenProject project, string level)
    {
        if (level.StartsWith('/') || Path.IsPathRooted(level) || level.Split('/', '\\').Contains(".."))
            project.Files.ResolveForReading(level);

        var name = level.StartsWith(project.Game.RelativeFolder, StringComparison.Ordinal) ? level[project.Game.RelativeFolder.Length..] : level;
        if (!name.Contains('/'))
            name = "levels/" + (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name : name + ".json");

        FileOperations.Existing(project, project.Game.RelativeFolder + name);
        return name;
    }

    private static int? NotShown(int all, int shown) => all > shown ? all - shown : null;

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}
