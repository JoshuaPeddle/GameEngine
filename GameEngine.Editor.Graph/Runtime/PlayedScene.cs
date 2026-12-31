using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Text.Json;
using GameEngine.Core;
using GameEngine.Editor.Graph.Layout;
using GameEngine.Editor.Graph.Model;
using GameEngine.Editor.Graph.Worker;

namespace GameEngine.Editor.Graph.Runtime;

// A traced game running in another process, with a home folder, a temporary folder and a copy of
// its content that are its own. This keeps its saves away from the player's and keeps a crash or
// an endless loop out of the editor. It is not a security boundary: the game still runs with the
// permissions of whoever pressed Play.
public sealed class PlayedScene : IDisposable
{
    private const string Folders = "scene-logic";
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(30);

    private readonly Process process;
    private readonly string run;
    private readonly TracedScene traced;
    private readonly IReadOnlyList<StateMachine> machines;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<PlayResponse?>> waiting = [];
    private readonly ConcurrentQueue<string> printed = new();
    private readonly int[] counts;
    private int lastId;
    private int disposed;
    private string? sharedPath;
    private MemoryMappedFile? shared;
    private MemoryMappedViewAccessor? view;
    private long?[] watched = [];
    private string[]? mappedKeys;
    private string? playing;

    // How long one step may take before the game counts as stuck.
    public TimeSpan StepLimit { get; set; } = TimeSpan.FromSeconds(5);

    private PlayedScene(TracedScene traced, Process process, string run)
    {
        this.traced = traced;
        this.process = process;
        this.run = run;
        machines = traced.Scene.Logic.Machines;
        counts = new int[traced.Counters];
    }

    public ReadOnlySpan<int> Counts => counts;
    public IReadOnlySet<int> Unmeasured => traced.Unmeasured;
    public int Width { get; private set; }
    public int Height { get; private set; }

    // Why the game is no longer running, in words for the reader. Null while it runs.
    public string? Problem { get; private set; }
    public bool IsOnTracedScene => playing == null || playing == traced.Scene.Logic.FullName;
    public int ProcessId => process.Id;

    // An engine that cannot say which keys the game uses knows none after the arrows.
    public bool Uses(GeKeys key) => mappedKeys?.Contains(key.ToString()) ?? key <= GeKeys.Right;

    // Everything this run can write to without being told a full path.
    public string Folder => run;

    internal static async Task<PlayedScene> StartAsync(TracedScene traced, int width, int height, bool allowRealSaves, CancellationToken cancel)
    {
        string root = Path.Combine(Path.GetTempPath(), Folders);
        SweepAbandoned(root);
        string run = Path.Combine(root, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        PlayedScene? started = null;
        try
        {
            string assembly = await Task.Run(() => traced.WriteTo(Path.Combine(run, "game"), cancel), cancel);
            started = new PlayedScene(traced, Launch(run, assembly), run);
            started.Listen();
            started.Resize(width, height);
            var answer = await started.AskAsync(new PlayRequest
            {
                Id = 0, Operation = PlayRequest.Start, Scene = traced.Scene.Logic.FullName, Watch = started.machines.Select(m => new PlayWatch(m.Holder, m.Member)).ToArray(), Picture = true, AllowRealSaves = allowRealSaves
            }, StartLimit, cancel);
            if (answer == null || started.Problem != null) throw new TraceException(started.Problem ?? "The game did not start.");
            return started;
        }
        catch
        {
            if (started != null) started.Dispose(); else Delete(run);
            throw;
        }
    }

    private static Process Launch(string run, string assembly)
    {
        string home = Path.Combine(run, "home"), temporary = Path.Combine(run, "temp");
        string support = Path.Combine(home, "Library", "Application Support"), roaming = Path.Combine(home, "AppData", "Roaming"), local = Path.Combine(home, "AppData", "Local");
        string data = Path.Combine(home, ".local", "share"), settings = Path.Combine(home, ".config");
        // .NET answers with nothing for a folder that is not there, which is not what a game sees at home.
        foreach (var folder in new[] { temporary, support, roaming, local, data, settings, Path.Combine(home, "Documents"), Path.Combine(home, "Desktop") }) Directory.CreateDirectory(folder);
        var start = new ProcessStartInfo(DotNet())
        {
            WorkingDirectory = Path.GetDirectoryName(assembly)!, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { typeof(PlayRequest).Assembly.Location, assembly, run }
        };
        // Only what a program needs to run: no keys or tokens from the editor's own environment.
        var kept = new[] { "PATH", "LANG", "SystemRoot", "windir", "SystemDrive", "NUMBER_OF_PROCESSORS", "DOTNET_ROOT" }.Select(n => (Name: n, Value: Environment.GetEnvironmentVariable(n))).Where(v => v.Value != null).ToList();
        start.Environment.Clear();
        foreach (var (name, value) in kept) start.Environment[name] = value;
        foreach (var (name, value) in new[]
        {
            ("HOME", home), ("CFFIXED_USER_HOME", home), ("USERPROFILE", home), ("APPDATA", roaming), ("LOCALAPPDATA", local), ("XDG_DATA_HOME", data), ("XDG_CONFIG_HOME", settings), ("XDG_CACHE_HOME", temporary), ("XDG_STATE_HOME", data),
            ("TMPDIR", temporary + Path.DirectorySeparatorChar), ("TEMP", temporary), ("TMP", temporary), ("SCENE_LOGIC_RUN", run), ("DOTNET_NOLOGO", "1"), ("DOTNET_EnableDiagnostics", "0"), ("DOTNET_GCHeapHardLimit", "0x80000000")
        }) start.Environment[name] = value;
        try { return Process.Start(start) ?? throw new TraceException("The game's process could not be started."); }
        catch (System.ComponentModel.Win32Exception missing) { throw new TraceException("Play needs the .NET runtime, and it could not be started: " + missing.Message); }
    }

    private static string DotNet()
    {
        string file = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.ProcessPath is { } self && Path.GetFileName(self) == file) return self;
        string beside = Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", file));
        if (File.Exists(beside)) return beside;
        return Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root && File.Exists(Path.Combine(root, file)) ? Path.Combine(root, file) : file;
    }

