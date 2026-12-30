using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Core.Utils;
using GameEngine.Editor.Operations.Catalog;

namespace GameEngine.Editor.Operations.Levels;

public enum LevelAction
{
    Add,
    Remove,
    Set,
    Unset,
    Retag,
    Move,
    Metadata,
    Map
}

public sealed record LevelGrid
{
    [Description("Copies across.")]
    public required int Columns { get; init; }

    [Description("Copies down. Defaults to 1.")]
    public int? Rows { get; init; }

    [Description("Virtual pixels between columns.")]
    public double? StepX { get; init; }

    [Description("Virtual pixels between rows.")]
    public double? StepY { get; init; }
}

public enum TileAlign
{
    Center,
    Bottom,
    TopLeft
}

public sealed record LevelTile
{
    public required string Tag { get; init; }

    [Description("Its components. The cell gives the position, so a CTransform is only needed for a layer, scale, rotation or velocity.")]
    public JsonObject[]? Components { get; init; }

    [Description("Where a box that is not the size of a cell goes: center (the default) puts its middle on the middle of the cell, bottom stands it on the cell's lower edge, topLeft starts it at the cell's top left corner, from where it covers cells to the right and below.")]
    public TileAlign? Align { get; init; }
}

public sealed record LevelMap
{
    [Also("map", "tiles", "data")]
    [Description("One string per row, one character per cell, like [\"#..#\",\"####\"]. A dot or a space is empty.")]
    public required string[] Rows { get; init; }

    [Description("What each character places, like {\"#\":{\"tag\":\"wall\",\"components\":[...]}}.")]
    public required Dictionary<string, LevelTile> Legend { get; init; }

    [Also("tile", "size", "cellSize")]
    [Description("Virtual pixels per cell, across and down.")]
    public required double TileSize { get; init; }

    [Description("Left edge of the first column. Defaults to 0.")]
    public double? X { get; init; }

    [Description("Top edge of the first row. Defaults to 0.")]
    public double? Y { get; init; }

    [Description("First remove every entity with a tag from the legend, so that a changed map can be sent again.")]
    public bool? Replace { get; init; }
}

public sealed record LevelChange
{
    [Description("add: a new entity from tag and components. remove: delete entities. set: add a component, or change only the given properties of one that is there (null clears a property). "
        + "unset: remove the component named by type. retag: rename to newTag. move: change spawn order to position 'to'. metadata: change the level's name, version, description or properties. map: place many entities from rows of characters.")]
    public required LevelAction Action { get; init; }

    [Description("Number of the entity to act on, counted from 1 as level_read shows it. Numbers mean the level as it was before this call, even after earlier changes in the same call.")]
    public int? Entity { get; init; }

    [Description("For add: the new entity's tag. Otherwise acts on every entity with this tag, instead of 'entity'.")]
    public string? Tag { get; init; }

    [Description("For add: the components, each an object with a \"type\".")]
    public JsonObject[]? Components { get; init; }

    [Description("For map: the whole layout. Each entity stands in the middle of its cell.")]
    public LevelMap? Map { get; init; }

    [Description("For add: lay out copies in a grid, offsetting each one's position. Saves writing a wall tile by tile.")]
    public LevelGrid? Repeat { get; init; }

    [Description("For set: the component with its \"type\" and the properties to change.")]
    public JsonObject? Component { get; init; }

    [Description("For unset: the component type, like CMovement.")]
    public string? Type { get; init; }

    [Description("For retag: the new tag.")]
    public string? NewTag { get; init; }

    [Description("For add and move: the position in spawn order, from 1. Later entities draw on top. Defaults to the end.")]
    public int? To { get; init; }

    [Description("For metadata: any of name, version, description, properties.")]
    public JsonObject? Metadata { get; init; }
}

public static class LevelEditing
{
    private const int MaxCopies = 5000;

    // Remembers what number an entity had when the call began, which is what the caller sees.
    private sealed record Row(int? Number, EntityData Entity);

