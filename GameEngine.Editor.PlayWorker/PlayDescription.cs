using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using GameEngine.Core;
using GameEngine.Core.Components;
using SkiaSharp;

namespace GameEngine.Editor.PlayWorker;

internal sealed class PlayDescription(Engine engine, Scene scene, PlayView view)
{
    private const int FewEnoughToDescribe = 3;

    public JsonObject ToJson(long tick, double seconds, string? problem)
    {
        var entities = engine.EntityManager.GetEntities();
        var state = new JsonObject
        {
            ["scene"] = scene.GetType().Name,
            ["size"] = $"{scene.VirtualWidth}x{scene.VirtualHeight}",
            ["tick"] = tick,
            ["seconds"] = Math.Round(seconds, 3),
            ["healthy"] = engine.Fault == null && problem == null
        };

        if (engine.Fault is { } fault)
        {
            state["fault"] = new JsonObject
            {
                ["message"] = fault.ToString(),
                ["where"] = new JsonArray([.. UserFrames(fault.Exception).Select(frame => JsonValue.Create(frame))])
            };
        }

        if (problem != null)
            state["problem"] = problem;

        if (Members(scene, typeof(Scene)) is { Count: > 0 } sceneState)
            state["sceneState"] = sceneState;

        state["entityCounts"] = Counts(entities, out var tagsNotShown);
        if (tagsNotShown > 0)
            state["tagsNotShown"] = tagsNotShown;
        state["entities"] = Describe(entities, out var notDescribed);
        if (notDescribed > 0)
            state["entitiesNotDescribed"] = notDescribed;
        state["stateHash"] = Hash(entities);
        return state;
    }

    public static void AddTimings(JsonObject state, List<double> ticks, long allocatedBytes, double? drawMilliseconds)
    {
        var timings = new JsonObject();
        if (ticks.Count > 0)
        {
            var sorted = ticks.Order().ToArray();
            timings["ticks"] = ticks.Count;
            timings["averageMs"] = Math.Round(ticks.Average(), 3);
            timings["p95Ms"] = Math.Round(sorted[(int)((sorted.Length - 1) * 0.95)], 3);
            timings["worstMs"] = Math.Round(sorted[^1], 3);
            timings["allocatedBytesPerTick"] = allocatedBytes / ticks.Count;
        }

        if (drawMilliseconds is { } draw)
            timings["softwareDrawMs"] = Math.Round(draw, 3);

        if (timings.Count > 0)
            state["performance"] = timings;
    }

    public static void AddLogs(JsonObject state, PlayLog log, SoundRecorder sounds)
    {
        var (lines, dropped) = log.Take();
        if (lines.Length > 0)
            state["log"] = new JsonArray([.. lines.Select(line => JsonValue.Create(line))]);
        if (dropped > 0)
            state["olderLogLinesDropped"] = dropped;

        var played = sounds.Take();
        if (played.Length > 0)
            state["sounds"] = new JsonArray([.. played.Select(sound => JsonValue.Create(sound))]);
    }

    private const int MaxTags = 100;

    private static JsonObject Counts(IReadOnlyList<Entity> entities, out int notShown)
    {
        var counts = new JsonObject();
        var groups = entities.GroupBy(entity => entity.Tag).OrderBy(group => group.Key, StringComparer.Ordinal).ToList();
        notShown = Math.Max(0, groups.Count - MaxTags);
        foreach (var group in groups.Take(MaxTags))
            counts[group.Key] = group.Count();
        return counts;
    }

    // Tags with many entities are only counted unless asked for; what is left out here is what
    // was asked for and did not fit.
    private JsonArray Describe(IReadOnlyList<Entity> entities, out int notDescribed)
    {
        var groups = entities.GroupBy(entity => entity.Tag);
        var chosen = view.Tags != null
            ? groups.Where(group => view.Tags.Contains(group.Key))
            : groups.Where(group => group.Count() <= FewEnoughToDescribe);

        var wanted = chosen.SelectMany(group => group).OrderBy(entity => entity.Id).ToList();
        var limit = view.Limit ?? 20;
        notDescribed = Math.Max(0, wanted.Count - limit);
        return new JsonArray([.. wanted.Take(limit).Select(Describe)]);
    }

