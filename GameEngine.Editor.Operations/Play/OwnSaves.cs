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
        if (!keep && Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
        return GameFolders.Make(Root);
    }

    /// <summary>Set in tests to stand in for a system that decides on the folders itself.</summary>
    internal static bool SystemDecides { get; set; } = OperatingSystem.IsWindows();

    /// <summary>
    /// Where a game saves this time. Where it cannot be kept apart, somebody has to agree to that once for
    /// each project, before anything is started.
    /// </summary>
    public static PlaySaves Choose(OpenProject project, PlaySaves? asked)
    {
        var agreed = Path.Combine(project.State.Folder, "real-saves-agreed");
        if (asked == PlaySaves.Real && SystemDecides)
            File.WriteAllText(agreed, string.Empty);
        if (asked == PlaySaves.Real || !SystemDecides)
            return asked ?? PlaySaves.Fresh;
        if (asked == null && File.Exists(agreed))
            return PlaySaves.Real;

        throw new OperationException("On Windows this game would read and change what its player has really saved, because Windows gives a program no "
            + "folders of its own for that. Call again with \"saves\":\"real\" if that is all right, which is then remembered for this project. Nothing was started.");
    }

    /// <summary>Where saves went and what is there, in one line.</summary>
    public string Say(PlaySaves saves)
    {
        if (saves == PlaySaves.Real)
            return "The game used the player's real save folders, as was asked for.";

        var home = GameFolders.Home(Root);
        var files = Directory.Exists(home)
            ? Directory.EnumerateFiles(home, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Select(file => Path.GetRelativePath(home, file).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray()
            : [];
        var start = saves == PlaySaves.Keep ? "going on from the last play" : "empty at the start";
        var what = files.Length == 0 ? "It holds no files."
            : $"It holds {string.Join(", ", files.Take(MostNamed))}{(files.Length > MostNamed ? $" and {files.Length - MostNamed} more" : string.Empty)}.";
        return $"Saves went to a folder kept for this project, {start}, and not to the player's: {home}. {what}";
    }
}
