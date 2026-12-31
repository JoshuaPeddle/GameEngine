using System.Diagnostics;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Operations.Workspace;

public sealed record ProcessOutcome(int ExitCode, IReadOnlyList<string> Output, TimeSpan Duration)
{
    public string Tail(int lines) => string.Join('\n', Output.Where(line => line.Trim().Length > 0).TakeLast(lines));
}

public static class ProcessRunner
{
    private const int MaxLines = 4000;
    private const int MaxLineLength = 2000;

    // What a build or a game may know about its surroundings: where things are, which language
    // and which proxy. Everything else stays here, because a list of names that look secret is
    // never complete, and the client that started us may hold any credential there is.
    private static readonly string[] Allowed =
    [
        "PATH", "HOME", "USER", "LOGNAME", "SHELL", "TMPDIR", "TMP", "TEMP", "LANG", "LANGUAGE", "TZ",
        "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME", "XDG_RUNTIME_DIR",
        "SystemRoot", "SystemDrive", "windir", "ComSpec", "PATHEXT", "OS", "USERNAME", "USERPROFILE", "HOMEDRIVE", "HOMEPATH",
        "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles",
        "CommonProgramFiles(x86)", "CommonProgramW6432", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE",
        "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64", "DOTNET_CLI_HOME", "DOTNET_SYSTEM_GLOBALIZATION_INVARIANT",
        "NUGET_PACKAGES", "NUGET_HTTP_CACHE_PATH", "NUGET_SCRATCH",
        "JAVA_HOME", "ANDROID_HOME", "ANDROID_SDK_ROOT", "DEVELOPER_DIR",
        "SSL_CERT_FILE", "SSL_CERT_DIR", "LD_LIBRARY_PATH", "FONTCONFIG_FILE", "FONTCONFIG_PATH"
    ];

    // An address may carry a name and password; one that does is not passed on.
    private static readonly string[] Proxies = ["HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY"];

    public static string DotNet { get; } = FindDotNet();

    private static bool MayPass(string name, string? value) =>
        Allowed.Contains(name, StringComparer.OrdinalIgnoreCase)
        || name.StartsWith("LC_", StringComparison.Ordinal)
        || (Proxies.Contains(name, StringComparer.OrdinalIgnoreCase) && value?.Contains('@') != true);

    /// <summary>
    /// A program that ends when this process does, however that happens. Keep its standard input
    /// open for as long as it should live.
    /// </summary>
    public static ProcessStartInfo Prepare(string program, IEnumerable<string> arguments, string folder) =>
        PrepareUnsupervised(DotNet, [typeof(Supervisor).Assembly.Location, Supervisor.Argument, program, .. arguments], folder);

    /// <summary>For a program that watches its own standard input, as the play worker does.</summary>
    public static ProcessStartInfo PrepareUnsupervised(string program, IEnumerable<string> arguments, string folder)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        foreach (var name in start.Environment.Keys.ToArray())
        {
            if (!MayPass(name, start.Environment[name]))
                start.Environment.Remove(name);
        }

        start.Environment["PATH"] = WithDotNet(start.Environment.TryGetValue("PATH", out var path) ? path : null, DotNet);
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        return start;
    }

    public static async Task<ProcessOutcome> RunAsync(
        string program,
        IEnumerable<string> arguments,
        string folder,
        TimeSpan timeout,
        CancellationToken cancellation,
        Action<string>? onLine = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = Prepare(program, arguments, folder);
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
            start.Environment[name] = value;

        var output = new Queue<string>();
        void Collect(string? line)
        {
            if (line == null)
                return;

            var kept = Shortened.To(line, MaxLineLength);
            lock (output)
            {
                output.Enqueue(kept);
                if (output.Count > MaxLines)
                    output.Dequeue();
            }

            onLine?.Invoke(kept);
        }

        var clock = Stopwatch.StartNew();
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, line) => Collect(line.Data);
        process.ErrorDataReceived += (_, line) => Collect(line.Data);

        process.Start();

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            cancellation.ThrowIfCancellationRequested();
            throw new OperationException(
                $"'{Path.GetFileNameWithoutExtension(program)} {arguments.FirstOrDefault()}' was stopped after {timeout.TotalSeconds:0} seconds.");
        }

        lock (output)
        {
            if (process.ExitCode == Supervisor.CannotStartCode && output.Contains(Supervisor.CannotStart))
                throw new OperationException($"'{program}' could not be started. Is it installed and on the PATH? The doctor operation reports what is missing.");

            return new ProcessOutcome(process.ExitCode, [.. output], clock.Elapsed);
        }
    }

    /// <summary>
    /// Ends a program started here. Closing its input is the request that takes everything it
    /// started with it; what does not answer that is stopped the hard way.
    /// </summary>
    public static void Kill(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception problem) when (problem is InvalidOperationException or IOException)
        {
        }

        try
        {
            if (process.WaitForExit(3000))
                return;

            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (Exception problem) when (problem is InvalidOperationException or AggregateException)
        {
        }
    }

    private static string FindDotNet()
    {
        var file = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.ProcessPath is { } self && Path.GetFileName(self) == file)
            return self;

        // An app that was opened from the Dock or a menu starts its programs without the PATH of a terminal.
        // This one runs on .NET all the same, from shared/Microsoft.NETCore.App/<version> of an installation.
        var installation = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        return FindDotNet(file, Environment.GetEnvironmentVariable("DOTNET_ROOT"), Environment.GetEnvironmentVariable("PATH"), installation);
    }

    internal static string FindDotNet(string file, string? root, string? path, string installation)
    {
        string[] folders = [root ?? string.Empty, .. (path ?? string.Empty).Split(Path.PathSeparator), installation];
        return folders.Where(folder => folder.Length > 0).Select(folder => Path.Combine(folder, file)).FirstOrDefault(File.Exists) ?? "dotnet";
    }

    // Builds start dotnet by its name too.
    internal static string? WithDotNet(string? path, string dotnet)
    {
        if (Path.GetDirectoryName(dotnet) is not { Length: > 0 } folder)
            return path;

        var folders = (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return folders.Any(there => File.Exists(Path.Combine(there, Path.GetFileName(dotnet)))) ? path : string.Join(Path.PathSeparator, [.. folders, folder]);
    }
}
