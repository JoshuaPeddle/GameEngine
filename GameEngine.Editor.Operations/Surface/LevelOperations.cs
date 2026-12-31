using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;
using GameEngine.Core.Utils;
using GameEngine.Editor.Operations.Levels;
using GameEngine.Editor.Operations.Projects;
using GameEngine.Editor.Operations.Workspace;

namespace GameEngine.Editor.Operations.Surface;

internal sealed class LevelOperations(EditorSession session)
{
    private const int DefaultEntities = 60;
    private const int MaxEntities = 300;

    [Operation("level_read", "Read a level", ReadOnly = true, Idempotent = true)]
    [Description("Reads a level's entities with their numbers, tags and components. A long level comes in parts; a filter keeps the numbers of the whole level.")]
    public OperationResult Read(
        [Description("Path like src/MyGame/levels/level1.json, or just level1.")] string level,
        [Description("Only entities with this tag.")] string? tag = null,
        [Description("Only entities that have this component type.")] string? component = null,
        [Description("First entity number to return, from 1.")] int? from = null,
        [Description("Most entities to return. Defaults to 60, at most 300.")] int? limit = null)
    {
        var project = session.Require();
        var path = Locate(project, level);
        var bytes = File.ReadAllBytes(FileOperations.Existing(project, path));
        var parsed = ContentCheck.ParseLevel(Encoding.UTF8.GetString(bytes));
        project.Journal.Seen[project.Files.ResolveForReading(path)] = ChangeJournal.RevisionOf(bytes);

        if (limit is < 1 or > MaxEntities || from is < 1)
            throw new OperationException($"from has to be 1 or more, and limit from 1 to {MaxEntities}.");

        var matching = parsed.Entities
            .Select((entity, index) => (Number: index + 1, Entity: entity))
            .Where(row => tag == null || row.Entity.Tag == tag)
            .Where(row => component == null || row.Entity.Components.Any(c => c.Type == component))
            .Where(row => row.Number >= (from ?? 1))
            .ToList();
        var shown = matching.Take(limit ?? DefaultEntities).ToList();

        return OperationResult.Of($"{path} has {parsed.Entities.Count} entities; showing {shown.Count}.", new
        {
            path,
            revision = ChangeJournal.RevisionOf(bytes),
            metadata = parsed.Metadata,
            tags = parsed.Entities.GroupBy(entity => entity.Tag).OrderBy(group => group.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count()),
            entities = shown.Select(row => new
            {
                entity = row.Number,
                tag = row.Entity.Tag,
                components = row.Entity.Components.Select(c => JsonNode.Parse(c.Data.GetRawText()))
            }),
            continueFrom = matching.Count > shown.Count ? shown[^1].Number + 1 : (int?)null
        });
    }

