using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

/// <summary>
/// Every value a variable, field, property, parameter or method result is seen to take in this
/// project, or the fact that it may take one that is not seen. What a rule cannot trace back to
/// something written in the project, it must not judge.
/// </summary>
internal sealed class Origins(Compilation compilation, INamedTypeSymbol? assets)
{
    private readonly ConcurrentDictionary<ISymbol, ConcurrentBag<IOperation?>> values = new(SymbolEqualityComparer.Default);
    private readonly bool hasFriends = compilation.Assembly.GetAttributes()
        .Any(attribute => attribute.AttributeClass?.Name == "InternalsVisibleToAttribute");

    public void Register(CompilationStartAnalysisContext start)
    {
        start.RegisterOperationAction(context => Take(context.Operation, context.ContainingSymbol),
            OperationKind.Argument, OperationKind.VariableDeclarator, OperationKind.FieldInitializer, OperationKind.PropertyInitializer,
            OperationKind.SimpleAssignment, OperationKind.CoalesceAssignment, OperationKind.CompoundAssignment,
            OperationKind.DeconstructionAssignment, OperationKind.MethodReference, OperationKind.DeclarationPattern, OperationKind.Return);
    }

    /// <summary>The values a reference may stand for, or null when some of them cannot be seen.</summary>
    public IReadOnlyList<IOperation>? Of(IOperation reference)
    {
        var symbol = Symbol(reference);
        if (symbol == null || !IsClosed(symbol) || !values.TryGetValue(symbol, out var seen)) return null;
        var known = new List<IOperation>();
        foreach (var value in seen)
        {
            if (value == null) return null;
            known.Add(value);
        }

        return known;
    }

    private void Take(IOperation operation, ISymbol container)
    {
        switch (operation)
        {
            case IArgumentOperation { Parameter: { } parameter } argument:
                Give(parameter.OriginalDefinition, argument.Value);
                if (parameter.RefKind is RefKind.Ref or RefKind.Out) Give(Symbol(argument.Value), null);
                break;
            case IVariableDeclaratorOperation { Initializer: { } initial } declarator:
                Give(declarator.Symbol, declarator.Symbol.IsRef ? null : initial.Value);
                break;
            case IFieldInitializerOperation field:
                foreach (var initialized in field.InitializedFields) Give(initialized, field.Value);
                break;
            case IPropertyInitializerOperation property:
                foreach (var initialized in property.InitializedProperties) Give(initialized, property.Value);
                break;
            case ISimpleAssignmentOperation assignment:
                Give(Symbol(assignment.Target), assignment.IsRef ? null : assignment.Value);
                break;
            case ICoalesceAssignmentOperation assignment:
                Give(Symbol(assignment.Target), assignment.Value);
                break;
            case ICompoundAssignmentOperation assignment:
                Give(Symbol(assignment.Target), null);
                break;
            case IDeconstructionAssignmentOperation assignment:
                foreach (var target in assignment.Target.DescendantsAndSelf()) Give(Symbol(target), null);
                break;
            case IMethodReferenceOperation reference:
                foreach (var parameter in reference.Method.OriginalDefinition.Parameters) Give(parameter, null);
                break;
            case IDeclarationPatternOperation { DeclaredSymbol: { } declared }:
                Give(declared, null);
                break;
            case IReturnOperation { ReturnedValue: { } value } when !IsInNestedFunction(operation) && container is IMethodSymbol method:
                Give(method, value);
                break;
        }
    }

    private void Give(ISymbol? symbol, IOperation? value)
    {
        if (symbol != null && IsWorthKeeping(symbol)) values.GetOrAdd(symbol.OriginalDefinition, _ => []).Add(value);
    }

    // Only tags and assets are ever traced, and only through what this project declares.
    private bool IsWorthKeeping(ISymbol symbol)
    {
        var type = symbol switch
        {
            ILocalSymbol local => local.Type,
            IFieldSymbol field => field.Type,
            IParameterSymbol parameter => parameter.Type,
            IPropertySymbol property => property.Type,
            IMethodSymbol method => method.ReturnType,
            _ => null
        };
        return (type?.SpecialType == SpecialType.System_String || EngineTypes.Is(type, assets))
            && SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly);
    }

    private static bool IsInNestedFunction(IOperation operation)
    {
        for (var current = operation.Parent; current != null; current = current.Parent)
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation) return true;
        return false;
    }

    private static ISymbol? Symbol(IOperation operation) => EngineTypes.Unwrap(operation) switch
    {
        ILocalReferenceOperation local => local.Local,
        IFieldReferenceOperation field => field.Field.OriginalDefinition,
        IParameterReferenceOperation parameter => parameter.Parameter.OriginalDefinition,
        IPropertyReferenceOperation { Arguments.Length: 0 } property => IsAuto(property.Property.OriginalDefinition)
            ? property.Property.OriginalDefinition : Getter(property.Property.OriginalDefinition),
        IInvocationOperation call => call.TargetMethod.OriginalDefinition,
        _ => null
    };

    // The body of a property is kept apart from the values assigned to it.
    private static ISymbol? Getter(IPropertySymbol property) => property.GetMethod;

    private static bool IsAuto(IPropertySymbol property) => property.ContainingType.GetMembers().OfType<IFieldSymbol>()
        .Any(field => SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property));

    // Whether everything that could give this a value is in this project.
    private bool IsClosed(ISymbol symbol) => symbol switch
    {
        _ when !SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly) => false,
        ILocalSymbol local => !local.IsRef,
        IFieldSymbol field => IsPrivateHere(field),
        IPropertySymbol property => !IsReplaceable(property) && (property.SetMethod == null || IsPrivateHere(property.SetMethod)),
        IMethodSymbol method => !IsReplaceable(method) && method is { IsAsync: false, IsPartialDefinition: false },
        IParameterSymbol { ContainingSymbol: IMethodSymbol method, RefKind: RefKind.None, IsParams: false } =>
            method.MethodKind == MethodKind.LocalFunction
            || (method.MethodKind is MethodKind.Ordinary or MethodKind.Constructor && !IsReplaceable(method) && IsPrivateHere(method)),
        _ => false
    };

    private static bool IsReplaceable(ISymbol member) => member.IsVirtual || member.IsAbstract || member.IsOverride
        || member.ContainingType.TypeKind == TypeKind.Interface
        || member.ContainingType.AllInterfaces.SelectMany(type => type.GetMembers())
            .Any(declared => SymbolEqualityComparer.Default.Equals(member.ContainingType.FindImplementationForInterfaceMember(declared), member));

    private bool IsPrivateHere(ISymbol symbol)
    {
        for (var current = symbol; current is not null and not INamespaceSymbol; current = current.ContainingSymbol)
        {
            if (current.DeclaredAccessibility == Accessibility.Private) return true;
            if (current.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal) return !hasFriends;
        }

        return false;
    }
}
