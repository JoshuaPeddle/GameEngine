namespace GameEngine.Editor.PlayWorker;

// A game that is tried out must not touch what its player has saved. Games ask .NET for the usual
// folders, and .NET asks the environment, so a process started with this one gets folders of its own.
// Compiled into both programs that play a game, the one for operations and the one for the graph.
public static class GameFolders
{
    /// <summary>Tells the process which folder its own ones have to be in.</summary>
    public const string Variable = "SCENE_LOGIC_RUN";

    private static readonly Environment.SpecialFolder[] OfAPerson =
    [
        Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.UserProfile,
        Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyPictures,
        Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.Favorites,
        Environment.SpecialFolder.Templates, Environment.SpecialFolder.InternetCache
    ];

    /// <summary>Makes the folders below a root, and returns the variables that lead a new process to them.</summary>
    public static IReadOnlyDictionary<string, string> Make(string root)
    {
        string home = Home(root), temporary = Path.Combine(root, "temp");
        string roaming = Path.Combine(home, "AppData", "Roaming"), local = Path.Combine(home, "AppData", "Local");
        string data = Path.Combine(home, ".local", "share"), settings = Path.Combine(home, ".config");

        // .NET answers with nothing for a folder that is not there, which is not what a game sees at home.
        foreach (var folder in new[]
                 {
                     temporary, Path.Combine(home, "Library", "Application Support"), roaming, local, data, settings,
                     Path.Combine(home, "Documents"), Path.Combine(home, "Desktop")
                 })
            Directory.CreateDirectory(folder);

        return new Dictionary<string, string>
        {
            // A Mac asks the system for these folders, and the system asks the second one.
            ["HOME"] = home, ["CFFIXED_USER_HOME"] = home, ["USERPROFILE"] = home, ["APPDATA"] = roaming, ["LOCALAPPDATA"] = local,
            ["XDG_DATA_HOME"] = data, ["XDG_CONFIG_HOME"] = settings, ["XDG_CACHE_HOME"] = temporary, ["XDG_STATE_HOME"] = data,
            ["TMPDIR"] = temporary + Path.DirectorySeparatorChar, ["TEMP"] = temporary, ["TMP"] = temporary, [Variable] = root
        };
    }

    public static string Home(string root) => Path.Combine(root, "home");

    /// <summary>
    /// Whether this process really has folders of its own. A system can decide some of them without asking
    /// the environment, as Windows does, so what a game would get is looked at and not assumed.
    /// </summary>
    public static bool AreApart()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } root)
            return false;

        return OfAPerson.Select(Environment.GetFolderPath).Append(Path.GetTempPath()).All(folder => folder.Length == 0 || IsBelow(root, folder));
    }

    public static bool IsBelow(string root, string folder) =>
        Plain(folder).StartsWith(Plain(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // A Mac names some of these folders without the /private that they are really in, and others with it.
    private static string Plain(string path)
    {
        const string hidden = "/private";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsMacOS() && full.StartsWith(hidden + "/", StringComparison.Ordinal) ? full[hidden.Length..] : full;
    }
}