    public static LevelFile Apply(LevelFile level, IReadOnlyList<LevelChange> changes)
    {
        var rows = level.Entities.Select((entity, index) => new Row(index + 1, Copy(entity))).ToList();
        var metadata = level.Metadata;

        for (var index = 0; index < changes.Count; index++)
        {
            try
            {
                metadata = Apply(rows, metadata, changes[index]);
            }
            catch (OperationException problem)
            {
                throw new OperationException($"changes[{index}] ({changes[index].Action.ToString().ToLowerInvariant()}): {problem.Message} Nothing was written.");
            }
        }

        return new LevelFile { Schema = level.Schema, Metadata = metadata, Entities = [.. rows.Select(row => row.Entity)] };
    }

    private static LevelMetadata Apply(List<Row> rows, LevelMetadata metadata, LevelChange change)
    {
        switch (change.Action)
        {
            case LevelAction.Add:
                Add(rows, change);
                return metadata;

            case LevelAction.Remove:
                foreach (var row in Targets(rows, change))
                    rows.Remove(row);
                return metadata;

            case LevelAction.Set:
                var component = change.Component ?? throw new OperationException("It needs a 'component' object.");
                foreach (var row in Targets(rows, change))
                    Set(row.Entity, component);
                return metadata;

            case LevelAction.Unset:
                var type = change.Type ?? throw new OperationException("It needs the component 'type' to remove.");
                foreach (var row in Targets(rows, change))
                {
                    if (row.Entity.Components.RemoveAll(existing => existing.Type == type) == 0)
                        throw new OperationException(
                            $"Entity {row.Number} '{row.Entity.Tag}' has no {type}. It has: {string.Join(", ", row.Entity.Components.Select(c => c.Type))}.");
                }
                return metadata;

            case LevelAction.Retag:
                var tag = string.IsNullOrWhiteSpace(change.NewTag) ? throw new OperationException("It needs a 'newTag'.") : change.NewTag;
                foreach (var row in Targets(rows, change))
                    row.Entity.Tag = tag;
                return metadata;

            case LevelAction.Move:
                var moving = Targets(rows, change);
                var position = Position(change.To ?? throw new OperationException("It needs 'to', the new position."), rows.Count);
                foreach (var row in moving)
                    rows.Remove(row);
                rows.InsertRange(Math.Min(position, rows.Count), moving);
                return metadata;

            case LevelAction.Map:
                Place(rows, change.Map ?? throw new OperationException("It needs a 'map' with rows, legend and tileSize."), change.To);
                return metadata;

            default:
                return Merge(metadata, change.Metadata ?? throw new OperationException("It needs a 'metadata' object."));
        }
    }

    private static void Add(List<Row> rows, LevelChange change)
    {
        if (string.IsNullOrWhiteSpace(change.Tag))
            throw new OperationException("A new entity needs a 'tag'.");
        if (change.Entity != null)
            throw new OperationException("A new entity has no number yet; use 'to' to choose where it goes.");

        var components = (change.Components ?? []).Select(ReadComponent).ToList();
        if (components.GroupBy(component => component.Type).FirstOrDefault(group => group.Count() > 1) is { } twice)
            throw new OperationException($"It has {twice.Key} more than once; an entity holds one of each type.");

        var grid = change.Repeat ?? new LevelGrid { Columns = 1 };
        var (columns, down) = (grid.Columns, grid.Rows ?? 1);
        if (columns < 1 || down < 1 || (long)columns * down > MaxCopies)
            throw new OperationException($"repeat needs at least 1 column and 1 row, and at most {MaxCopies} copies in all.");
        if (columns * down > 1 && components.All(component => component.Type != "CTransform"))
            throw new OperationException("repeat needs a CTransform with a position to offset.");

        var added = new List<Row>();
        for (var row = 0; row < down; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                added.Add(new Row(null, new EntityData
                {
                    Tag = change.Tag,
                    Components = [.. components.Select(component =>
                        Offset(component, column * (grid.StepX ?? 0), row * (grid.StepY ?? 0)))]
                }));
            }
        }