    private static JsonNode Describe(Entity entity)
    {
        var described = new JsonObject { ["id"] = entity.Id, ["tag"] = entity.Tag };
        if (!entity.Active)
            described["active"] = false;

        foreach (var component in entity.Components.Values.OrderBy(component => component.GetType().Name, StringComparer.Ordinal))
            described[component.GetType().Name] = WithoutDefaults(Members(component, typeof(Component)));

        // Where its picture ends up, which follows from four other values in three places.
        if (Drawn(entity) is { } drawn)
            described["CAnimation"]!["drawn"] = new JsonObject
            {
                ["x"] = Number(drawn.Left), ["y"] = Number(drawn.Top), ["width"] = Number(drawn.Width), ["height"] = Number(drawn.Height)
            };

        return described;
    }

    // A game keeps the engine it was made with, and one before 0.1.5 has none of these. Named directly,
    // they would stop every such game from playing.
    private static readonly Func<CAnimation, Vec2>? OffsetOf = Reader<Vec2>("Offset");
    private static readonly Func<CAnimation, bool>? IsFlippedAcross = Reader<bool>("FlipX");
    private static readonly Func<CAnimation, bool>? IsFlippedDown = Reader<bool>("FlipY");

    private static Func<CAnimation, T>? Reader<T>(string name) =>
        typeof(CAnimation).GetProperty(name)?.GetMethod?.CreateDelegate<Func<CAnimation, T>>();

    internal static SKRect? Drawn(Entity entity)
    {
        if (!entity.TryGetComponent<CAnimation>(out var animation) || !animation.ShouldDraw || !entity.TryGetComponent<CTransform>(out var transform))
            return null;

        var size = SpriteGeometry.DrawSize(new Vec2(animation.Animation.frameWidth, animation.Animation.frameHeight), transform.Scale);
        var middle = entity.Center + (OffsetOf?.Invoke(animation) ?? default);
        return SKRect.Create((float)(middle.X - size.X / 2), (float)(middle.Y - size.Y / 2), (float)size.X, (float)size.Y);
    }

    /// <summary>
    /// Pictures far larger than the screen, which are mostly painted at double size to look sharp and
    /// then not scaled down. With a camera a large picture is a world to move through.
    /// </summary>
    public IEnumerable<string> TooLarge()
    {
        const float far = 1.5f;
        const int plain = 4;
        var entities = engine.EntityManager.GetEntities();
        if (entities.Any(entity => entity.TryGetComponent<CCamera>(out _)))
            yield break;

        foreach (var group in entities.GroupBy(entity => entity.Tag))
        {
            foreach (var entity in group)
            {
                if (Drawn(entity) is not { } drawn || drawn.Width < far * scene.VirtualWidth || drawn.Height < far * scene.VirtualHeight
                    || (entity.TryGetComponent<CAnimation>(out var picture) && picture.Animation.frameWidth <= plain))
                    continue;

                yield return string.Create(CultureInfo.InvariantCulture,
                    $"The picture of '{group.Key}' is drawn {drawn.Width:0}x{drawn.Height:0}, and the screen is {scene.VirtualWidth}x{scene.VirtualHeight}, so most of it cannot be seen. A picture painted larger to look sharp needs a CTransform.Scale that brings it back, such as 0.5 for double size.");
                break;
            }
        }
    }

