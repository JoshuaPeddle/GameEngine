using System.Text.Json;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Building;

public sealed record BuildOutcome(bool Succeeded, IReadOnlyList<BuildDiagnostic> Diagnostics, string? Assembly, double Seconds);

// Compiles the game library with the same dotnet build that ships it, so a scene that runs
// here is one that compiles there: same analyzers, same warnings as errors, same content.
public sealed class GameBuilder(OpenProject project)
{
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LockPatience = TimeSpan.FromMinutes(5);

    private int _builds;

    public async Task<BuildOutcome> BuildAsync(JobBoard.Progress progress, CancellationToken cancellation)
    {
        // Every build gets a fresh folder: a running game keeps its files, and a level that
        // was deleted from the project cannot linger in the output.
        var output = Path.Combine(project.SessionFolder, $"build-{Interlocked.Increment(ref _builds)}");
        DeleteOlderBuilds(output);

        using var held = await project.State.LockAsync("build", LockPatience, cancellation);
        progress.Latest = "Compiling the game.";

        var outcome = await ProcessRunner.RunAsync(ProcessRunner.DotNet,
            ["build", project.Game.ProjectFile, "-c", "Debug", "-o", output, "-nologo", "-v", "quiet", "-clp:NoSummary"],
            project.Files.Root, Patience, cancellation, line => progress.Latest = line, project.PassedEnvironment);

        var found = BuildDiagnostic.Parse(outcome.Output, project.Files);
        var elsewhere = found.Where(diagnostic => !diagnostic.IsError && diagnostic.File?.StartsWith(project.Game.RelativeFolder, StringComparison.Ordinal) != true);
        IReadOnlyList<BuildDiagnostic> diagnostics =
            [.. found.Where(diagnostic => diagnostic.IsError), .. KeptWarnings.In(project, project.Game.Folder, found), .. elsewhere];
        var assembly = Path.Combine(output, project.Game.AssemblyName + ".dll");
        var succeeded = outcome.ExitCode == 0 && File.Exists(assembly);

        if (!succeeded && !diagnostics.Any(diagnostic => diagnostic.IsError))
            diagnostics = [.. diagnostics, new BuildDiagnostic("error", "BUILD", $"dotnet build failed without a diagnostic: {outcome.Tail(10)}")];

        BuildMemory.Keep(project, BuildMemory.Game, succeeded, diagnostics);
        return new BuildOutcome(succeeded, diagnostics, succeeded ? assembly : null, Math.Round(outcome.Duration.TotalSeconds, 1));
    }

    /// <summary>Where NuGet unpacked what the game was restored with.</summary>
    public IReadOnlyList<string> PackageFolders()
    {
        var assets = Path.Combine(project.Game.Folder, "obj", "project.assets.json");
        if (!File.Exists(assets))
            return [];

        using var document = JsonDocument.Parse(File.ReadAllText(assets));
        return document.RootElement.TryGetProperty("packageFolders", out var folders)
            ? [.. folders.EnumerateObject().Select(folder => folder.Name)]
            : [];
    }

    private void DeleteOlderBuilds(string keep)
    {
        foreach (var old in Directory.EnumerateDirectories(project.SessionFolder, "build-*"))
        {
            if (old == keep || project.Player.IsUsing(old))
                continue;

            try
            {
                Directory.Delete(old, recursive: true);
            }
            catch (IOException)
            {
                // Windows keeps a file of a process that is still closing; the next build tries again.
            }
        }
    }
}
