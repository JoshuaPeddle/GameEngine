using System.Collections.Concurrent;
using GameEngine.Editor.Operations.Building;
using GameEngine.Editor.Operations.Play;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Projects;

public sealed class OpenProject : IAsyncDisposable
{
    private readonly FileStream _sessionLock;

    public OpenProject(string folder, string stateFolder, string sessionId)
    {
        Files = new ConfinedFolder(folder);
        Game = GameProject.Find(Files);
        State = new ProjectState(stateFolder, Files.Root);
        Journal = new ChangeJournal(Files, State);
        Activity = new ActivityLog(State, sessionId);

        DeleteAbandonedSessions();
        SessionFolder = Path.Combine(State.Sessions, sessionId + "-" + Guid.NewGuid().ToString("n")[..4]);
        Directory.CreateDirectory(SessionFolder);
        _sessionLock = new FileStream(LockPath(SessionFolder), FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        Builder = new GameBuilder(this);
        Player = new GamePlayer(this);
    }

    public ConfinedFolder Files { get; }

    public GameProject Game { get; private set; }

    public ProjectState State { get; }

    public ChangeJournal Journal { get; }

    /// <summary>The revision of each file that this session last saw, by full path.</summary>
    public ConcurrentDictionary<string, string> SeenRevisions { get; } = new();

    public ActivityLog Activity { get; }

    public GameBuilder Builder { get; }

    public GamePlayer Player { get; }

    /// <summary>Build output and test results of this session only. Deleted when it ends.</summary>
    public string SessionFolder { get; }

    /// <summary>Looks at the project again, because heads and tests may have been added or removed.</summary>
    public GameProject Refresh() => Game = GameProject.Find(Files);

    private static string LockPath(string session) => Path.Combine(session, "in-use.lock");

    private void DeleteAbandonedSessions()
    {
        if (!Directory.Exists(State.Sessions))
            return;

        foreach (var session in Directory.EnumerateDirectories(State.Sessions))
        {
            try
            {
                if (File.Exists(LockPath(session)))
                    new FileStream(LockPath(session), FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
                Directory.Delete(session, recursive: true);
            }
            catch (IOException)
            {
                // Still in use by a live session.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Player.DisposeAsync();
        _sessionLock.Dispose();
        try
        {
            Directory.Delete(SessionFolder, recursive: true);
        }
        catch (IOException)
        {
            // The next session to open this project clears it.
        }
    }
}