    /// <summary>
    /// What collides and can be seen to, but is drawn far larger than its box. Heroes then stand in walls,
    /// and nobody can tell what will hit them. Only what is painted counts, not the clear margin around it.
    /// </summary>
    public IEnumerable<string> LargerThanTheyAre()
    {
        const double far = 2;
        const int small = 12;
        foreach (var group in engine.EntityManager.GetEntities().GroupBy(entity => entity.Tag))
        {
            if (group.First() is not { } entity || Drawn(entity) is not { } drawn || !entity.TryGetComponent<CBoundingBox>(out var box) || box.Width < small || box.Height < small)
                continue;

            var painted = Painted(entity.GetComponent<CAnimation>(), drawn);
            if (painted.Width < far * box.Width || painted.Height < far * box.Height || IsAtTheFeet(box, entity, painted))
                continue;

            var scale = entity.GetComponent<CTransform>().Scale;
            yield return string.Create(CultureInfo.InvariantCulture,
                $"'{group.Key}' is seen {painted.Width:0}x{painted.Height:0}, but its box is {box.Width:0}x{box.Height:0}, so it overlaps walls and is hit by what does not seem to touch it. ")
                + (scale.X != 1 || scale.Y != 1
                    ? string.Create(CultureInfo.InvariantCulture, $"Its picture is {entity.GetComponent<CAnimation>().Animation.frameWidth}x{entity.GetComponent<CAnimation>().Animation.frameHeight}, and CTransform.Scale multiplies that by {scale.X:0.##}. Leave the scale at 1, or make the box fit.")
                    : "Draw the picture smaller, or make the box fit.");
        }
    }

    // Seen from above and the front, as in most adventures, a box at the feet or the trunk is how it should be.
    private static bool IsAtTheFeet(CBoundingBox box, Entity entity, SKRect painted)
    {
        var around = SpriteGeometry.BoxBounds(entity.GetComponent<CTransform>().Position, box.Size);
        return Math.Abs(around.Bottom - painted.Bottom) <= .15 * painted.Height && Math.Abs(around.MidX - painted.MidX) <= .25 * painted.Width;
    }

