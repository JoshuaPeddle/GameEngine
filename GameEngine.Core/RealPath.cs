namespace GameEngine.Core
{
    // Where a path leads once every symbolic link on the way is followed, which is the only
    // form in which "is this inside that folder" has a true answer. The editor's projects
    // compile this same file, so there is one rule and not three that nearly agree.
    internal static class RealPath
    {
        private const int MaxLinks = 40;

        public static string Of(string path)
        {
            path = Path.GetFullPath(path);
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

            throw new IOException($"'{Path.GetFileName(path)}' is a loop of symbolic links.");
        }

        /// <summary>Both paths have to be real ones already.</summary>
        public static bool IsInside(string folder, string path) =>
            path == folder
            || path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