        rows.InsertRange(change.To is { } to ? Position(to, rows.Count + 1) : rows.Count, added);
    }

    private static void Place(List<Row> rows, LevelMap map, int? to)
    {
        if (!double.IsFinite(map.TileSize) || map.TileSize <= 0)
            throw new OperationException($"map.tileSize must be more than 0, but was {map.TileSize}.");
        if (map.Legend.Keys.FirstOrDefault(key => key.Length != 1 || key is "." or " ") is { } wrong)
            throw new OperationException($"map.legend has '{wrong}'. Use one character for each, and not a dot or a space, which mean empty.");

        var kinds = map.Legend.ToDictionary(entry => entry.Key[0], entry => Kind(entry.Key, entry.Value));
        var added = new List<Row>();
        for (var down = 0; down < map.Rows.Length; down++)
        {
            for (var across = 0; across < map.Rows[down].Length; across++)
            {
                var written = map.Rows[down][across];
                if (written is '.' or ' ')
                    continue;
                if (!kinds.TryGetValue(written, out var kind))
                    throw new OperationException($"map.rows[{down}] has '{written}' at column {across + 1}, which the legend does not explain. It has: {string.Join(" ", kinds.Keys)}.");

                // A position is the corner of the box, or the middle of the sprite without one.
                var left = (map.X ?? 0) + across * map.TileSize;
                var top = (map.Y ?? 0) + down * map.TileSize;
                var middle = map.TileSize / 2;
                var (x, y) = kind.Box is not { } box ? (left + middle, top + middle) : kind.Align switch
                {
                    TileAlign.TopLeft => (left, top),
                    TileAlign.Bottom => (left + middle - box.Width / 2, top + map.TileSize - box.Height),
                    _ => (left + middle - box.Width / 2, top + middle - box.Height / 2)
                };
                var position = kind.Transform?.DeepClone().AsObject() ?? new JsonObject { ["type"] = "CTransform" };
                position[KeyFor(position, "position")] = new JsonObject { ["x"] = x, ["y"] = y };
                added.Add(new Row(null, new EntityData { Tag = kind.Tag, Components = [ReadComponent(position), .. kind.Components] }));
            }
        }

        if (added.Count > MaxCopies)
            throw new OperationException($"The map places {added.Count} entities, more than the {MaxCopies} one change may add.");
        if (map.Replace == true)
            rows.RemoveAll(row => kinds.Values.Any(kind => kind.Tag == row.Entity.Tag));
        rows.InsertRange(to is { } at ? Position(at, rows.Count + 1) : rows.Count, added);
    }

    private sealed record TileKind(string Tag, List<ComponentData> Components, (double Width, double Height)? Box, TileAlign? Align, JsonObject? Transform);

    /// <summary>What a map did that whoever wrote it may not expect.</summary>
    public static IReadOnlyList<string> Notes(IReadOnlyList<LevelChange> changes)
    {
        var notes = new List<string>();
        foreach (var map in changes.Select(change => change.Map).OfType<LevelMap>())
        {
            foreach (var (key, tile) in map.Legend)
            {
                var kind = Kind(key, tile);
                if (kind.Transform is { } transform && transform[KeyFor(transform, "position")] != null)
                    notes.Add($"The position in map.legend['{key}'] was not used, because the cell gives it.");
                if (kind is { Align: null, Box: { } box } && (box.Width > map.TileSize || box.Height > map.TileSize))
                    notes.Add(string.Create(CultureInfo.InvariantCulture, $"'{key}' has a {box.Width}x{box.Height} box, larger than a cell of {map.TileSize}, and was centred on its cell, so it reaches into the cells around it. ")
                        + "To stand it on the floor below, give it align bottom; to start it at the cell's corner, align topLeft.");
            }
        }

        return notes;
    }

    private static TileKind Kind(string key, LevelTile tile)
    {
        var transform = (tile.Components ?? []).FirstOrDefault(component => component["type"] is JsonValue type && type.TryGetValue<string>(out var name) && name == "CTransform");
        var components = (tile.Components ?? []).Where(component => component != transform).Select(ReadComponent).ToList();
        if (string.IsNullOrWhiteSpace(tile.Tag))
            throw new OperationException($"map.legend['{key}'] needs a tag.");

        var box = components.FirstOrDefault(component => component.Type == "CBoundingBox");
        if (box == null)
            return new TileKind(tile.Tag, components, null, tile.Align, transform);

        var data = JsonNode.Parse(box.Data.GetRawText())!.AsObject();
        return data[KeyFor(data, "size")] is JsonObject size && TryNumber(size["x"], out var width) && TryNumber(size["y"], out var height)
            ? new TileKind(tile.Tag, components, (width, height), tile.Align, transform)
            : new TileKind(tile.Tag, components, null, tile.Align, transform);
    }

    private static ComponentData Offset(ComponentData component, double x, double y)
    {
        if (component.Type != "CTransform" || (x == 0 && y == 0))
            return component;

        var data = JsonNode.Parse(component.Data.GetRawText())!.AsObject();
        var key = KeyFor(data, "position");
        if (data[key] is not JsonObject position || !TryNumber(position["x"], out var left) || !TryNumber(position["y"], out var top))
            throw new OperationException("repeat needs the CTransform position to be an object like { \"x\": 0, \"y\": 0 }.");

        data[key] = new JsonObject { ["x"] = left + x, ["y"] = top + y };
        return ToComponent(component.Type, data);
    }

    private static bool TryNumber(JsonNode? node, out double number)
    {
        number = 0;
        return node is JsonValue value && value.TryGetValue(out number);
    }

    private static int Position(int to, int count) =>
        to >= 1 && to <= Math.Max(1, count) ? to - 1 : throw new OperationException($"'to' must be from 1 to {Math.Max(1, count)}, but was {to}.");

    private static List<Row> Targets(List<Row> rows, LevelChange change)
    {
        if (change.Entity is { } number)
        {
            var row = rows.FirstOrDefault(candidate => candidate.Number == number)
                ?? throw new OperationException($"There is no entity {number}. This level had {rows.Count(r => r.Number != null)} left at this point.");
            return change.Tag == null || row.Entity.Tag == change.Tag
                ? [row]
                : throw new OperationException($"Entity {number} is tagged '{row.Entity.Tag}', not '{change.Tag}'.");
        }

        if (change.Tag == null)
            throw new OperationException("Say what to act on, with 'entity' (a number) or 'tag'.");

        var tagged = rows.Where(row => row.Entity.Tag == change.Tag).ToList();
        if (tagged.Count > 0)
            return tagged;

        var tags = rows.Select(row => row.Entity.Tag).Distinct().Order(StringComparer.Ordinal).ToArray();
        throw new OperationException($"No entity is tagged '{change.Tag}'. Tags in this level: {(tags.Length == 0 ? "none" : string.Join(", ", tags.Take(30)))}.");
    }

    private static void Set(EntityData entity, JsonObject component)
    {
        var incoming = ReadComponent(component);
        var index = entity.Components.FindIndex(existing => existing.Type == incoming.Type);
        var data = index < 0 ? [] : JsonNode.Parse(entity.Components[index].Data.GetRawText())!.AsObject();

        foreach (var property in incoming.Data.EnumerateObject())
        {
            var key = KeyFor(data, property.Name);
            if (property.Value.ValueKind == JsonValueKind.Null)
                data.Remove(key);
            else
                data[key] = JsonNode.Parse(property.Value.GetRawText());
        }

        if (index < 0)
            entity.Components.Add(ToComponent(incoming.Type, data));
        else
            entity.Components[index] = ToComponent(incoming.Type, data);
    }

    // The format ignores case in property names, so "Position" and "position" are one property.
    private static string KeyFor(JsonObject data, string name) =>
        data.Select(property => property.Key).FirstOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;

    private static ComponentData ReadComponent(JsonObject component) =>
        component["type"] is JsonValue value && value.TryGetValue<string>(out var type)
            ? ToComponent(type, component)
            : throw new OperationException("Every component needs a \"type\", like \"CTransform\".");

    private static ComponentData ToComponent(string type, JsonObject data) =>
        new() { Type = type, Data = JsonSerializer.SerializeToElement(data) };

    private static EntityData Copy(EntityData entity) => new() { Tag = entity.Tag, Components = [.. entity.Components] };

    private static LevelMetadata Merge(LevelMetadata current, JsonObject change)
    {
        // Through the engine's own reader, so an unknown key gets the engine's own message.
        var level = new LevelFile { Metadata = current };
        var document = JsonNode.Parse(level.ToJson())!.AsObject();
        var metadata = document["metadata"]!.AsObject();
        foreach (var (key, value) in change)
            metadata[KeyFor(metadata, key)] = value?.DeepClone();

        return Projects.ContentCheck.ParseLevel(document.ToJsonString()).Metadata;
    }
}
