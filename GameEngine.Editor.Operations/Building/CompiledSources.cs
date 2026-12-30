using System.Security.Cryptography;
using System.Text;
using GameEngine.Editor.Operations.Projects;

namespace GameEngine.Editor.Operations.Building;

// Whether the compiler would see the same thing again: every file it reads, and the settings
// above them that decide what it says about them.
internal static class CompiledSources
{
    private static readonly string[] Extensions = [".cs", ".json", ".csproj", ".props", ".targets", ".editorconfig", ".globalconfig"];

    public static string Hash(OpenProject project, params string[] folders)
    {
        var files = folders.SelectMany(folder => project.Files.Files(folder).Concat(Above(project.Files.Root, folder)))
            .Where(file => Extensions.Contains(Path.GetExtension(file)))
            .Distinct().Order(StringComparer.Ordinal)
            .Select(file => $"{file} {File.GetLastWriteTimeUtc(file).Ticks}");
        return HashOf(string.Join('\n', files));
    }

    public static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    private static IEnumerable<string> Above(string root, string folder)
    {
        for (var current = folder; current != null; current = Path.GetDirectoryName(current))
        {
            foreach (var file in Directory.EnumerateFiles(current).Where(file =>
                         Path.GetFileName(file).StartsWith("Directory.", StringComparison.Ordinal) || Path.GetExtension(file) is ".editorconfig" or ".globalconfig"))
                yield return file;
            if (current == root)
                yield break;
        }
    }
}
