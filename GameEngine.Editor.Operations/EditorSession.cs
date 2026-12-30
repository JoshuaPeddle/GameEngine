using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations;

public sealed record EditorSessionOptions
{
    /// <summary>The folder that holds the user's games. Nothing outside it is read or written on request.</summary>
    public required string ProjectsFolder { get; init; }

    /// <summary>Extra folders that files may be imported from, never written to.</summary>
    public string[] ImportFolders { get; init; } = [];

    /// <summary>The only environment variables that a caller may name as holding a signing key or password.</summary>
    public string[] SigningVariables { get; init; } = [];

    /// <summary>Environment variables to share with builds, tests and running games, which otherwise see only the usual ones.</summary>
    public string[] PassEnvironment { get; init; } = [];

    /// <summary>Engine NuGet packages that new projects are given. Defaults to the ones shipped beside this library.</summary>
    public string? EnginePackages { get; init; }

    public string StateFolder { get; init; } = ProjectState.DefaultFolder();
}

// Everything one client is doing: which project it has open, its running jobs and its running
// game. Nothing here is shared between sessions except files, so any number can run at once.
public sealed class EditorSession : IAsyncDisposable
{
    private OpenProject? _current;

    public EditorSession(EditorSessionOptions options)
    {
        Options = options;
        Projects = new ConfinedFolder(options.ProjectsFolder);

        if (Projects.Root == Path.GetPathRoot(Projects.Root)
            || Projects.Root == Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
            throw new OperationException(
                $"'{options.ProjectsFolder}' is too broad to be the projects folder. Choose a folder that holds only games.");

        if (options.SigningVariables.Intersect(options.PassEnvironment).FirstOrDefault() is { } both)
            throw new OperationException($"{both} is declared for signing and also shared with builds, which must not see it. Choose one.");

        Secrets = new Secrets(options.SigningVariables);
        Jobs = new JobBoard(Secrets);
        Packages = EnginePackages.Find(options.EnginePackages);
        _ = Task.Run(() => SessionFolders.DeleteAbandoned(options.StateFolder));
    }

    public string Id { get; } = Guid.NewGuid().ToString("n")[..8];

    public EditorSessionOptions Options { get; }

    public ConfinedFolder Projects { get; }

    public EnginePackages? Packages { get; }

    public Secrets Secrets { get; }

    public JobBoard Jobs { get; }

    public OpenProject? Current => _current;

    public OpenProject Require() => _current ?? throw new OperationException(
        "No project is open. Open one with project_open, or make one with project_create. "
        + $"Projects here: {GameProject.ListNames(Projects)}.");

    public async Task<OpenProject> OpenAsync(string name)
    {
        var folder = name == "." ? Projects.Root : Projects.ResolveForReading(name);
        if (!Directory.Exists(folder))
            throw new OperationException($"There is no project '{name}'. Projects here: {GameProject.ListNames(Projects)}.");

        RequireIdle();
        var opened = new OpenProject(folder, Options.StateFolder, Id, Options.PassEnvironment);
        if (_current != null)
            await _current.DisposeAsync();

        return _current = opened;
    }

    /// <summary>Refuses to go on while a job works on files of the project that would be closed under it.</summary>
    public void RequireIdle()
    {
        if (_current != null && Jobs.Running is { } job)
            throw new OperationException($"Job {job.Id} ({job.Title}) is still running in the open project. Wait for it with job_wait, or stop it with job_cancel.");
    }

    public async ValueTask DisposeAsync()
    {
        await Jobs.DisposeAsync();
        if (_current != null)
            await _current.DisposeAsync();
    }
}
