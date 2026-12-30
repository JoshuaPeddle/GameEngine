using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace GameEngine.Analyzers;

/// <summary>Works out which manifests an Assets can have come from.</summary>
internal sealed class ManifestSources(EngineTypes types, Origins origins)
{
    /// <summary>The paths, or null when one of them cannot be known.</summary>
    public HashSet<string>? PathsOf(IOperation assets)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        return Follow(assets, paths, []) && paths.Count > 0 ? paths : null;
    }

    private bool Follow(IOperation? assets, HashSet<string> paths, HashSet<IOperation> followed)
    {
        if (assets == null) return false;
        assets = EngineTypes.Unwrap(assets);
        if (!followed.Add(assets)) return true;
        switch (assets)
        {
            case { ConstantValue: { HasValue: true, Value: null } }:
                return true;
            case IInvocationOperation { TargetMethod.Name: "LoadAssets" } call when EngineTypes.Is(call.TargetMethod.ContainingType, types.Scene):
                return TakePath(call.Arguments[0].Value, paths);
            case IObjectCreationOperation creation when EngineTypes.Is(creation.Type, types.Assets):
                return TakePath(creation.Arguments[0].Value, paths);
            case ICoalesceOperation coalesce:
                return Follow(coalesce.Value, paths, followed) && Follow(coalesce.WhenNull, paths, followed);
            case IConditionalOperation choice:
                return Follow(choice.WhenTrue, paths, followed) && Follow(choice.WhenFalse, paths, followed);
            case ICoalesceAssignmentOperation assignment:
                return Follow(assignment.Target, paths, followed) && Follow(assignment.Value, paths, followed);
            case ISimpleAssignmentOperation assignment:
                return Follow(assignment.Value, paths, followed);
            default:
                return origins.Of(assets) is { } values && values.All(value => Follow(value, paths, followed));
        }
    }

    private static bool TakePath(IOperation path, HashSet<string> paths)
    {
        if (EngineTypes.ConstantString(path) is not { } known) return false;
        paths.Add(known);
        return true;
    }
}
