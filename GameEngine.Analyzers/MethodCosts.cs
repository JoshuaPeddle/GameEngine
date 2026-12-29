using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace GameEngine.Analyzers;

/// <summary>What one method certainly does each time it runs.</summary>
internal sealed class MethodCosts
{
    private static readonly HashSet<string> SkiaLoads =
    [
        "SKBitmap.Decode", "SKImage.FromEncodedData", "SKCodec.Create", "SKTypeface.FromFile", "SKTypeface.FromStream",
        "SKSurface.Create"
    ];

    private readonly EngineTypes types;
    private readonly INamedTypeSymbol owner;

    private MethodCosts(EngineTypes types, INamedTypeSymbol owner) => (this.types, this.owner) = (types, owner);

    public List<(string What, Location Location)> Loads { get; } = [];
    public List<(IMethodSymbol Method, bool InLoop)> Calls { get; } = [];

    /// <summary>Walks over every entity, with the query that would find the same ones if there is one.</summary>
    public List<(Location Location, string? Query, bool InLoop)> Walks { get; } = [];

    public static MethodCosts Of(IOperation body, EngineTypes types, INamedTypeSymbol owner)
    {
        var costs = new MethodCosts(types, owner);
        costs.Visit(body, new Place(Certain: true, LoopIsCertain: false));
        return costs;
    }

    // Certain: reached every time the method runs. LoopIsCertain: inside a loop that is.
    private readonly record struct Place(bool Certain, bool LoopIsCertain)
    {
        public bool Counts => Certain || LoopIsCertain;
        public Place Maybe => new(false, LoopIsCertain);
        public Place Repeated => new(false, Certain || LoopIsCertain);
    }