    private static SKRect Painted(CAnimation picture, SKRect drawn)
    {
        var frame = picture.GetSourceRect();
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = (int)frame.Top; y < (int)frame.Bottom; y++)
            for (int x = (int)frame.Left; x < (int)frame.Right; x++)
                if (picture.Texture.GetPixel(x, y).Alpha > 40)
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }

        if (right < 0)
            return SKRect.Empty;

        float across = drawn.Width / frame.Width, down = drawn.Height / frame.Height;
        float fromLeft = IsFlippedAcross?.Invoke(picture) == true ? frame.Right - 1 - right : left - frame.Left;
        float fromTop = IsFlippedDown?.Invoke(picture) == true ? frame.Bottom - 1 - bottom : top - frame.Top;
        return SKRect.Create(drawn.Left + fromLeft * across, drawn.Top + fromTop * down, (right - left + 1) * across, (bottom - top + 1) * down);
    }

    /// <summary>A game that is one picture, painted by its own code. The engine has nothing to work with then.</summary>
    public IEnumerable<string> PaintedInOne(bool isRepainted)
    {
        if (isRepainted && WholePicture(engine, scene) is { } entity)
            yield return $"The whole game is one picture on '{entity.Tag}', which its code paints anew again and again. The engine cannot move, collide, sort or light anything in it, levels and the editor stay empty, and it stutters in a browser. "
                + "engine_reference 'look' has a complete scene that looks as good with entities: paint what stands still once, with PixelCanvas, and give the rest entities of their own.";
    }

    /// <summary>What fills the screen in a scene that has hardly anything else.</summary>
    internal static Entity? WholePicture(Engine engine, Scene scene)
    {
        const int hardlyAny = 2;
        var entities = engine.EntityManager.GetEntities();
        return entities.Count > hardlyAny ? null : entities.FirstOrDefault(entity =>
            Drawn(entity) is { } drawn && drawn.Width > .8 * scene.VirtualWidth && drawn.Height > .8 * scene.VirtualHeight);
    }

    /// <summary>Velocities that nothing acts on. The game runs, and what should fly stands still.</summary>
    public IEnumerable<string> NotMoving() =>
        engine.EntityManager.GetEntities()
            .Where(entity => entity.TryGetComponent<CTransform>(out var body) && (body.Velocity.X != 0 || body.Velocity.Y != 0) && !entity.TryGetComponent<CMovement>(out _))
            .Select(entity => entity.Tag).Distinct()
            .Select(tag => $"'{tag}' has a velocity but no CMovement, so the engine does not move it. A body that just flies takes new CMovement(0, its top speed). If the scene moves it itself, all is well.");

    // Nearly every entity has these values, and repeating them hides the ones that matter.
    private static readonly Dictionary<string, string> Defaults = new()
    {
        ["scale"] = """{"x":1,"y":1}""",
        ["velocity"] = """{"x":0,"y":0}""",
        ["rotation"] = "0",
        ["layer"] = "0",
        ["shouldDraw"] = "true",
        ["textAlign"] = "\"Center\""
    };

    private static JsonObject WithoutDefaults(JsonObject members)
    {
        foreach (var (name, value) in members.ToArray())
        {
            if (value != null && Defaults.TryGetValue(name, out var usual) && value.ToJsonString() == usual)
                members.Remove(name);
        }

        return members;
    }

    // Only values a reader can act on: numbers, flags, text and vectors. Bitmaps, paints and
    // whatever else a component holds would be noise at best.
    private static JsonObject Members(object owner, Type stopAt)
    {
        var values = new JsonObject();
        for (var type = owner.GetType(); type != null && type != stopAt && type != typeof(object); type = type.BaseType)
        {
            const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;

            foreach (var field in type.GetFields(declared))
                Add(values, field.Name, field.FieldType, () => field.GetValue(owner));

            foreach (var property in type.GetProperties(declared))
            {
                if (property.CanRead && property.GetIndexParameters().Length == 0 && property.GetMethod!.IsPublic)
                    Add(values, property.Name, property.PropertyType, () => property.GetValue(owner));
            }
        }

        return values;
    }

    private static readonly string[] NotWorthReporting =
        ["PreviousPosition", "VirtualWidth", "VirtualHeight", "FrameActivity", "Width", "Height"];

    private static void Add(JsonObject values, string name, Type type, Func<object?> read)
    {
        if (values.ContainsKey(name) || NotWorthReporting.Contains(name))
            return;

        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(nint) || underlying == typeof(nuint))
            return;

        if (!underlying.IsPrimitive && !underlying.IsEnum && underlying != typeof(string)
            && underlying != typeof(decimal) && underlying != typeof(Vec2))
            return;

        object? value;
        try
        {
            value = read();
        }
        catch (TargetInvocationException exception)
        {
            value = $"threw {exception.InnerException?.GetType().Name}";
        }

        values[char.ToLowerInvariant(name[0]) + name[1..]] = value switch
        {
            null => null,
            Vec2 vector => new JsonObject { ["x"] = Number(vector.X), ["y"] = Number(vector.Y) },
            bool flag => flag,
            string text => Shortened.To(text, 300),
            float or double or decimal => Number(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
            Enum or char => value.ToString(),
            ulong large => large,
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture)
        };
    }

    private static JsonNode Number(double value) =>
        double.IsFinite(value) ? JsonValue.Create(Math.Round(value, 3)) : JsonValue.Create(value.ToString(CultureInfo.InvariantCulture));

    private static IEnumerable<string> UserFrames(Exception exception)
    {
        var cause = exception;
        while (cause.InnerException != null)
            cause = cause.InnerException;

        return (cause.StackTrace ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(frame => !frame.Contains("GameEngine.Editor.PlayWorker"))
            .Take(8);
    }

    // Two runs of the same replay that end on the same hash behaved the same way.
    private string Hash(IReadOnlyList<Entity> entities)
    {
        var text = new StringBuilder();
        foreach (var entity in entities)
        {
            text.Append(CultureInfo.InvariantCulture, $"{entity.Tag}|{entity.Active}");
            if (entity.TryGetComponent<CTransform>(out var transform))
                text.Append(CultureInfo.InvariantCulture,
                    $"|{transform.Position.X:R},{transform.Position.Y:R},{transform.Velocity.X:R},{transform.Velocity.Y:R},{transform.Rotation:R}");
            if (entity.TryGetComponent<CText>(out var label))
                text.Append('|').Append(label.Text);
            text.Append('\n');
        }

        text.Append(Members(scene, typeof(Scene)).ToJsonString());
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }
}
