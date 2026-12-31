using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Operations.Play;

// The folders a project's game saves in while it is tried out here: one place for playing and one for
// tests, below the state folder. They outlive a session, because each command is a session of its own.
public sealed class OwnSaves(OpenProject project, string purpose)
{
    private const int MostNamed = 3;

    private string Root => Path.Combine(project.State.Folder, purpose);

    public IReadOnlyDictionary<string, string> Prepare(bool keep)
    {
        try
        {
            if (!keep && Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
            return GameFolders.Make(Root);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            throw new OperationException($"The folder the game was to save in could not be made ready, so nothing was started: {problem.Message} "
                + "Another agent may be playing the same project; try again when it has stopped.");
        }
    }

    /// <summary>Set in tests to stand in for a system that decides on the folders itself.</summary>
    internal static bool SystemDecides { get; set; } = OperatingSystem.IsWindows();

    /// <summary>
    /// Where a game saves this time. Where it cannot be kept apart, somebody has to agree to that once for
    /// each project, before anything is started.
    /// </summary>
    public static PlaySaves Choose(OpenProject project, PlaySaves? asked)
    {
        if (!SystemDecides)
            return asked ?? PlaySaves.Fresh;

        var agreed = Path.Combine(project.State.Folder, "real-saves-agreed");
        if (asked == PlaySaves.Real)
            File.WriteAllText(agreed, string.Empty);
        else if (asked != null)
            File.Delete(agreed);
        if (File.Exists(agreed))
            return PlaySaves.Real;

        throw new OperationException("On Windows this game would read and change what its player has really saved, because Windows gives a program no "
            + "folders of its own for that. Nothing was started. Unless the person has already said that this is all right, ask them: their progress in "
            + "this game can be lost. Then call again with \"saves\":\"real\". That is remembered for this project until a call asks for fresh or keep.");
    }

    /// <summary>Where saves went and what is there, in one line.</summary>
    public string Say(PlaySaves saves)
    {
        if (saves == PlaySaves.Real)
            return "The player's real save folders were used, as was asked for" + (SystemDecides ? " now or earlier for this project." : ".");

        var home = GameFolders.Home(Root);
        var files = Directory.Exists(home)
            ? Directory.EnumerateFiles(home, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Select(file => Path.GetRelativePath(home, file).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray()
            : [];
        var start = saves == PlaySaves.Keep ? "going on from the last time" : "empty at the start";
        var what = files.Length == 0 ? "It holds no files."
            : $"It holds {string.Join(", ", files.Take(MostNamed))}{(files.Length > MostNamed ? $" and {files.Length - MostNamed} more" : string.Empty)}.";
        return $"Saves went to a folder kept for this project, {start}, and not to the player's: {home}. {what}";
    }
}
