using System.Security.Cryptography;
using System.Text;

namespace GameEngine.Editor.Operations.Workspace;

// Where undo history, the activity log and build output for one project live. Outside the
// project, so none of it reaches version control, and on disk, so another session can pick up
// where a killed one stopped.
public sealed class ProjectState
{
    public const string FolderVariable = "GAMEENGINE_STATE_FOLDER";

    public ProjectState(string stateFolder, string projectRoot)
    {
        MakePrivate(stateFolder);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(projectRoot)))[..12];
        // Builds and tests get this path too, and MSBuild reads some characters as its own.
        var name = string.Concat(Path.GetFileName(projectRoot).Select(letter => letter is '%' or '@' or '$' or ';' ? '_' : letter));
        Folder = Path.Combine(stateFolder, "projects", $"{name}-{hash}");
        Directory.CreateDirectory(Folder);
        DeleteOldResults(Folder);
    }

    // Results once kept what a build printed as it was, passwords included.
    internal static void DeleteOldResults(string folder)
    {
        // Opening a project and the clearing up of a new session can both be at this, and each
        // then finds files gone that it had just seen.
        const int patience = 50;
        var old = Path.Combine(folder, "jobs");
        for (var attempt = 1; Directory.Exists(old); attempt++)
        {
            try
            {
                Directory.Delete(old, recursive: true);
            }
            catch (IOException) when (attempt < patience)
            {
                Thread.Sleep(10);
            }
        }
    }

    public string Folder { get; }

    public string History => Path.Combine(Folder, "history");

    public string Activity => Path.Combine(Folder, "activity.jsonl");

    /// <summary>The latest screenshot of a game an agent played, for whoever is watching.</summary>
    public string LastPicture => Path.Combine(Folder, "last-play.png");

    public string Jobs => Path.Combine(Folder, "job-results");

    public string Sessions => Path.Combine(Folder, "sessions");

    public static string DefaultFolder()
    {
        if (Environment.GetEnvironmentVariable(FolderVariable) is { Length: > 0 } configured)
            return Path.GetFullPath(configured);

        // On a Mac .NET asks the system for this folder, which knows nothing of a HOME set for one
        // program. On Linux it says that there is none as long as nobody has made it.
        var local = OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return CanHave(local)
            ? Path.Combine(local, "GameEngine", "Editor")
            : Path.Combine(Path.GetTempPath(), $"GameEngine-Editor-{Environment.UserName}");
    }

    // An account without a home, or with one that cannot be written to, as some containers have it.
    private static bool CanHave(string folder)
    {
        try
        {
            return Path.IsPathFullyQualified(folder) && Directory.CreateDirectory(folder).Exists;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Copies of a project's files are kept here, and builds run from here. On a shared machine
    // the temporary folder is everyone's, so somebody else may have made this one first.
    private static void MakePrivate(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
            return;
        }

        if (!Directory.Exists(folder))
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // Only the owner of a folder may set its rights, even to what they already are.
        var rights = File.GetUnixFileMode(folder);
        try
        {
            File.SetUnixFileMode(folder, rights);
        }
        catch (Exception problem) when (problem is UnauthorizedAccessException or IOException)
        {
            throw new OperationException(
                $"'{folder}' belongs to someone else, so undo history and builds are not kept there. Choose a folder of your own with {FolderVariable} or --state.");
        }

        if ((rights & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            throw new OperationException(
                $"Other users of this machine can write to '{folder}', where undo history and builds are kept. "
                + $"Choose a private folder with {FolderVariable} or --state, or take those rights away.");
    }

    public Task<FileStream> LockAsync(string name, TimeSpan patience, CancellationToken cancellation) =>
        LockFileAsync(Path.Combine(Folder, name + ".lock"), patience, cancellation);

    // Held open by the owner and released by the operating system if the owner dies, so a
    // crashed session cannot leave a project locked.
    public static async Task<FileStream> LockFileAsync(string path, TimeSpan patience, CancellationToken cancellation)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var deadline = DateTime.UtcNow + patience;

        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, cancellation);
            }
            catch (IOException)
            {
                throw new OperationException(
                    $"Another session has been using this project's {Path.GetFileNameWithoutExtension(path)} "
                    + $"for more than {patience.TotalSeconds:0} seconds. Try again.");
            }
        }
    }
}