    [Operation("level_edit", "Edit or create a level", Destructive = true,
        Example = """{"level":"level2","create":true,"changes":[{"action":"map","map":{"tileSize":32,"rows":["########","#..o...#","########"],"legend":{"#":{"tag":"wall","components":[{"type":"CAnimation","animationName":"Block"},{"type":"CBoundingBox","size":{"x":32,"y":32},"blockMovement":true}]},"o":{"tag":"pickup","components":[{"type":"CAnimation","animationName":"Pickup"},{"type":"CBoundingBox","size":{"x":16,"y":16}}]}}}},{"action":"add","tag":"sign","components":[{"type":"CTransform","position":{"x":48,"y":48}}]}]}""")]
    [Description("Changes a level's entities and components, or makes a new level. All changes in one call are made together or not at all, checked by the engine's own rules, and undone as one. Components, with required properties marked *: {components}. Vectors are { \"x\": 0, \"y\": 0 } in virtual pixels from the top left, y down. A position is the top left of the bounding box, or the sprite's centre when there is no box.")]
    public async Task<OperationResult> Edit(
        [Description("Path like src/MyGame/levels/level1.json, or just level1.")] string level,
        LevelChange[] changes,
        [Description("Make the level if it does not exist yet.")] bool? create = null,
        [Description("Refuse if the level is no longer at this revision.")] string? revision = null,
        [Description("Check the changes and report the result without writing anything.")] bool? dryRun = null,
        CancellationToken cancellation = default)
    {
        var project = session.Require();
        var path = Locate(project, level);
        var full = project.Files.ResolveForWriting(path);
        var exists = File.Exists(full);

        if (!exists && create != true)
        {
            var known = project.Game.Levels();
            throw new OperationException(
                $"{path} does not exist. Set create to true to make it. Levels here: {(known.Count == 0 ? "none" : string.Join(", ", known))}.");
        }

        var bytes = exists ? await File.ReadAllBytesAsync(full, cancellation) : null;

        // Entity numbers mean the level as it was read, so they are only good for that one.
        var current = bytes == null ? null : ChangeJournal.RevisionOf(bytes);
        var expected = revision ?? (current == null ? null : project.Journal.Seen.GetValueOrDefault(full, current));
        if (expected != current)
            throw new OperationException(
                $"{path} has changed since revision '{expected}' was read; it is now {(current == null ? "gone" : $"'{current}'")}. "
                + "Read it again and reapply the change. Nothing was written.");

        var before = bytes != null ? ContentCheck.ParseLevel(Encoding.UTF8.GetString(bytes)) : NewLevel(project, path);
        var after = LevelEditing.Apply(before, changes);
        var json = after.ToJson();
        ContentCheck.ParseLevel(json);

        var manifest = ContentCheck.ReadManifest(project);
        var warnings = manifest == null ? [] : ContentCheck.UnknownAnimations(after, manifest).ToArray();
        var outcome = Describe(before, after, exists, path);

        if (dryRun != true)
        {
            var content = Encoding.UTF8.GetBytes(json);
            await project.Journal.CommitAsync(outcome.ToLowerInvariant()[..1] + outcome[1..].TrimEnd('.'),
                [new FileChange(path, content, expected)], cancellation);
        }

        return OperationResult.Of(dryRun == true ? $"Not written, as asked. It would have: {outcome}" : outcome, new
        {
            path,
            revision = dryRun == true ? null : ChangeJournal.RevisionOf(full),
            entities = after.Entities.Count,
            notes = LevelEditing.Notes(changes) is { Count: > 0 } notes ? notes : null,
            warnings = warnings.Length > 0 ? warnings : null
        });
    }

    private static string Describe(LevelFile before, LevelFile after, bool exists, string path)
    {
        var difference = after.Entities.Count - before.Entities.Count;
        if (!exists)
            return $"Created {path} with {after.Entities.Count} entities.";

        return difference switch
        {
            > 0 => $"Added {difference} {(difference == 1 ? "entity" : "entities")} to {path}.",
            < 0 => $"Removed {-difference} {(difference == -1 ? "entity" : "entities")} from {path}.",
            _ => $"Changed entities in {path}."
        };
    }

    private static LevelFile NewLevel(OpenProject project, string path)
    {
        var schema = Path.Combine(project.Game.Folder, "level.schema.json");
        return new LevelFile
        {
            Metadata = new LevelMetadata { Name = Path.GetFileNameWithoutExtension(path) },
            Schema = File.Exists(schema)
                ? Path.GetRelativePath(Path.GetDirectoryName(project.Files.ResolveForWriting(path))!, schema).Replace('\\', '/')
                : LevelSchema.Url
        };
    }

    private static string Locate(OpenProject project, string level)
    {
        if (level.Contains('/') || level.Contains('\\'))
        {
            // The game's own code says levels/level1.json, from its folder. The same words mean the same file here.
            var isAsTheGameSaysIt = level.StartsWith("levels/", StringComparison.Ordinal) && project.Game.RelativeFolder.Length > 0
                && !File.Exists(project.Files.ResolveForWriting(level));
            return isAsTheGameSaysIt ? project.Game.RelativeFolder + level : level;
        }

        var file = level.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? level : level + ".json";
        return $"{project.Game.RelativeFolder}levels/{file}";
    }
}
