using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using GameEngine.Core;
using GameEngine.Core.Components;

namespace GameEngine.Editor.Operations.Reference;

// What someone needs to know to write a game without seeing the engine's source: short guides
// for the ideas, and the assembly itself for the details, so signatures cannot go stale.
public static class EngineReference
{
    private const string Folder = "reference/";

    private static readonly Assembly Engine = typeof(Engine).Assembly;

    // Games draw with SkiaSharp too, in a version newer than most descriptions of it.
    private static readonly Type[] Documented = [.. Engine.GetExportedTypes(), .. typeof(SkiaSharp.SKPaint).Assembly.GetExportedTypes()];

    private static readonly Dictionary<Type, string> Keywords = new()
    {
        [typeof(void)] = "void", [typeof(bool)] = "bool", [typeof(int)] = "int", [typeof(long)] = "long",
        [typeof(float)] = "float", [typeof(double)] = "double", [typeof(string)] = "string",
        [typeof(object)] = "object", [typeof(byte)] = "byte"
    };

    public static IReadOnlyList<string> Topics { get; } =
        [.. typeof(EngineReference).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Folder, StringComparison.Ordinal))
            .Select(name => name[Folder.Length..]).Append("components").Append("types").Order()];

    public static string Read(string topic)
    {
        if (topic.Equals("components", StringComparison.OrdinalIgnoreCase))
            return Components();
        if (topic.Equals("types", StringComparison.OrdinalIgnoreCase))
            return Types();

        using var guide = typeof(EngineReference).Assembly.GetManifestResourceStream(Folder + topic.ToLowerInvariant());
        if (guide != null)
            return new StreamReader(guide).ReadToEnd();

        var found = Documented.Where(type => Name(type).Equals(topic, StringComparison.OrdinalIgnoreCase)
            || type.Name.Equals(topic, StringComparison.OrdinalIgnoreCase)
            || type.FullName!.Equals(topic, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (found.Length > 0)
            return string.Join("\n", found.Select(Describe));

        var alike = Engine.GetExportedTypes().Select(Name)
            .Where(name => name.Contains(topic, StringComparison.OrdinalIgnoreCase)).Order().Take(10).ToArray();
        throw new OperationException(
            $"There is no topic or engine type '{topic}'. Topics: {string.Join(", ", Topics)}."
            + (alike.Length > 0 ? $" Types with that in their name: {string.Join(", ", alike)}." : string.Empty));
    }

    private static string Components()
    {
        var text = new StringBuilder("Components a level file can use. Vectors are { \"x\": 0, \"y\": 0 }.\n");
        foreach (var schema in ComponentSchemas.Known)
        {
            text.Append($"\n{schema.Type}: {schema.Summary}\n");
            foreach (var property in schema.Properties)
                text.Append($"  {property.Name} ({property.Kind.ToString().ToLowerInvariant()}{(property.Required ? ", required" : string.Empty)}): {property.Description}\n");
        }

        return text.Append("\nIn C#, add them with entity.AddComponent(new CTransform(...)). Look one up by name for its members.").ToString();
    }

    private static string Types() => string.Join("\n", Engine.GetExportedTypes()
        .Where(type => !type.IsNested)
        .GroupBy(type => type.Namespace)
        .OrderBy(group => group.Key)
        .Select(group => $"{group.Key}: {string.Join(", ", group.Select(Name).Order())}"));

    private static string Describe(Type type)
    {
        var text = new StringBuilder($"namespace {type.Namespace}\n{Kind(type)} {Name(type)}");
        var bases = new[] { type.BaseType }.Where(parent => parent != null && parent != typeof(object) && parent != typeof(ValueType) && parent != typeof(Enum))
            .Concat(type.GetInterfaces().Where(parent => parent.Assembly == Engine)).Select(parent => Name(parent!)).ToArray();
        if (bases.Length > 0)
            text.Append($" : {string.Join(", ", bases)}");
        text.Append('\n');

        if (type.IsEnum)
            return text.Append($"  {string.Join(", ", Enum.GetNames(type))}\n").ToString();

        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        foreach (var constructor in type.GetConstructors())
            text.Append($"  new {Name(type)}({Parameters(constructor)})\n");
        foreach (var field in type.GetFields(all).Where(field => field.IsPublic && !field.IsSpecialName))
            text.Append($"  {(field.IsLiteral ? "const " : field.IsStatic ? "static " : string.Empty)}{Name(field.FieldType)} {field.Name}{(field.IsLiteral ? $" = {field.GetRawConstantValue()}" : string.Empty)}\n");
        foreach (var property in type.GetProperties(all).Where(property => Visible(property.GetMethod) || Visible(property.SetMethod)))
            text.Append($"  {Modifiers(property.GetMethod ?? property.SetMethod!)}{(property.IsDefined(typeof(RequiredMemberAttribute)) ? "required " : string.Empty)}{Name(property.PropertyType)} {property.Name} {{ {(Visible(property.GetMethod) ? "get; " : string.Empty)}{(Visible(property.SetMethod) ? IsInit(property) ? "init; " : "set; " : string.Empty)}}}\n");
        foreach (var raised in type.GetEvents(all).Where(raised => Visible(raised.AddMethod)))
            text.Append($"  event {Name(raised.EventHandlerType!)} {raised.Name}\n");
        foreach (var method in type.GetMethods(all).Where(method => Visible(method) && !method.IsSpecialName && !method.Name.Contains('<')))
        {
            var generic = method.IsGenericMethod ? $"<{string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name))}>" : string.Empty;
            text.Append($"  {Modifiers(method)}{Name(method.ReturnType)} {method.Name}{generic}({Parameters(method)})\n");
        }

        foreach (var nested in type.GetNestedTypes())
            text.Append($"  nested {Kind(nested)} {Name(nested)}{(nested.IsEnum ? $": {string.Join(", ", Enum.GetNames(nested))}" : string.Empty)}\n");

        return text.ToString();
    }

    private static bool IsInit(PropertyInfo property) =>
        property.SetMethod!.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));

    private static bool Visible(MethodInfo? method) => method != null && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly);

    private static string Modifiers(MethodInfo method) =>
        (method.IsPublic ? string.Empty : "protected ")
        + (method.IsStatic ? "static " : method.IsAbstract ? "abstract "
            : method.GetBaseDefinition() != method ? "override " : method is { IsVirtual: true, IsFinal: false } ? "virtual " : string.Empty);

    private static string Kind(Type type) =>
        type.IsEnum ? "enum" : type.IsInterface ? "interface" : type.IsValueType ? "struct"
        : type is { IsAbstract: true, IsSealed: true } ? "static class" : type.IsAbstract ? "abstract class" : "class";

    private static string Parameters(MethodBase method) =>
        string.Join(", ", method.GetParameters().Select(parameter =>
            $"{Name(parameter.ParameterType)} {parameter.Name}{(parameter.HasDefaultValue ? $" = {parameter.DefaultValue ?? "null"}" : string.Empty)}"));

    private static string Name(Type type)
    {
        if (type.IsByRef)
            return "ref " + Name(type.GetElementType()!);
        if (type.IsArray)
            return Name(type.GetElementType()!) + "[]";
        if (Nullable.GetUnderlyingType(type) is { } underlying)
            return Name(underlying) + "?";
        if (Keywords.TryGetValue(type, out var keyword))
            return keyword;
        if (type is { IsNested: true, IsGenericParameter: false, DeclaringType: { } outer })
            return $"{Name(outer)}.{type.Name}";
        if (!type.IsGenericType)
            return type.Name;

        return $"{type.Name.Split('`')[0]}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>";
    }
}
