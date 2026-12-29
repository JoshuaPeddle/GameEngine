namespace GameEngine.Editor.Operations.Workspace;

// Every path a caller supplies goes through here. The check is made on the real location, with
// every symbolic link on the way followed, so neither ".." nor a link can lead outside.
public sealed class ConfinedFolder
{
    private const int MaxLinks = 40;

    private static readonly string[] SecretExtensions =
        [".keystore", ".jks", ".p8", ".p12", ".pfx", ".pem", ".key", ".mobileprovision", ".provisionprofile"];

    private static readonly string[] BuildFolders = ["bin", "obj"];

    public ConfinedFolder(string folder)
    {
        Root = Real(Path.GetFullPath(folder));
        if (!Directory.Exists(Root))
            throw new OperationException($"The folder '{folder}' does not exist.");
    }

    public string Root { get; }

    public string ResolveForReading(string path) => Resolve(path, writing: false);

    public string ResolveForWriting(string path) => Resolve(path, writing: true);

    public string Relative(string fullPath) =>
        Path.GetRelativePath(Root, fullPath).Replace('\\', '/');

    public bool Contains(string fullPath) => IsInside(Real(Path.GetFullPath(fullPath)));

    private string Resolve(string path, bool writing)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new OperationException("A path is empty. Give a path relative to the project, like 'src/MyGame/MainScene.cs'.");

        var normal = path.Replace('\\', '/');
        if (normal.StartsWith('/') || normal.StartsWith('~') || normal.Contains(':') || normal.Contains('\0'))
            throw new OperationException($"'{path}' is not allowed: paths are relative to the project, like 'src/MyGame/MainScene.cs'.");

        var segments = normal.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(segment => segment != ".").ToArray();
        if (segments.Length == 0)
            return Root;

        if (segments.Any(segment => segment == ".." || segment.EndsWith('.') || segment.EndsWith(' ')))
            throw new OperationException($"'{path}' is not allowed: a path cannot contain '..' or a name ending in a dot or a space.");

        var full = Real(Path.Combine([Root, .. segments]));
        if (!IsInside(full))
            throw new OperationException($"'{path}' is not allowed: it is a link that leads outside the project folder.");

        // Judged by where the path really ends up, so a link cannot rename a protected file.
        RejectProtected(path, Relative(full).Split('/'), writing);
        return full;
    }

    private static void RejectProtected(string path, string[] segments, bool writing)
    {
        if (segments.Contains(".git", StringComparer.OrdinalIgnoreCase))
            throw new OperationException($"'{path}' is not allowed: git's own files are off limits.");

        if (IsSecret(segments[^1]))
            throw new OperationException(
                $"'{path}' is not allowed: signing keys and credentials are never read or written here. "
                + "Refer to them by environment variable name instead.");

        if (writing && segments[..^1].Intersect(BuildFolders, StringComparer.OrdinalIgnoreCase).Any())
            throw new OperationException($"'{path}' is not allowed: bin and obj are build output, which the next build replaces.");
    }

    public static bool IsSecret(string fileName) =>
        SecretExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase)
        || fileName.Equals(".env", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase);

    public IEnumerable<string> Files(string? below = null)
    {
        var pending = new Stack<string>();
        pending.Push(below ?? Root);

        while (pending.TryPop(out var folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
            {
                if (!IsSecret(Path.GetFileName(file)) && new FileInfo(file).LinkTarget == null)
                    yield return file;
            }

            foreach (var child in Directory.EnumerateDirectories(folder).OrderDescending(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(child);
                if (name is ".git" or ".vs" or ".idea" or "node_modules" || BuildFolders.Contains(name)
                    || new DirectoryInfo(child).LinkTarget != null)
                    continue;

                pending.Push(child);
            }
        }
    }

    private bool IsInside(string full) =>
        full == Root || full.StartsWith(Path.EndsInDirectorySeparator(Root) ? Root : Root + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Where a path really leads, with every link on the way followed.</summary>
    public static string RealPath(string path) => Real(Path.GetFullPath(path));

    private static string Real(string path)
    {
        for (var links = 0; links < MaxLinks; links++)
        {
            var root = Path.GetPathRoot(path)!;
            var segments = path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            var current = root;
            string? redirected = null;

            for (var index = 0; index < segments.Length; index++)
            {
                current = Path.Combine(current, segments[index]);
                if (new FileInfo(current).LinkTarget is not { } target)
                    continue;

                var destination = Path.GetFullPath(target, Path.GetDirectoryName(current)!);
                redirected = Path.Combine([destination, .. segments[(index + 1)..]]);
                break;
            }

            if (redirected == null)
                return current;

            path = redirected;
        }

        throw new OperationException($"'{Path.GetFileName(path)}' is a loop of symbolic links.");
    }
}