    private void Visit(IOperation? operation, Place place)
    {
        switch (operation)
        {
            case null or IAnonymousFunctionOperation or ILocalFunctionOperation:
                return;
            case IBlockOperation block:
                foreach (var statement in block.Operations)
                {
                    Visit(statement, place);
                    if (MayLeave(statement)) place = place.Maybe;
                }

                return;
            case IConditionalOperation condition:
                Visit(condition.Condition, place);
                Visit(condition.WhenTrue, place.Maybe);
                Visit(condition.WhenFalse, place.Maybe);
                return;
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr } either:
                Visit(either.LeftOperand, place);
                Visit(either.RightOperand, place.Maybe);
                return;
            case ICoalesceOperation coalesce:
                Visit(coalesce.Value, place);
                Visit(coalesce.WhenNull, place.Maybe);
                return;
            case ICoalesceAssignmentOperation assignment:
                Visit(assignment.Target, place);
                Visit(assignment.Value, place.Maybe);
                return;
            case IConditionalAccessOperation access:
                Visit(access.Operation, place);
                Visit(access.WhenNotNull, place.Maybe);
                return;
            case ISwitchOperation or ISwitchExpressionOperation or ICatchClauseOperation:
                VisitChildren(operation, place.Maybe);
                return;
            case IForEachLoopOperation loop:
                if (types.IsWorldList(loop.Collection)) Walk(loop.Collection, QueryFor(loop), place);
                else Visit(loop.Collection, place);
                Visit(loop.Body, place.Repeated);
                return;
            case ILoopOperation:
                VisitChildren(operation, place.Repeated);
                return;
            case IObjectCreationOperation creation:
                if (creation.Type is { } type && Creates(type)) Load($"new {type.Name}", creation, place);
                VisitChildren(creation, place);
                return;
            case IInvocationOperation call:
                Call(call, place);
                VisitChildren(call, place);
                return;
            default:
                VisitChildren(operation, place);
                return;
        }
    }

    private void VisitChildren(IOperation operation, Place place)
    {
        foreach (var child in operation.ChildOperations) Visit(child, place);
    }

    private void Call(IInvocationOperation call, Place place)
    {
        var method = call.TargetMethod;
        string name = $"{method.ContainingType.Name}.{method.Name}";
        if (IsLoad(method, name)) Load(name, call, place);

        if (method.IsExtensionMethod && method.ContainingType.Name == "Enumerable" && call.Arguments.Length > 0
            && types.IsWorldList(call.Arguments[0].Value))
            Walk(call.Arguments[0].Value, QueryFor(call), place);

        bool isOwn = EngineTypes.Is(method.ContainingType, owner) && !method.IsVirtual && !method.IsAbstract;
        if (isOwn && place.Counts) Calls.Add((method.OriginalDefinition, !place.Certain));
    }

    // A load inside a loop may be working through a queue that is usually empty, so only one
    // that is certain to run counts.
    private void Load(string what, IOperation operation, Place place)
    {
        if (place is { Certain: true }) Loads.Add((what, operation.Syntax.GetLocation()));
    }

    private void Walk(IOperation list, string? query, Place place)
    {
        if (place.Counts) Walks.Add((EngineTypes.Unwrap(list).Syntax.GetLocation(), query, !place.Certain));
    }

    private bool Creates(ITypeSymbol type) =>
        EngineTypes.Is(type, types.Assets)
        || type.Name == "ScaledAnimation" && type.ContainingNamespace.ToDisplayString() == "GameEngine.Core"
        || type.Name == "SKBitmap" && type.ContainingNamespace.Name == "SkiaSharp";

    private bool IsLoad(IMethodSymbol method, string name) =>
        method.ContainingNamespace?.ToDisplayString() switch
        {
            "SkiaSharp" => SkiaLoads.Contains(name),
            "System.IO" => method.ContainingType.Name == "File" && (method.Name.StartsWith("Read", StringComparison.Ordinal)
                || method.Name.StartsWith("Open", StringComparison.Ordinal)),
            "GameEngine.Core" => name is "Animation.AsScaledAnimation" or "AssetManifest.Load" or "IAssetSource.Open" or "Assets.Open",
            "GameEngine.Core.Utils" => name is "LevelManager.LoadLevelIntoScene" or "LevelFile.LoadFromFile",
            _ => false
        };

    private static bool MayLeave(IOperation statement) => statement.DescendantsAndSelf().Any(operation =>
        operation is IReturnOperation or IBranchOperation { BranchKind: BranchKind.GoTo }
        && !IsInsideNestedFunction(operation, statement));

    private static bool IsInsideNestedFunction(IOperation operation, IOperation limit)
    {
        for (var current = operation; current != null && current != limit; current = current.Parent)
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation) return true;
        return limit is IAnonymousFunctionOperation or ILocalFunctionOperation;
    }

    // foreach (var e in GetEntities()) { if (e.Tag == "x") ... } or { if (e.Tag != "x") continue; ... }
    private string? QueryFor(IForEachLoopOperation loop)
    {
        var first = loop.Body is IBlockOperation block ? block.Operations.FirstOrDefault() : loop.Body;
        if (first is not IConditionalOperation filter || loop.Locals.FirstOrDefault() is not { } variable) return null;

        bool skips = loop.Body is IBlockOperation && Statement(filter.WhenTrue) is IBranchOperation { BranchKind: BranchKind.Continue };
        bool wholeBody = loop.Body is not IBlockOperation { Operations.Length: > 1 } && filter.WhenFalse == null;
        return skips || wholeBody ? QueryFor(filter.Condition, variable, wanted: !skips) : null;

        static IOperation? Statement(IOperation operation) =>
            operation is IBlockOperation { Operations.Length: 1 } single ? single.Operations[0] : operation;
    }

    // GetEntities().Where(e => e.Tag == "x"), and First, Any, Count and the rest.
    private string? QueryFor(IInvocationOperation call)
    {
        if (call.Arguments.Length < 2
            || EngineTypes.Unwrap(call.Arguments[1].Value) is not IDelegateCreationOperation { Target: IAnonymousFunctionOperation filter }
            || filter.Body.Operations.FirstOrDefault() is not IReturnOperation { ReturnedValue: { } test }
            || test.Type?.SpecialType != SpecialType.System_Boolean)
            return null;
        return QueryFor(test, filter.Symbol.Parameters[0], wanted: true);
    }

    private string? QueryFor(IOperation condition, ISymbol entity, bool wanted)
    {
        switch (EngineTypes.Unwrap(condition))
        {
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not:
                return QueryFor(not.Operand, entity, !wanted);
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd } both when wanted:
                return QueryFor(both.LeftOperand, entity, wanted) ?? QueryFor(both.RightOperand, entity, wanted);
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalOr } either when !wanted:
                return QueryFor(either.LeftOperand, entity, wanted) ?? QueryFor(either.RightOperand, entity, wanted);
            case IBinaryOperation comparison when comparison.OperatorKind == (wanted ? BinaryOperatorKind.Equals : BinaryOperatorKind.NotEquals):
                var (tag, value) = types.IsTagOf(comparison.LeftOperand, out var owned)
                    ? (owned, comparison.RightOperand)
                    : types.IsTagOf(comparison.RightOperand, out owned) ? (owned, comparison.LeftOperand) : (null, null);
                return tag != null && Refers(tag, entity) && value != null ? $"GetEntitiesWithTag({value.Syntax})" : null;
            case IInvocationOperation { TargetMethod: { Name: "HasComponent" or "TryGetComponent", TypeArguments.Length: 1 } method } call
                when wanted && EngineTypes.Is(method.ContainingType, types.Entity) && call.Instance != null && Refers(call.Instance, entity)
                    && method.ReturnType.SpecialType == SpecialType.System_Boolean:
                return $"GetEntitiesWithComponents<{method.TypeArguments[0].Name}>()";
            default:
                return null;
        }
    }

    private static bool Refers(IOperation operation, ISymbol symbol) => EngineTypes.Unwrap(operation) switch
    {
        ILocalReferenceOperation local => SymbolEqualityComparer.Default.Equals(local.Local, symbol),
        IParameterReferenceOperation parameter => SymbolEqualityComparer.Default.Equals(parameter.Parameter, symbol),
        _ => false
    };
}
