namespace GameEngine.Editor.Operations.Workspace;

// Builds, test results and half-made packages of one session. A session deletes its own when it
// ends; one that was killed cannot, so each new session clears up after those.
internal static class SessionFolders
{
    private static readonly TimeSpan BeingMade = TimeSpan.FromMinutes(1);

    /// <summary>Held open for as long as the session lives, which is how others know that it does.</summary>
    public static string LockOf(string folder) => Path.Combine(folder, "in-use.lock");

    public static void DeleteAbandoned(string stateFolder)
    {
        var projects = Path.Combine(stateFolder, "projects");
        if (!Directory.Exists(projects))
            return;

        foreach (var project in Directory.EnumerateDirectories(projects))
        {
            try
            {
                ProjectState.DeleteOldResults(project);
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
            }
        }

        foreach (var session in Directory.EnumerateDirectories(projects)
            .Select(project => Path.Combine(project, "sessions")).Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories))
        {
            try
            {
                if (File.Exists(LockOf(session)))
                    new FileStream(LockOf(session), FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose();
                else if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(session) < BeingMade)
                    continue;

                Directory.Delete(session, recursive: true);
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                // A live session, or another one clearing up at the same moment.
            }
        }
    }
}
