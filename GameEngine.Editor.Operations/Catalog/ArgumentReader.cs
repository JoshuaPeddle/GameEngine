using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameEngine.Editor.PlayWorker;

namespace GameEngine.Editor.Operations.Catalog;

/// <summary>Other words for the same thing, which callers use because other tools do.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter | AttributeTargets.Field)]
public sealed class AlsoAttribute(params string[] names) : Attribute
{
    /// <summary>One word each, or several in one text.</summary>
    public string[] Names { get; } = [.. names.SelectMany(name => name.Split(' '))];
}

/// <summary>An argument that puts what it was given into its own words before it is checked.</summary>
public interface ITidied
{
    static abstract void Tidy(JsonObject given);
}

// Assistants that never saw this schema in training guess, and they guess the common words: the
// ones of SVG, of web audio and of other editing tools. Some clients also send every value as
// text, or shorten nested schemas until there is nothing left to go by. Where only one thing can
// be meant, it is taken as that. What is left over still gets a strict check.
internal static class ArgumentReader
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();

    /// <param name="tidy">Puts the arguments as a whole into the operation's own form first.</param>
    public static JsonObject Read(IReadOnlyList<ParameterInfo> parameters, IReadOnlyDictionary<string, JsonElement> given, MethodInfo? tidy = null)
    {
        var arguments = new JsonObject();
        foreach (var (name, value) in given)
            arguments[name] = JsonSerializer.SerializeToNode(value);

        tidy?.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [arguments], null);
        Rename(arguments, [.. parameters.Select(parameter => (parameter.Name!, Words(parameter)))]);
        foreach (var parameter in parameters)
            Replace(arguments, parameter.Name!, parameter.ParameterType);
        return arguments;
    }

    /// <summary>Whether a written name is one of these words, whatever its capitals and underscores.</summary>
    public static bool Means(string written, params string[] words) =>
        words.SelectMany(word => word.Split(' ')).Any(word => Plain(word) == Plain(written));

    private static JsonNode? Read(Type type, JsonNode node)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (node is JsonValue value && type != typeof(string))
            node = value.TryGetValue<string>(out var text) ? FromText(type, text) ?? node : FromNumber(type, value) ?? node;

        // The other way round is not done: a number where text belongs is more likely to be about
        // something else, such as a line, than to be that text.
        if (type.IsArray)
        {
            var element = type.GetElementType()!;

            // One thing where a list of them belongs is a list of one.
            if (node is not JsonArray)
                node = new JsonArray(node.DeepClone());
            var items = (JsonArray)node;
            for (var index = 0; index < items.Count; index++)
            {
                if (items[index] is { } item && Read(element, item) is var read && read != item)
                    items[index] = read;
            }

            return items;
        }

        // A place written as a pair of numbers.
        if (node is JsonArray { Count: 2 } pair && type == typeof(PlayPoint))
            node = new JsonObject { ["x"] = pair[0]?.DeepClone(), ["y"] = pair[1]?.DeepClone() };

        if (node is not JsonObject properties)
            return node;

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            foreach (var name in properties.Select(property => property.Key).ToArray())
                Replace(properties, name, type.GetGenericArguments()[1]);
            return properties;
        }

        if (type.Namespace?.StartsWith("GameEngine.", StringComparison.Ordinal) != true)
            return properties;

        var known = Properties.GetOrAdd(type, one => one.GetProperties(BindingFlags.Public | BindingFlags.Instance));
        Rename(properties, [.. known.Select(property => (Name(property), Words(property)))]);
        if (type.IsAssignableTo(typeof(ITidied)))
            type.GetMethod(nameof(ITidied.Tidy), [typeof(JsonObject)])!.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [properties], null);
        foreach (var property in known)
            Replace(properties, Name(property), property.PropertyType);
        return properties;
    }

    private static void Replace(JsonObject container, string name, Type type)
    {
        if (container[name] is { } value && Read(type, value) is var read && read != value)
            container[name] = read;
    }

    private static JsonNode? FromText(Type type, string text)
    {
        if (type == typeof(bool))
            return bool.TryParse(text, out var truth) ? JsonValue.Create(truth) : null;

        if (type == typeof(int) || type == typeof(long))
            return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) ? JsonValue.Create(whole) : null;

        if (type == typeof(double) || type == typeof(float))
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? JsonValue.Create(number) : null;

        if (type.IsEnum)
            return Enum.GetNames(type).FirstOrDefault(name => Plain(name) == Plain(text)
                    || type.GetField(name)!.GetCustomAttribute<AlsoAttribute>()?.Names.Any(word => Plain(word) == Plain(text)) == true) is { } found
                ? JsonValue.Create(JsonNamingPolicy.CamelCase.ConvertName(found))
                : null;

        if (text.TrimStart() is not ['[' or '{', ..])
            return null;

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException problem) when (!type.IsArray || type.GetElementType() != typeof(string))
        {
            // Said here, because further on it would only look like the wrong kind of value.
            var line = text.Split('\n')[problem.LineNumber ?? 0];
            var before = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(line).AsSpan(0, (int)Math.Min(problem.BytePositionInLine ?? 0, Encoding.UTF8.GetByteCount(line))));
            throw new OperationException(
                $"A {(type.IsArray ? "list" : "value")} was sent as text, and that text is not valid JSON: it goes wrong just after "
                + $"'{before[^Math.Min(before.Length, 60)..]}'. Brackets that do not match are the usual reason. It can also be sent as it is, not as text.");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // 60.0 is a whole number to everyone but a JSON parser.
    private static JsonNode? FromNumber(Type type, JsonValue value) =>
        type == typeof(int) && value.GetValueKind() == JsonValueKind.Number
        && double.TryParse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        && number == Math.Floor(number) && Math.Abs(number) <= int.MaxValue
            ? JsonValue.Create((int)number)
            : null;

    private static void Rename(JsonObject given, (string Name, string[] Also)[] known)
    {
        foreach (var written in given.Select(property => property.Key).ToArray())
        {
            if (known.Any(property => property.Name == written))
                continue;

            var meant = known.FirstOrDefault(property => Plain(property.Name) == Plain(written)).Name
                ?? known.FirstOrDefault(property => property.Also.Any(word => Plain(word) == Plain(written))).Name;
            if (meant == null || given.ContainsKey(meant))
                continue;

            var value = given[written];
            given.Remove(written);
            given[meant] = value;
        }
    }

    private static string[] Words(ICustomAttributeProvider owner) =>
        owner.GetCustomAttributes(typeof(AlsoAttribute), false).OfType<AlsoAttribute>().FirstOrDefault()?.Names ?? [];

    private static string Name(PropertyInfo property) => JsonNamingPolicy.CamelCase.ConvertName(property.Name);

    private static string Plain(string word) => word.Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
}
