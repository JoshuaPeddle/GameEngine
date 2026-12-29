using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace GameEngine.Analyzers;

internal sealed class EngineTypes
{
    private EngineTypes(Compilation compilation, INamedTypeSymbol entity, INamedTypeSymbol entityManager, INamedTypeSymbol scene)
    {
        Entity = entity;
        EntityManager = entityManager;
        Scene = scene;
        System = compilation.GetTypeByMetadataName("GameEngine.Core.ISystem");
        Assets = compilation.GetTypeByMetadataName("GameEngine.Core.Assets");
        AssetManifest = compilation.GetTypeByMetadataName("GameEngine.Core.AssetManifest");
        ActionMapper = compilation.GetTypeByMetadataName("GameEngine.Core.ActionMapper");
        CollisionEvent = compilation.GetTypeByMetadataName("GameEngine.Core.Systems.CollisionEvent");
        LevelFile = compilation.GetTypeByMetadataName("GameEngine.Core.Utils.LevelFile");
        LevelManager = compilation.GetTypeByMetadataName("GameEngine.Core.Utils.LevelManager");
    }

    public INamedTypeSymbol Entity { get; }
    public INamedTypeSymbol EntityManager { get; }
    public INamedTypeSymbol Scene { get; }
    public INamedTypeSymbol? System { get; }
    public INamedTypeSymbol? Assets { get; }
    public INamedTypeSymbol? AssetManifest { get; }
    public INamedTypeSymbol? ActionMapper { get; }
    public INamedTypeSymbol? CollisionEvent { get; }
    public INamedTypeSymbol? LevelFile { get; }
    public INamedTypeSymbol? LevelManager { get; }

    public static EngineTypes? Find(Compilation compilation) =>
        compilation.GetTypeByMetadataName("GameEngine.Core.Entity") is { } entity
        && compilation.GetTypeByMetadataName("GameEngine.Core.EntityManager") is { } manager
        && compilation.GetTypeByMetadataName("GameEngine.Core.Scene") is { } scene
            ? new EngineTypes(compilation, entity, manager, scene)
            : null;

    public static bool Is(ISymbol? symbol, INamedTypeSymbol? expected) =>
        expected != null && SymbolEqualityComparer.Default.Equals(symbol, expected);

    public bool IsTagOf(IOperation operation, out IOperation? entity)
    {
        entity = null;
        if (Unwrap(operation) is not IPropertyReferenceOperation { Property.Name: "Tag" } reference
            || !Is(reference.Property.ContainingType, Entity))
            return false;
        entity = reference.Instance;
        return true;
    }

    public bool IsWorldList(IOperation operation) =>
        Unwrap(operation) is IInvocationOperation { TargetMethod.Name: "GetEntities" } call
        && Is(call.TargetMethod.ContainingType, EntityManager);

    public static string? ConstantString(IOperation operation) =>
        operation.ConstantValue is { HasValue: true, Value: string value } ? value : null;

    public static IOperation Unwrap(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversion: operation = conversion.Operand; break;
                case IParenthesizedOperation parenthesized: operation = parenthesized.Operand; break;
                default: return operation;
            }
        }
    }

    public static IArgumentOperation? Argument(IInvocationOperation call, string parameter) =>
        call.Arguments.FirstOrDefault(argument => argument.Parameter?.Name == parameter);

    public static bool Inherits(ITypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var current = type.BaseType; current != null; current = current.BaseType)
            if (Is(current, baseType)) return true;
        return false;
    }
}
