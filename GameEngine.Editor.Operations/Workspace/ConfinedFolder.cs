namespace GameEngine.Editor.Operations.Workspace;

// Every path a caller supplies goes through here. The check is made on the real location, with
// every symbolic link on the way followed, so neither ".." nor a link can lead outside.
public sealed class ConfinedFolder
{
    private static readonly string[] SecretExtensions =
        [".keystore", ".jks", ".p8", ".p12", ".pfx", ".pem", ".key", ".mobileprovision", ".provisionprofile"];

    private static readonly string[] BuildFolders = ["bin", "obj"];

    public ConfinedFolder(string folder)
    {
        Root = Real(folder);
        if (!Directory.Exists(Root))
            throw new OperationException($"The folder '{folder}' does not exist.");
    }

    public string Root { get; }

    public string ResolveForReading(string path) => Resolve(path, writing: false);

    public string ResolveForWriting(string path) => Resolve(path, writing: true);

    public string Relative(string fullPath) =>
        Path.GetRelativePath(Root, fullPath).Replace('\\', '/');

    public bool Contains(string fullPath) => IsInside(Real(fullPath));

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
                + "The user keeps them elsewhere and names a signing file when starting the server.");

        if (writing && segments[..^1].Intersect(BuildFolders, StringComparer.OrdinalIgnoreCase).Any())
            throw new OperationException($"'{path}' is not allowed: bin and obj are build output, which the next build replaces.");
    }

    public static bool IsSecret(string fileName) =>
        SecretExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase)
        || fileName.Equals(".env", StringComparison.OrdinalIgnoreCase)
        || fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("keystore.properties", StringComparison.OrdinalIgnoreCase);

    public IEnumerable<string> Files(string? below = null)
    {
        var pending = new Stack<string>();
        if (below == null || (Directory.Exists(below) && Contains(below)))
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

    /// <summary>
    /// The existing file or folder that a path names with other capitals, if there is one. Some
    /// systems take the two for the same file and some do not, so a project cannot hold both.
    /// </summary>
    public string? SpelledOtherwise(string path)
    {
        var current = Root;
        foreach (var segment in path.Split('/', '\\').Where(segment => segment is not "" and not "."))
        {
            if (!Directory.Exists(current))
                return null;

            var names = Directory.EnumerateFileSystemEntries(current).Select(Path.GetFileName).ToArray();
            if (!names.Contains(segment))
                return names.FirstOrDefault(name => segment.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } other
                    ? Relative(Path.Combine(current, other))
                    : null;

            current = Path.Combine(current, segment);
        }

        return null;
    }

    /// <summary>Links below a folder, which are never followed: where they lead can change at any time.</summary>
    public IEnumerable<(string Path, bool LeadsOutside)> Links(string below)
    {
        if (!Contains(below))
        {
            yield return (Relative(below), true);
            yield break;
        }

        if (!Directory.Exists(below))
            yield break;

        foreach (var entry in Directory.EnumerateFileSystemEntries(below).Order(StringComparer.Ordinal))
        {
            if (new FileInfo(entry).LinkTarget != null)
                yield return (Relative(entry), !Contains(entry));
            else if (Directory.Exists(entry))
            {
                foreach (var link in Links(entry))
                    yield return link;
            }
        }
    }

    private bool IsInside(string full) => Core.RealPath.IsInside(Root, full);

    /// <summary>Where a path really leads, with every link on the way followed.</summary>
    public static string RealPath(string path) => Real(path);

    private static string Real(string path)
    {
        try
        {
            return Core.RealPath.Of(path);
        }
        catch (IOException problem)
        {
            throw new OperationException(problem.Message);
        }
    }
}
