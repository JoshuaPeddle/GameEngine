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
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(projectRoot)))[..12];
        Folder = Path.Combine(stateFolder, "projects", $"{Path.GetFileName(projectRoot)}-{hash}");
        Directory.CreateDirectory(Folder);
    }

    public string Folder { get; }

    public string History => Path.Combine(Folder, "history");

    public string Activity => Path.Combine(Folder, "activity.jsonl");

    public string Jobs => Path.Combine(Folder, "jobs");

    public string Sessions => Path.Combine(Folder, "sessions");

    public static string DefaultFolder()
    {
        if (Environment.GetEnvironmentVariable(FolderVariable) is { Length: > 0 } configured)
            return Path.GetFullPath(configured);

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return local.Length > 0
            ? Path.Combine(local, "GameEngine", "Editor")
            : Path.Combine(Path.GetTempPath(), "GameEngine-Editor");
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
