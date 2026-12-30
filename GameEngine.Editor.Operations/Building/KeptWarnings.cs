using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Building;

// The compiler gives a warning in the build that compiles the file and never again until the
// file changes. Whoever builds or tests next has the same problem and would hear nothing of it,
// so the last warnings are kept for as long as what they are about stays as it was.
internal static class KeptWarnings
{
    private static readonly string[] Compiled = [".cs", ".json", ".csproj", ".props", ".targets", ".editorconfig"];

    private sealed record Kept(string Sources, IReadOnlyList<BuildDiagnostic> Warnings);

    /// <summary>What is wrong in a folder that a build has just been through, new or already known.</summary>
    public static IReadOnlyList<BuildDiagnostic> In(OpenProject project, string folder, IEnumerable<BuildDiagnostic> fromTheBuild)
    {
        var inside = project.Files.Relative(folder);
        var warnings = fromTheBuild.Where(diagnostic => !diagnostic.IsError
            && (inside is "" or "." || diagnostic.File?.StartsWith(inside + "/", StringComparison.Ordinal) == true)).ToArray();
        var file = Path.Combine(project.State.Folder, $"warnings-{Hash(inside)}.json");
        var sources = Sources(project, folder);

        if (warnings.Length == 0 && Read(file) is { } kept && kept.Sources == sources)
            return kept.Warnings;

        ChangeJournal.Replace(file, JsonSerializer.SerializeToUtf8Bytes(new Kept(sources, warnings), OperationJson.Options));
        return warnings;
    }

    private static Kept? Read(string file)
    {
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<Kept>(File.ReadAllText(file), OperationJson.Options) : null;
        }
        catch (Exception problem) when (problem is IOException or JsonException)
        {
            return null;
        }
    }

    private static string Sources(OpenProject project, string folder) => Hash(string.Join('\n', project.Files.Files(folder)
        .Concat(Directory.EnumerateFiles(project.Files.Root, "Directory.*"))
        .Where(file => Compiled.Contains(Path.GetExtension(file)))
        .Order(StringComparer.Ordinal)
        .Select(file => $"{file} {File.GetLastWriteTimeUtc(file).Ticks}")));

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}