    private void Listen()
    {
        _ = Task.Run(async () =>
        {
            try { await PlayOutput.ReadAsync(process.StandardError, null, Remember, null); }
            catch (Exception over) when (over is IOException or InvalidOperationException) { }
        });
        _ = Task.Run(async () =>
        {
            try
            {
                await PlayOutput.ReadAsync(process.StandardOutput, PlayJson.LinePrefix, Remember, text =>
                {
                    try { if (JsonSerializer.Deserialize(text, PlayJson.Default.PlayResponse) is { } answer && waiting.TryRemove(answer.Id, out var asked)) asked.TrySetResult(answer); }
                    // Written by the game, and not an answer.
                    catch (JsonException) { Remember(text); }
                });
            }
            catch (Exception ended) when (ended is IOException or InvalidOperationException) { Remember(ended.Message); }
            finally { ended = true; foreach (var (_, asked) in waiting) asked.TrySetResult(null); }
        });
    }

    private volatile bool ended;
    // The method that overflowed the stack, once .NET has said so.
    private volatile string? overflow;

    private void Remember(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        // .NET's last words when a method calls itself without end: thousands of lines, of which
        // one says it all. A game can print those words too, so they count only when nothing but
        // the list of calls follows, and only once the process has ended.
        if (line.StartsWith("Stack overflow", StringComparison.Ordinal)) overflow = "";
        else if (overflow != null)
        {
            bool isCall = line.StartsWith("   at ", StringComparison.Ordinal);
            if (!isCall && !line.StartsWith("Repeat", StringComparison.Ordinal) && !line.StartsWith("---", StringComparison.Ordinal)) overflow = null;
            else if (isCall && overflow.Length == 0) overflow = line[6..].Split('(')[0];
        }
        printed.Enqueue(line.Length <= PlayOutput.KeptOfALine ? line : line[..PlayOutput.KeptOfALine]);
        while (printed.Count > 20) printed.TryDequeue(out _);
    }

    // The picture the game draws from its next step on.
    public void Resize(int width, int height)
    {
        width = Math.Clamp(width, 1, 4096);
        height = Math.Clamp(height, 1, 4096);
        if (width == Width && height == Height && view != null) return;
        view?.Dispose();
        shared?.Dispose();
        if (sharedPath != null) { try { File.Delete(sharedPath); } catch (IOException) { } }
        (Width, Height) = (width, height);
        sharedPath = Path.Combine(run, $"shared-{Guid.NewGuid():N}");
        long size = SharedLayout.Size(counts.Length, width, height);
        shared = MemoryMappedFile.CreateFromFile(sharedPath, FileMode.CreateNew, null, size);
        view = shared.CreateViewAccessor(0, size);
    }

