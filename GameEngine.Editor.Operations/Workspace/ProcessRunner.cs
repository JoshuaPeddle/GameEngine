using System.Diagnostics;

namespace GameEngine.Editor.Operations.Workspace;

public sealed record ProcessOutcome(int ExitCode, IReadOnlyList<string> Output, TimeSpan Duration)
{
    public string Tail(int lines) => string.Join('\n', Output.Where(line => line.Trim().Length > 0).TakeLast(lines));
}

public static class ProcessRunner
{
    private const int MaxLines = 4000;
    private const int MaxLineLength = 2000;

    // Game code, tests and build scripts run with this environment, and none of them has any
    // business with the credentials the client that started us may be holding.
    private static readonly string[] SecretWords =
        ["TOKEN", "SECRET", "PASSWORD", "PASSWD", "CREDENTIAL", "APIKEY", "API_KEY", "ACCESS_KEY", "PRIVATE_KEY", "STOREPASS", "KEYPASS"];

    // MSBuild reads every environment variable as a property. These would redirect a restore
    // away from the project's own nuget.config, or point at the SDK of whatever launched us.
    private static readonly string[] BuildOverrides =
        ["RestoreConfigFile", "RestoreSources", "RestoreAdditionalProjectSources", "MSBuildSDKsPath", "MSBuildExtensionsPath",
            "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly", "DOTNET_HOST_PATH", "Configuration", "Platform", "OutputPath",
            "TargetFramework", "RuntimeIdentifier"];

    public static string DotNet { get; } = FindDotNet();

    public static bool IsSecretName(string name) =>
        SecretWords.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));

    public static ProcessStartInfo Prepare(string program, IEnumerable<string> arguments, string folder)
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
            if (IsSecretName(name) || BuildOverrides.Contains(name, StringComparer.OrdinalIgnoreCase))
                start.Environment.Remove(name);
        }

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

            var kept = line.Length <= MaxLineLength ? line : line[..MaxLineLength] + "...";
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

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new OperationException($"'{program}' could not be started. Is it installed and on the PATH? The doctor operation reports what is missing.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.StandardInput.Close();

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
                $"'{Path.GetFileNameWithoutExtension(program)} {start.ArgumentList.FirstOrDefault()}' was stopped after {timeout.TotalSeconds:0} seconds.");
        }

        lock (output)
            return new ProcessOutcome(process.ExitCode, [.. output], clock.Elapsed);
    }

    public static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string FindDotNet()
    {
        var file = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.ProcessPath is { } self && Path.GetFileName(self) == file)
            return self;

        return Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root && File.Exists(Path.Combine(root, file))
            ? Path.Combine(root, file)
            : "dotnet";
    }
}
