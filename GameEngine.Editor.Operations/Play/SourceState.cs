using GameEngine.Editor.Operations.Projects;

namespace GameEngine.Editor.Operations.Play;

// What a game was built from, noted just before the build, to tell later whether the game that
// is running is still the one in the project.
public sealed class SourceState
{
    private readonly Dictionary<string, (DateTime Written, long Length)> _files;

    private SourceState(Dictionary<string, (DateTime, long)> files) => _files = files;

    public static SourceState Of(OpenProject project) => new(project.Files.Files(project.Game.Folder)
        .Concat(Directory.EnumerateFiles(project.Files.Root, "Directory.*"))
        .Distinct()
        .Select(file => new FileInfo(file))
        .Where(file => file.Exists)
        .ToDictionary(file => project.Files.Relative(file.FullName), file => (file.LastWriteTimeUtc, file.Length)));

    /// <summary>Files added, changed or deleted between this state and a later one.</summary>
    public IReadOnlyList<string> ChangedSince(SourceState earlier) =>
        [.. _files.Keys.Union(earlier._files.Keys)
            .Where(file => !_files.TryGetValue(file, out var now) || !earlier._files.TryGetValue(file, out var then) || now != then)
            .Order(StringComparer.Ordinal)];
}