    // Asks for something and reads what the game shared. Never throws for anything the game does:
    // a game that hangs, crashes or leaves ends up in `Problem`.
    public async Task<PlayResponse?> AskAsync(PlayRequest request, TimeSpan? limit = null, CancellationToken cancel = default)
    {
        if (Problem != null || disposed != 0) return null;
        int id = Interlocked.Increment(ref lastId);
        var asked = new TaskCompletionSource<PlayResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting[id] = asked;
        request = request with { Id = id, Width = Width, Height = Height, Shared = sharedPath };
        PlayResponse? answer;
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, PlayJson.Default.PlayRequest).AsMemory(), cancel);
            await process.StandardInput.FlushAsync(cancel);
            if (ended) asked.TrySetResult(null);
            answer = await asked.Task.WaitAsync(limit ?? StepLimit, cancel);
        }
        catch (TimeoutException)
        {
            Kill();
            Problem = $"The game did not finish within {(limit ?? StepLimit).TotalSeconds:0.#} seconds, so it was stopped. Look for a loop that never ends.";
            return null;
        }
        catch (Exception gone) when (gone is IOException or ObjectDisposedException or InvalidOperationException) { answer = null; }
        finally { waiting.TryRemove(id, out _); }
        if (disposed != 0) return null;
        if (answer == null)
        {
            // How it ended is only known when it ended by itself, which it is about to.
            bool aborted = await EndedByAbort();
            Kill();
            // Its last words can still be on their way.
            for (int i = 0; i < 20 && aborted && overflow is null or ""; i++) await Task.Delay(10, CancellationToken.None);
            string said = string.Join('\n', printed.TakeLast(4));
            Problem = aborted && overflow != null
                ? (overflow.Length > 0 ? $"The game overflowed its stack, because {string.Join('.', overflow.Split('.').TakeLast(2))} calls itself" : "The game overflowed its stack, because a method calls itself") + " without ever stopping."
                : "The game closed by itself. That happens when it calls Environment.Exit, overflows the stack or runs out of memory." + (said.Length > 0 ? "\n" + said : "");
            return null;
        }
        overflow = null;
        foreach (var line in answer.Log) Remember(line);
        if (answer.WouldUseRealFiles) { Kill(); Problem = "Play is off here, because this system would give the game your real saves."; return null; }
        (playing, watched, mappedKeys) = (answer.Scene, answer.Watched, answer.MappedKeys);
        view!.ReadArray(SharedLayout.Header, counts, 0, counts.Length);
        if ((answer.Error ?? answer.Fault) is { } fault) Problem = "The game stopped: " + fault;
        return answer;
    }

    // A stack that overflowed makes .NET abort the process, which its exit code tells. A game that
    // prints the same words and then leaves has another.
    private async Task<bool> EndedByAbort()
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode is 128 + 6 or unchecked((int)0xC00000FD);
        }
        catch (Exception unknown) when (unknown is OperationCanceledException or InvalidOperationException) { return false; }
    }

    // Copies the last picture, as rows of BGRA pixels.
    public unsafe void ReadPicture(nint to, int stride)
    {
        if (view == null) return;
        byte* start = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref start);
        try
        {
            byte* from = start + SharedLayout.Picture(counts.Length);
            for (int y = 0; y < Height; y++) Buffer.MemoryCopy(from + y * Width * 4L, (byte*)to + y * (long)stride, stride, Math.Min(stride, Width * 4L));
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    // The stages the game is in now, as nodes of the stage maps.
    public IReadOnlySet<string>? CurrentStages()
    {
        if (!IsOnTracedScene) return null;
        var current = new HashSet<string>();
        for (int i = 0; i < machines.Count && i < watched.Length; i++)
            if (watched[i] is { } value && machines[i].Values.ToList().IndexOf(value) is >= 0 and var at) current.Add(StateMap.NodeId(machines[i], machines[i].States[at]));
        return current;
    }

    // Ends the game's input, which is what it sees when the editor is gone.
    internal void LetGo() => process.StandardInput.Close();

    private void Kill()
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception already) when (already is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Kill();
        view?.Dispose();
        shared?.Dispose();
        // Waiting for a process to be gone is not something to do on the caller's thread.
        Cleanup = Task.Run(() =>
        {
            try { process.WaitForExit(5000); } catch (InvalidOperationException) { }
            process.Dispose();
            Delete(run);
        });
    }

    // Done when the process is gone and its folder is deleted.
    public Task Cleanup { get; private set; } = Task.CompletedTask;

    private static void Delete(string folder)
    {
        for (int i = 0; i < 5; i++)
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); return; }
            catch (Exception held) when (held is IOException or UnauthorizedAccessException) { Thread.Sleep(100 << i); }
    }

    // An editor that crashed could not clean up after itself.
    private static void SweepAbandoned(string root)
    {
        if (!Directory.Exists(root)) return;
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (!int.TryParse(Path.GetFileName(folder).Split('-')[0], out int owner) || owner == Environment.ProcessId) continue;
            try { using var alive = Process.GetProcessById(owner); }
            catch (ArgumentException) { Delete(folder); }
        }
    }
}
