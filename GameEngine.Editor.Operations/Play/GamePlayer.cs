using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using GameEngine.Core;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Operations.Play;

// How to start a game and what was done to it. Running the same recording again gives the
// same game, as long as the scene takes its randomness from the seed.
public sealed record PlayRecording
{
    public string? Scene { get; init; }
    public string? Level { get; init; }
    public int? Seed { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public int TickRate { get; init; } = 60;
    public PlayStep[] Steps { get; init; } = [];
    public string? StateHash { get; init; }
}

// The running game, which is a separate process. Scene code that never returns costs its own
// process and one clear message, not this session.
public sealed class GamePlayer(OpenProject project) : IAsyncDisposable
{
    public const int MaxTicksPerCall = 36_000;
    private const string MemoryLimit = "0x80000000";

    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly OwnSaves _saves = new(project, "play");
    private Running? _running;

    private sealed record Running(
        Process Process, string BuildFolder, BlockingCollection<PlayResponse> Answers, ConcurrentQueue<string> Noise)
    {
        public int LastId { get; set; }

        public required PlayRecording Recording { get; set; }

        public SourceState? Sources { get; init; }

        public PlaySaves Saves { get; init; }
    }

    /// <summary>Whether this session has seen a picture of the game.</summary>
    public bool WasSeen { get; set; }

    /// <summary>Whether it was told that it has not.</summary>
    public bool WasAskedToLook { get; set; }

    /// <summary>Whether this session was reminded to play the game to its end.</summary>
    public bool WasAskedToFinish { get; set; }

    /// <summary>Where the running game saves.</summary>
    public string? Saves => _running is { } running ? _saves.Say(running.Saves) : null;

    public PlayRecording? Recording => _running?.Recording;

    /// <summary>Files of the project that are no longer what the running game was built from.</summary>
    public IReadOnlyList<string> ChangedSinceBuild() =>
        _running?.Sources is { } built ? SourceState.Of(project).ChangedSince(built) : [];

    private string LastRecordingFile => Path.Combine(project.State.Folder, "last-play.json");

    public bool IsUsing(string buildFolder) => _running?.BuildFolder == buildFolder;

    public PlayRecording ReadLastRecording() => File.Exists(LastRecordingFile)
        ? ParseRecording(File.ReadAllText(LastRecordingFile))
        : throw new OperationException("Nothing has been played in this project yet, so there is no last recording.");

    public static PlayRecording ParseRecording(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<PlayRecording>(json, OperationJson.Options)
                ?? throw new OperationException("The recording is empty.");
        }
        catch (JsonException problem)
        {
            throw new OperationException($"That is not a recording made by play_save: {problem.Message}");
        }
    }

    public async Task<PlayResponse> StartAsync(
        string assembly, PlayRecording recording, PlayView view, bool screenshot, TimeSpan timeout, CancellationToken cancellation,
        SourceState? sources = null, PlaySaves saves = PlaySaves.Fresh)
    {
        Check(recording);
        Check(recording.Steps, view);

        await _turn.WaitAsync(cancellation);
        try
        {
            StopProcess();
            _running = Launch(assembly, recording, sources, saves);
            return await AskAsync(new PlayRequest
            {
                Id = 0,
                Operation = PlayRequest.Start,
                Scene = recording.Scene,
                Level = recording.Level,
                Seed = recording.Seed,
                Width = recording.Width,
                Height = recording.Height,
                TickRate = recording.TickRate,
                Steps = recording.Steps,
                View = view,
                FinalScreenshot = screenshot,
                RealSaves = saves == PlaySaves.Real
            }, timeout, stopOnError: true, cancellation);
        }
        finally
        {
            _turn.Release();
        }
    }

    public async Task<PlayResponse> AdvanceAsync(
        PlayStep[] steps, PlayView view, bool screenshot, TimeSpan timeout, CancellationToken cancellation)
    {
        Check(steps, view);
        await _turn.WaitAsync(cancellation);
        try
        {
            if (_running == null)
                throw new OperationException("No game is running. Start one with play_start.");

            var response = await AskAsync(new PlayRequest
            {
                Id = 0,
                Operation = PlayRequest.Advance,
                Steps = steps,
                View = view,
                FinalScreenshot = screenshot
            }, timeout, stopOnError: false, cancellation);

            _running.Recording = _running.Recording with { Steps = [.. _running.Recording.Steps, .. steps] };
            return response;
        }
        finally
        {
            _turn.Release();
        }
    }

