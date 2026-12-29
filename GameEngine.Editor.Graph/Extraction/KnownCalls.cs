using Microsoft.CodeAnalysis;

namespace GameEngine.Editor.Graph.Extraction;

internal enum KnownCall { Pure, Wiring, Mutation, Spawn, AddComponent, RemoveComponent, Destroy, Sound, StopSounds, ChangeScene, ClearWorld }

// The calls whose meaning the reader is sure of. Anything missing here is shown as code, so
// leaving a call out costs readability and never truth.
internal static class KnownCalls
{
    private static readonly HashSet<string> ValueNamespaces = ["System.Linq", "System.Numerics", "System.Globalization", "System.Text.RegularExpressions"];
    private static readonly HashSet<string> ValueTypes =
    [
        "Math", "MathF", "String", "Char", "Convert", "Enum", "Int32", "Int64", "Single", "Double", "Decimal", "Boolean", "Byte", "TimeSpan", "DateTime", "DateTimeOffset", "Guid",
        "Object", "ValueType", "Tuple", "ValueTuple", "Nullable", "HashCode", "BitConverter", "Random", "Array", "Type", "Range", "Index", "MemoryExtensions", "Path", "SKColor", "SKRect", "SKPoint", "SKSize", "StringBuilder", "EqualityComparer", "Comparer"
    ];
    private static readonly HashSet<string> Mutators = ["Add", "AddRange", "Insert", "InsertRange", "Remove", "RemoveAt", "RemoveAll", "RemoveRange", "Clear", "Enqueue", "Dequeue", "TryDequeue", "Push", "Pop", "TryPop", "TryAdd", "Reverse", "Sort", "UnionWith", "ExceptWith", "IntersectWith", "Fill", "TryUpdate", "AddFirst", "AddLast", "RemoveFirst", "RemoveLast"];

    public static KnownCall? Kind(IMethodSymbol method)
    {
        var type = method.ContainingType;
        if (type == null) return null;
        if (CodeModel.InEngine(method)) return Engine(method, type.Name);
        string space = type.ContainingNamespace?.ToDisplayString() ?? "";
        if (space.StartsWith("System.Collections", StringComparison.Ordinal) || type.Name is "Array" && space == "System")
            return Mutators.Contains(method.Name) ? KnownCall.Mutation : KnownCall.Pure;
        if (ValueNamespaces.Contains(space)) return KnownCall.Pure;
        if (type.Name is "StringBuilder") return KnownCall.Mutation;
        if (space is "System.Text.Json" or "System.Text.Json.Nodes" && type.Name is "JsonSerializer" or "JsonNode" or "JsonDocument" && (method.Name is "Serialize" or "Deserialize" or "Parse") && !method.Parameters.Any(p => p.Type.Name.Contains("Stream", StringComparison.Ordinal) || p.Type.Name.Contains("Writer", StringComparison.Ordinal))) return KnownCall.Pure;
        if (space == "System.IO" && type.Name is "File" or "Directory" && (method.Name == "Exists" || method.Name.StartsWith("Read", StringComparison.Ordinal) || method.Name.StartsWith("Get", StringComparison.Ordinal))) return KnownCall.Pure;
        if (space == "System" && type.Name is "OperatingSystem" or "Environment" && method.Name is not ("Exit" or "FailFast" or "SetEnvironmentVariable") || space == "System.Threading" && type.Name == "Volatile" && method.Name == "Read") return KnownCall.Pure;
        if (space is "System" or "System.IO" or "System.Text" or "System.Collections.Generic" or "SkiaSharp" && ValueTypes.Contains(type.Name)) return KnownCall.Pure;
        return method.MethodKind == MethodKind.UserDefinedOperator && !method.Locations.Any(l => l.IsInSource) ? KnownCall.Pure : null;
    }

    private static KnownCall? Engine(IMethodSymbol method, string type) => (type, method.Name) switch
    {
        ("EntityManager", "CreateEntity") => KnownCall.Spawn,
        ("EntityManager", "Clear") => KnownCall.ClearWorld,
        ("EntityManager", var n) when n.StartsWith("Get", StringComparison.Ordinal) || n.StartsWith("TryGet", StringComparison.Ordinal) || n.StartsWith("Require", StringComparison.Ordinal) => KnownCall.Pure,
        ("Entity", "AddComponent" or "With") => KnownCall.AddComponent,
        ("Entity", "RemoveComponent") => KnownCall.RemoveComponent,
        ("Entity", "Destroy") => KnownCall.Destroy,
        ("Entity", "GetComponent" or "TryGetComponent" or "HasComponent" or "Capture") => KnownCall.Pure,
        ("SystemContainer", "Get" or "TryGet" or "Contains") => KnownCall.Pure,
        ("AudioSystem", "Play") => KnownCall.Sound,
        ("AudioSystem", "StopAll") => KnownCall.StopSounds,
        ("AudioSystem", "Preload" or "ConfigureSound") => KnownCall.Wiring,
        ("InputManager", "IsActionActive") => KnownCall.Pure,
        ("InputManager" or "ActionMapper", "AddAction" or "MapKeys" or "MapDirections" or "OnPressed" or "BindAction" or "BindPointerAction" or "MapActionToComponent" or "MapPointerActionToComponent") => KnownCall.Wiring,
        ("Engine", "ChangeScene" or "ResetScene") => KnownCall.ChangeScene,
        ("Scene", "ChangeScene") => KnownCall.ChangeScene,
        ("Scene", "LoadAssets") => KnownCall.Pure,
        // Timing a stretch of code changes nothing in the game.
        ("Scene" or "ScriptStats", "Measure") => KnownCall.Pure,
        ("CollisionEvent", _) => KnownCall.Pure,
        ("Assets", var n) when n.StartsWith("Get", StringComparison.Ordinal) => KnownCall.Pure,
        ("Animation", "AsScaledAnimation" or "GetSourceRect") => KnownCall.Pure,
        ("LevelManager", "CreateLoader") => KnownCall.Pure,
        ("Vec2" or "Physics" or "SpriteGeometry" or "SwipeGesture" or "ViewportTransform", _) => KnownCall.Pure,
        ("LevelFile", var n) when n.StartsWith("Load", StringComparison.Ordinal) || n.StartsWith("Parse", StringComparison.Ordinal) => KnownCall.Pure,
        _ => null
    };

    // Making one of these does nothing beyond holding a value.
    public static bool IsPlainValue(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Error) return false;
        if (type.TypeKind == TypeKind.Delegate || type.IsTupleType) return true;
        for (var current = type; current != null; current = current.BaseType) if (current.Name is "Exception" or "Component" or "Scene") return true;
        if (CodeModel.InEngine(type)) return type.Name is "Vec2" or "Assets" or "Animation" or "PointerEvent" || type.IsValueType || type.Name.EndsWith("Options", StringComparison.Ordinal);
        string space = type.ContainingNamespace?.ToDisplayString() ?? "";
        return space.StartsWith("System.Collections", StringComparison.Ordinal) || space == "System" && (ValueTypes.Contains(type.Name) || type.Name == "Lazy") || space == "System.Text" || space == "SkiaSharp" && (type.IsValueType || type.Name is "SKPaint" or "SKFont");
    }
}
