using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using GameEngine.Core;

namespace GameEngine.Editor.Graph.Worker;

// Writes out everything the game has in memory that the game's own code can reach: its objects,
// its entities, its lists, its dice and which methods its delegates hold. Two runs that are the
// same run give the same text.
internal sealed class StateDigest(Assembly game)
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private const int MaxDepth = 40;

    private readonly Dictionary<Type, FieldInfo[]> fields = [];

    public string Hash(Engine engine, Scene scene) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Describe(engine, scene))));

    public string Describe(Engine engine, Scene scene)
    {
        var text = new StringBuilder();
        var seen = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        Write("scene", scene, 0);
        foreach (var entity in engine.EntityManager.GetEntities()) Write("entity", entity, 0);
        foreach (var type in game.GetTypes().Where(t => t.Name != SharedLayout.Probe && !t.ContainsGenericParameters && !IsGenerated(t)).OrderBy(t => t.FullName, StringComparer.Ordinal))
            foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !f.IsLiteral && !f.IsInitOnly))
                Write($"{type.FullName}.{field.Name}", field.GetValue(null), 0);
        // Each run has a folder of its own, and a game may remember where that is.
        return Environment.GetEnvironmentVariable("SCENE_LOGIC_RUN") is { Length: > 0 } run ? text.Replace(run, "<run>").ToString() : text.ToString();

        void Line(int depth, string name, string value) => text.Append(' ', depth).Append(name).Append(": ").Append(value).Append('\n');

        void Write(string name, object? value, int depth)
        {
            if (value == null) { Line(depth, name, "null"); return; }
            var type = value.GetType();
            if (type.IsPrimitive || type.IsEnum || value is string or decimal or DateTime or TimeSpan or Guid)
            {
                Line(depth, name, value switch { double d => d.ToString("R", CultureInfo.InvariantCulture), float f => f.ToString("R", CultureInfo.InvariantCulture), IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => value.ToString() ?? "" });
                return;
            }
            if (value is Delegate held)
            {
                Line(depth, name, string.Join(" + ", held.GetInvocationList().Select(d => d.Method.DeclaringType?.Name + "." + d.Method.Name)));
                return;
            }
            if (value is Type or MemberInfo or Assembly || depth > MaxDepth) { Line(depth, name, type.Name); return; }
            if (!type.IsValueType)
            {
                if (seen.TryGetValue(value, out int id)) { Line(depth, name, "#" + id); return; }
                seen[value] = seen.Count;
            }
            if (!IsRead(type)) { Line(depth, name, type.Name); return; }
            Line(depth, name, type.Name);
            if (value is IEnumerable items && type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
            {
                int index = 0;
                foreach (var item in items) Write($"[{index++}]", item, depth + 1);
                return;
            }
            if (value is Entity entity)
            {
                Line(depth + 1, "tag", entity.Tag);
                Line(depth + 1, "active", entity.Active.ToString());
            }
            foreach (var field in Of(type)) Write(field.Name, field.GetValue(value), depth + 1);
        }
    }

    // The game's own types, the engine's entities and plain data, and the library's containers.
    // The rest of the engine is machinery that differs between runs without the game noticing.
    private bool IsRead(Type type) => type.Assembly == game || typeof(Entity).IsAssignableFrom(type) || typeof(GameEngine.Core.Component).IsAssignableFrom(type)
        || type.Assembly == typeof(Engine).Assembly && (type.IsValueType || type.Name is "ComponentMap" or "Animation")
        || type.IsArray || typeof(Random).IsAssignableFrom(type) || type.Namespace is { } space && (space.StartsWith("System.Collections", StringComparison.Ordinal) || space == "System" && (type.IsValueType || type.Name.Contains("Random", StringComparison.Ordinal) || type.Name.Contains("Prng", StringComparison.Ordinal) || type.Name.EndsWith("Impl", StringComparison.Ordinal) || type.Name.StartsWith("Tuple", StringComparison.Ordinal)));

    private static bool IsGenerated(Type type) => type.IsDefined(typeof(CompilerGeneratedAttribute), false) || type.Name.StartsWith('<');

    private FieldInfo[] Of(Type type)
    {
        if (fields.TryGetValue(type, out var known)) return known;
        var all = new List<FieldInfo>();
        for (var at = type; at != null && at != typeof(object); at = at.BaseType)
            if (at.Assembly == game || at != typeof(Scene)) all.AddRange(at.GetFields(Fields).Where(f => !f.FieldType.IsPointer && !typeof(EntityManager).IsAssignableFrom(f.FieldType) && !typeof(Engine).IsAssignableFrom(f.FieldType)).OrderBy(f => f.Name, StringComparer.Ordinal));
        return fields[type] = all.ToArray();
    }
}