    public async Task<bool> StopAsync()
    {
        await _turn.WaitAsync();
        try
        {
            var wasRunning = _running != null;
            StopProcess();
            return wasRunning;
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>Refuses what no build is needed to see is wrong.</summary>
    public void Check(PlayRecording recording)
    {
        if (recording.TickRate is < 10 or > 240)
            throw new OperationException($"tickRate must be from 10 to 240 ticks a second, but was {recording.TickRate}.");
        if (recording.Width is < 16 or > 8192 || recording.Height is < 16 or > 8192)
            throw new OperationException($"width and height must be from 16 to 8192, but were {recording.Width} and {recording.Height}.");
        if (recording is { Scene: not null, Level: not null })
            throw new OperationException("Give a scene or a level to play, not both.");
    }

    private static void Check(PlayStep[] steps, PlayView view)
    {
        var keys = Enum.GetNames<GeKeys>();
        long total = 0;

        for (var index = 0; index < steps.Length; index++)
        {
            var step = steps[index];
            var where = $"steps[{index}]";

            if (step.Ticks is < 1 or > MaxTicksPerCall)
                throw new OperationException($"{where}.ticks must be from 1 to {MaxTicksPerCall}, but was {step.Ticks}.");
            if (step is { Tap: not null, Drag: not null })
                throw new OperationException($"{where} has both a tap and a drag. Use one step for each.");

            foreach (var key in step.Hold ?? [])
            {
                if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase))
                    throw new OperationException($"{where}.hold has unknown key '{key}'. Keys the engine knows: {string.Join(", ", keys)}.");
            }

            total += step.Ticks ?? 10;
        }

        if (total > MaxTicksPerCall)
            throw new OperationException($"The steps add up to {total} ticks; one call can run at most {MaxTicksPerCall}. Split them over several calls.");
        if (view.Limit is < 0 or > 200)
            throw new OperationException($"view.limit must be from 0 to 200, but was {view.Limit}.");
        if (view.ImageSize is < 64 or > 1600)
            throw new OperationException($"view.imageSize must be from 64 to 1600 pixels, but was {view.ImageSize}.");
    }

    private Running Launch(string assembly, PlayRecording recording, SourceState? sources, PlaySaves saves)
    {
        var worker = typeof(PlayRequest).Assembly.Location;
        var start = ProcessRunner.PrepareUnsupervised(ProcessRunner.DotNet,
            [worker, assembly, string.Join(Path.PathSeparator, project.Builder.PackageFolders())], Path.GetDirectoryName(assembly)!);
        foreach (var (name, value) in project.PassedEnvironment)
            start.Environment[name] = value;
        start.Environment["DOTNET_GCHeapHardLimit"] = MemoryLimit;
        if (saves != PlaySaves.Real)
        {
            foreach (var (name, value) in _saves.Prepare(keep: saves == PlaySaves.Keep))
                start.Environment[name] = value;
        }

        var process = Process.Start(start) ?? throw new OperationException("The game process could not be started.");
        var running = new Running(process, Path.GetDirectoryName(assembly)!, [], new ConcurrentQueue<string>()) { Recording = recording, Sources = sources, Saves = saves };

        process.ErrorDataReceived += (_, line) => Remember(running, line.Data);
        process.BeginErrorReadLine();

        _ = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync() is { } line)
                {
                    if (line.StartsWith(PlayJson.LinePrefix, StringComparison.Ordinal))
                        running.Answers.Add(JsonSerializer.Deserialize(line[PlayJson.LinePrefix.Length..], PlayJson.Default.PlayResponse)!);
                    else
                        Remember(running, line);
                }
            }
            finally
            {
                running.Answers.CompleteAdding();
            }
        });

        return running;
    }

    private static void Remember(Running running, string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;

        running.Noise.Enqueue(Shortened.To(line, 300));
        while (running.Noise.Count > 20)
            running.Noise.TryDequeue(out _);
    }

    private async Task<PlayResponse> AskAsync(PlayRequest request, TimeSpan timeout, bool stopOnError, CancellationToken cancellation)
    {
        var running = _running!;
        request = request with { Id = ++running.LastId };

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);

        PlayResponse? response;
        try
        {
            await running.Process.StandardInput.WriteLineAsync(
                JsonSerializer.Serialize(request, PlayJson.Default.PlayRequest).AsMemory(), deadline.Token);
            await running.Process.StandardInput.FlushAsync(deadline.Token);
            response = await Task.Run(() => running.Answers.TryTake(out var answer, Timeout.Infinite, deadline.Token) ? answer : null, deadline.Token);
        }
        catch (OperationCanceledException)
        {
            StopProcess();
            cancellation.ThrowIfCancellationRequested();
            throw new OperationException(
                $"The game did not finish its ticks within {timeout.TotalSeconds:0} seconds and was stopped. "
                + "Look for a loop in the scene that never ends, or ask for fewer ticks at a time.");
        }
        catch (IOException)
        {
            response = null;
        }

        if (response == null)
        {
            var noise = string.Join('\n', running.Noise);
            running.Process.WaitForExit(2000);
            var code = running.Process.HasExited ? running.Process.ExitCode.ToString() : "unknown";
            StopProcess();
            throw new OperationException(
                $"The game process ended by itself (exit code {code}). That happens when scene code overflows the stack, "
                + $"runs out of its 2 GB of memory or calls Environment.Exit.{(noise.Length > 0 ? "\n" + noise : string.Empty)}");
        }

        if (response.Error != null)
        {
            if (stopOnError)
                StopProcess();
            throw new OperationException(response.Error);
        }

        return response;
    }

    public void RememberRecording()
    {
        if (_running != null)
            ChangeJournal.Replace(LastRecordingFile, JsonSerializer.SerializeToUtf8Bytes(_running.Recording, OperationJson.Options));
    }

    private void StopProcess()
    {
        if (_running == null)
            return;

        ProcessRunner.Kill(_running.Process);
        _running.Process.Dispose();
        _running = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
