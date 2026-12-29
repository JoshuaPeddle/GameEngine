using System.Net;
using System.Net.Sockets;
using GameEngine.Editor.Operations.Workspace;
using SkiaSharp;

namespace GameEngine.Editor.Operations.Building;

public sealed record DoctorCheck(string Name, bool Ok, string Detail, string? NeededFor = null, string? Fix = null);

// What this machine can do and how to close the gaps, found by trying things and never by
// guessing from the operating system.
public static class Doctor
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(30);

    public static async Task<IReadOnlyList<DoctorCheck>> RunAsync(EditorSession session, CancellationToken cancellation)
    {
        var checks = new List<DoctorCheck>
        {
            await SdkAsync(cancellation),
            Packages(session),
            Writable(session.Options.StateFolder),
            Disk(session.Projects.Root),
            Rendering(),
            Fonts(),
            LoopbackSockets(),
            await NuGetAsync(cancellation)
        };

        var workloads = await WorkloadsAsync(cancellation);
        checks.Add(Workload(workloads, "wasm-tools", "browser packages", required: false));
        checks.Add(Workload(workloads, "android", "Android packages", required: true));
        checks.Add(await JavaAsync(cancellation));
        checks.Add(AndroidSdk());
        checks.Add(Workload(workloads, "ios", "iOS packages", required: true));
        checks.Add(await XcodeAsync(cancellation));
        return checks;
    }

    private static async Task<DoctorCheck> SdkAsync(CancellationToken cancellation)
    {
        const string name = "dotnet-sdk";
        const string use = "everything";
        const string fix = "Install the .NET 10 SDK from https://dotnet.microsoft.com/download.";
        try
        {
            var outcome = await ProcessRunner.RunAsync(ProcessRunner.DotNet, ["--list-sdks"], Path.GetTempPath(), Quick, cancellation);
            var versions = outcome.Output.Select(line => line.Split(' ')[0]).Where(line => line.Length > 0).ToArray();
            return versions.Any(version => version.StartsWith("10.", StringComparison.Ordinal))
                ? new DoctorCheck(name, true, $"Found {string.Join(", ", versions)}.", use)
                : new DoctorCheck(name, false, versions.Length == 0 ? "No SDK found, only a runtime." : $"Found only {string.Join(", ", versions)}.", use, fix);
        }
        catch (OperationException problem)
        {
            return new DoctorCheck(name, false, problem.Message, use, fix);
        }
    }

    private static DoctorCheck Packages(EditorSession session) => session.Packages is { } packages
        ? new DoctorCheck("engine-packages", true, $"Engine {packages.Version}, copied into each new project.", "making projects")
        : new DoctorCheck("engine-packages", false, "The engine's NuGet packages were not found beside this server.", "making projects",
            "Install the server with 'dotnet publish GameEngine.Editor.Mcp', which includes them, or point --engine-packages at a folder that has them.");

    private static DoctorCheck Writable(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, $".probe-{Guid.NewGuid():n}");
            File.WriteAllText(probe, string.Empty);
            File.Delete(probe);
            return new DoctorCheck("state-folder", true, "Undo history and build output can be stored.", "undo, building and playing");
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return new DoctorCheck("state-folder", false, $"Cannot write to it: {problem.Message}", "undo, building and playing",
                $"Set {Workspace.ProjectState.FolderVariable} or --state to a folder this user can write to.");
        }
    }

    private static DoctorCheck Disk(string folder)
    {
        const long enough = 5L * 1024 * 1024 * 1024;
        var free = new DriveInfo(folder).AvailableFreeSpace;
        return new DoctorCheck("disk-space", free >= enough, $"{free / (1024.0 * 1024 * 1024):0.0} GB free.", "release packages",
            free >= enough ? null : "Free at least 5 GB; Android and iOS builds need the most.");
    }

    private static DoctorCheck Rendering()
    {
        const string use = "screenshots, assets and tests";
        try
        {
            using var surface = SKSurface.Create(new SKImageInfo(8, 8));
            surface.Canvas.Clear(SKColors.Red);
            using var image = surface.Snapshot();
            using var pixels = image.PeekPixels();
            return pixels.GetPixelColor(4, 4) == SKColors.Red
                ? new DoctorCheck("rendering", true, "Draws in software; no display or GPU is needed.", use)
                : new DoctorCheck("rendering", false, "Drawing gave the wrong colour.", use);
        }
        catch (Exception problem) when (problem is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException)
        {
            return new DoctorCheck("rendering", false, $"Skia did not load: {problem.GetBaseException().Message}", use,
                OperatingSystem.IsLinux() ? "Install libfontconfig1 (Debian and Ubuntu: apt-get install libfontconfig1)." : null);
        }
    }

    private static DoctorCheck Fonts()
    {
        const string use = "text in screenshots";
        try
        {
            using var font = new SKFont(SKTypeface.Default);
            return font.ContainsGlyph('A')
                ? new DoctorCheck("fonts", true, $"Text draws with {SKTypeface.Default.FamilyName}.", use)
                : new DoctorCheck("fonts", false, "No font is installed, so text in a game is invisible in screenshots.", use,
                    "Install any font (Debian and Ubuntu: apt-get install fonts-dejavu-core).");
        }
        catch (Exception problem) when (problem is DllNotFoundException or TypeInitializationException)
        {
            return new DoctorCheck("fonts", false, "Not checked, because rendering does not work.", use);
        }
    }

    private static DoctorCheck LoopbackSockets()
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return new DoctorCheck("loopback-sockets", true, "Available.", "tests_run, because dotnet test talks to its own test process over one");
        }
        catch (SocketException problem)
        {
            return new DoctorCheck("loopback-sockets", false, problem.Message, "tests_run, because dotnet test talks to its own test process over one",
                "Allow connections to 127.0.0.1 in the sandbox. Everything except tests_run works without them.");
        }
    }

    private static async Task<DoctorCheck> NuGetAsync(CancellationToken cancellation)
    {
        const string use = "the first build of a project, and packages not used on this machine before";
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            using var response = await client.GetAsync("https://api.nuget.org/v3/index.json", HttpCompletionOption.ResponseHeadersRead, cancellation);
            return new DoctorCheck("nuget.org", response.IsSuccessStatusCode, $"Answered {(int)response.StatusCode}.", use);
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException && !cancellation.IsCancellationRequested)
        {
            return new DoctorCheck("nuget.org", false, "Not reachable from here.", use,
                "Build one new project once with a network, for example while making the container image. Its packages are then cached and later builds work offline.");
        }
    }

    private static async Task<string> WorkloadsAsync(CancellationToken cancellation)
    {
        try
        {
            return string.Join('\n', (await ProcessRunner.RunAsync(
                ProcessRunner.DotNet, ["workload", "list"], Path.GetTempPath(), Quick, cancellation)).Output);
        }
        catch (OperationException)
        {
            return string.Empty;
        }
    }

    private static DoctorCheck Workload(string installed, string workload, string use, bool required) =>
        installed.Split('\n').Any(line => line.StartsWith(workload + " ", StringComparison.Ordinal))
            ? new DoctorCheck($"workload-{workload}", true, "Installed.", use)
            : new DoctorCheck($"workload-{workload}", false, required ? "Not installed." : "Not installed; packages still build, but run slower.", use,
                workload == "ios" && !OperatingSystem.IsMacOS()
                    ? "iOS builds need a Mac. Use one in CI, such as a macos-latest runner."
                    : $"Run 'dotnet workload install {workload}'.");

    private static async Task<DoctorCheck> JavaAsync(CancellationToken cancellation)
    {
        const string use = "Android packages";
        const string fix = "Install JDK 21, for example Microsoft OpenJDK, and set JAVA_HOME to it.";
        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        var program = string.IsNullOrEmpty(home) ? "java" : Path.Combine(home, "bin", "java");
        try
        {
            var outcome = await ProcessRunner.RunAsync(program, ["-version"], Path.GetTempPath(), Quick, cancellation);
            return outcome.ExitCode == 0
                ? new DoctorCheck("java", true, outcome.Output.FirstOrDefault() ?? "Found.", use)
                : new DoctorCheck("java", false, "No Java runtime is installed.", use, fix);
        }
        catch (OperationException)
        {
            return new DoctorCheck("java", false, "Not found.", use, fix);
        }
    }

    public static string? AndroidSdkFolder()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[]
            {
                Environment.GetEnvironmentVariable("ANDROID_HOME"),
                Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
                Path.Combine(profile, "Library", "Android", "sdk"),
                Path.Combine(profile, "Android", "Sdk")
            }
            .FirstOrDefault(folder => !string.IsNullOrEmpty(folder) && Directory.Exists(Path.Combine(folder, "platforms")));
    }

    private static DoctorCheck AndroidSdk()
    {
        const string use = "Android packages";
        if (AndroidSdkFolder() is not { } folder)
            return new DoctorCheck("android-sdk", false, "Not found.", use, "Install the Android SDK and set ANDROID_HOME to it.");

        var platforms = Directory.EnumerateDirectories(Path.Combine(folder, "platforms")).Select(Path.GetFileName).Order().ToArray();
        return new DoctorCheck("android-sdk", platforms.Length > 0, $"Platforms: {(platforms.Length == 0 ? "none" : string.Join(", ", platforms))}.", use,
            platforms.Length > 0 ? null : "Install a platform with 'sdkmanager \"platforms;android-36\"'.");
    }

    private static async Task<DoctorCheck> XcodeAsync(CancellationToken cancellation)
    {
        const string use = "iOS packages";
        if (!OperatingSystem.IsMacOS())
            return new DoctorCheck("xcode", false, "Xcode only runs on a Mac.", use, "Build iOS in CI on a macos-latest runner.");

        try
        {
            var outcome = await ProcessRunner.RunAsync("xcodebuild", ["-version"], Path.GetTempPath(), Quick, cancellation);
            return outcome.ExitCode == 0
                ? new DoctorCheck("xcode", true, outcome.Output.FirstOrDefault() ?? "Found.", use)
                : new DoctorCheck("xcode", false, "Only the command line tools are installed.", use, "Install Xcode from the App Store and open it once.");
        }
        catch (OperationException)
        {
            return new DoctorCheck("xcode", false, "Not found.", use, "Install Xcode from the App Store and open it once.");
        }
    }
}
