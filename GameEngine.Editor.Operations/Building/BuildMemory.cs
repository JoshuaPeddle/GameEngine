using System.Text.Json;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Building;

/// <summary>What was last known about whether a project compiles, for whoever opens it next.</summary>
public sealed record BuildStanding(string Says, IReadOnlyList<string> ChangesSinceItLastDid, IReadOnlyList<BuildDiagnostic>? Errors);

// Work can stop at any moment, in the middle of a change. The next one to open the project,
// who may know nothing of the last, should not have to find out by building.
public static class BuildMemory
{
    private const int MostChanges = 5;
    private const int MostErrors = 5;

    private sealed record Kept(DateTimeOffset? LastWorked, bool Works, string Sources, IReadOnlyList<BuildDiagnostic> Errors);

    public static void Keep(OpenProject project, string what, bool works, IEnumerable<BuildDiagnostic> diagnostics)
    {
        var kept = new Kept(works ? DateTimeOffset.UtcNow : Read(project, what)?.LastWorked, works, Sources(project, what),
            [.. diagnostics.Where(diagnostic => diagnostic.IsError).Take(MostErrors)]);
        ChangeJournal.Replace(PathOf(project, what), JsonSerializer.SerializeToUtf8Bytes(kept, OperationJson.Options));
    }

    public static BuildStanding? Of(OpenProject project)
    {
        foreach (var what in new[] { Game, Tests })
        {
            if (Read(project, what) is not { } kept)
                continue;

            var same = kept.Sources == Sources(project, what);
            // The first change after it last worked is the likeliest to blame, so the later ones are
            // what is left out when there are many.
            var all = project.Journal.Since(kept.LastWorked ?? DateTimeOffset.MinValue);
            var changes = all.Take(MostChanges).ToArray();
            var since = changes.Length == 0 ? string.Empty
                : $" since {(all.Count == 1 ? "this change" : "these changes, the first one first")}: {string.Join("; ", changes)}{(all.Count > changes.Length ? $"; and {all.Count - changes.Length} more" : string.Empty)}";

            if (!kept.Works && same)
                return new BuildStanding($"The {what} did not compile when last built{since}.", changes, kept.Errors);
            if (!kept.Works)
                return new BuildStanding($"The {what} did not compile when last built, and files have changed after that. game_build shows how it is now.", changes, kept.Errors);
            if (!same && what == Game)
                return new BuildStanding($"The game compiled when last built, and has not been built{(since.Length > 0 ? since : " since files changed")}. game_build shows how it is now.", changes, null);
        }

        return null;
    }

    public const string Game = "game";
    public const string Tests = "tests";

    private static string Sources(OpenProject project, string what) => CompiledSources.Hash(project,
        what == Game ? [project.Game.Folder] : [project.Game.Folder, .. project.Game.TestProjects.Select(tests => Path.GetDirectoryName(Path.Combine(project.Files.Root, tests))!)]);

    private static string PathOf(OpenProject project, string what) => Path.Combine(project.State.Folder, $"last-build-{what}.json");

    private static Kept? Read(OpenProject project, string what)
    {
        try
        {
            var file = PathOf(project, what);
            return File.Exists(file) ? JsonSerializer.Deserialize<Kept>(File.ReadAllText(file), OperationJson.Options) : null;
        }
        catch (Exception problem) when (problem is IOException or JsonException)
        {
            return null;
        }
    }
}
