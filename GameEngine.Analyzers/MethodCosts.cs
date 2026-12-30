using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

/// <summary>What one method certainly does each time it runs.</summary>
internal sealed class MethodCosts
{
    private static readonly HashSet<string> SkiaLoads =
        ["SKBitmap.Decode", "SKImage.FromEncodedData", "SKCodec.Create", "SKTypeface.FromFile"];

    private readonly EngineTypes types;
    private readonly INamedTypeSymbol owner;
    private readonly HashSet<ISymbol> worldLists = new(SymbolEqualityComparer.Default);
    private readonly HashSet<ISymbol> reassigned = new(SymbolEqualityComparer.Default);

    private MethodCosts(EngineTypes types, INamedTypeSymbol owner) => (this.types, this.owner) = (types, owner);

    public List<(string What, Location Location)> Loads { get; } = [];
    public List<IMethodSymbol> Calls { get; } = [];

    /// <summary>It may hand the game to another scene, so an Update that calls it may not run again.</summary>
    public bool MayLeaveScene { get; private set; }

    /// <summary>Walks over every entity to pick some out, with the query that finds the same ones.</summary>
    public List<(Location Location, string Query)> Walks { get; } = [];

    public static MethodCosts Of(IOperation body, EngineTypes types, INamedTypeSymbol owner)
    {
        var costs = new MethodCosts(types, owner);
        costs.ReadLocals(body);
        costs.Visit(body, certain: true);
        costs.MayLeaveScene = body.Descendants().OfType<IArgumentOperation>().Any(argument => costs.IsScene(argument.Parameter?.Type));
        return costs;
    }

    // Certain means reached every time the method runs. A condition, a loop or an exit that may
    // come first ends that, because how often the code then runs is not written down here.
    private void Visit(IOperation? operation, bool certain)
    {
        switch (operation)
        {
            case null or IAnonymousFunctionOperation or ILocalFunctionOperation:
                return;
            case IBlockOperation block:
                foreach (var statement in block.Operations)
                {
                    Visit(statement, certain);
                    if (MayLeave(statement)) certain = false;
                }

                return;
            case IConditionalOperation condition:
                Visit(condition.Condition, certain);
                Visit(condition.WhenTrue, certain: false);
                Visit(condition.WhenFalse, certain: false);
                return;
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr } either:
                Visit(either.LeftOperand, certain);
                Visit(either.RightOperand, certain: false);
                return;
            case ICoalesceOperation coalesce:
                Visit(coalesce.Value, certain);
                Visit(coalesce.WhenNull, certain: false);
                return;
            case ICoalesceAssignmentOperation assignment:
                Visit(assignment.Target, certain);
                Visit(assignment.Value, certain: false);
                return;
            case IConditionalAccessOperation access:
                Visit(access.Operation, certain);
                Visit(access.WhenNotNull, certain: false);
                return;
            case IForEachLoopOperation loop:
                if (IsWorldList(loop.Collection)) Walk(loop.Collection, QueryFor(loop), certain);
                else Visit(loop.Collection, certain);
                Visit(loop.Body, certain: false);
                return;
            case IForLoopOperation loop:
                if (ListWalkedBy(loop, out var counter) is { } list) Walk(list, QueryFor(loop, counter), certain);
                VisitChildren(loop, certain: false);
                return;
            case ILoopOperation or ISwitchOperation or ISwitchExpressionOperation or ICatchClauseOperation:
                VisitChildren(operation, certain: false);
                return;
            case IObjectCreationOperation creation:
                if (EngineTypes.Is(creation.Type, types.Assets) && LoadsTheSameEachTime(creation.Arguments)) Load("new Assets", creation, certain);
                VisitChildren(creation, certain);
                return;
            case IInvocationOperation call:
                Call(call, certain);
                VisitChildren(call, certain);
                return;
            default:
                VisitChildren(operation, certain);
                return;
        }
    }

    private void VisitChildren(IOperation operation, bool certain)
    {
        foreach (var child in operation.ChildOperations) Visit(child, certain);
    }

    private void Call(IInvocationOperation call, bool certain)
    {
        var method = call.TargetMethod;
        string name = $"{method.ContainingType.Name}.{method.Name}";
        if (IsLoad(method, name) && LoadsTheSameEachTime(call.Arguments)) Load(name, call, certain);

        if (method.IsExtensionMethod && method.ContainingType.Name == "Enumerable" && call.Arguments.Length > 0
            && IsWorldList(call.Arguments[0].Value))
            Walk(call.Arguments[0].Value, QueryFor(call), certain);

        bool isOwn = EngineTypes.Is(method.ContainingType, owner) && !method.IsVirtual && !method.IsAbstract;
        if (isOwn && certain) Calls.Add(method.OriginalDefinition);
    }

    // GetEntities(), or a variable that never holds anything else.
    private bool IsWorldList(IOperation list) => types.IsWorldList(list)
        || (EngineTypes.Unwrap(list) is ILocalReferenceOperation local && !reassigned.Contains(local.Local) && worldLists.Contains(local.Local));

    private void ReadLocals(IOperation body)
    {
        foreach (var operation in body.Descendants())
        {
            if (operation is IVariableDeclaratorOperation { Initializer.Value: { } value } declarator && types.IsWorldList(value)) worldLists.Add(declarator.Symbol);
            else if (operation is IAssignmentOperation { Target: ILocalReferenceOperation target }) reassigned.Add(target.Local);
            else if (operation is IArgumentOperation { Parameter.RefKind: not RefKind.None, Value: ILocalReferenceOperation passed }) reassigned.Add(passed.Local);
        }
    }

    private bool IsScene(ITypeSymbol? type) => type is INamedTypeSymbol named
        && (EngineTypes.Is(named, types.Scene) || EngineTypes.Inherits(named, types.Scene));

    // A path that can change may be a loading screen working through a list, or a slide show.
    private static bool LoadsTheSameEachTime(ImmutableArray<IArgumentOperation> arguments) =>
        arguments.FirstOrDefault(argument => argument.Parameter?.Type.SpecialType == SpecialType.System_String) is { } path
        && EngineTypes.ConstantString(path.Value) != null;

    private void Load(string what, IOperation operation, bool certain)
    {
        if (certain) Loads.Add((what, operation.Syntax.GetLocation()));
    }

    private void Walk(IOperation list, string? query, bool certain)
    {
        if (certain && query != null) Walks.Add((EngineTypes.Unwrap(list).Syntax.GetLocation(), query));
    }

    private static bool IsLoad(IMethodSymbol method, string name) =>
        method.ContainingNamespace?.ToDisplayString() switch
        {
            "SkiaSharp" => SkiaLoads.Contains(name),
            "System.IO" => method.ContainingType.Name == "File" && method.Name.StartsWith("ReadAll", StringComparison.Ordinal),
            "GameEngine.Core" => name is "AssetManifest.Load" or "IAssetSource.Open" or "Assets.Open",
            "GameEngine.Core.Utils" => name is "LevelManager.LoadLevelIntoScene" or "LevelFile.LoadFromFile",
            _ => false
        };

    private static bool MayLeave(IOperation statement) => statement.DescendantsAndSelf().Any(operation =>
        !IsInsideNestedFunction(operation, statement)
        && (operation is IReturnOperation or IThrowOperation || (operation is IBranchOperation branch && !statement.DescendantsAndSelf().Contains(TargetOf(branch)))));

    private static IOperation? TargetOf(IBranchOperation branch)
    {
        for (var current = branch.Parent; current != null; current = current.Parent)
        {
            bool isTarget = current switch
            {
                ILoopOperation loop => SymbolEqualityComparer.Default.Equals(branch.Target, loop.ExitLabel)
                    || SymbolEqualityComparer.Default.Equals(branch.Target, loop.ContinueLabel),
                ISwitchOperation choice => SymbolEqualityComparer.Default.Equals(branch.Target, choice.ExitLabel),
                _ => false
            };
            if (isTarget) return current;
        }

        return null;
    }

    private static bool IsInsideNestedFunction(IOperation operation, IOperation limit)
    {
        for (var current = operation; current != null && current != limit; current = current.Parent)
            if (current is IAnonymousFunctionOperation or ILocalFunctionOperation) return true;
        return limit is IAnonymousFunctionOperation or ILocalFunctionOperation;
    }

    // for (int i = 0; i < all.Count; i++), going through every entity in turn.
    private IOperation? ListWalkedBy(IForLoopOperation loop, out ILocalSymbol counter)
    {
        counter = null!;
        if (loop.Condition is not IBinaryOperation { OperatorKind: BinaryOperatorKind.LessThan, LeftOperand: ILocalReferenceOperation { Local: var local } } test
            || EngineTypes.Unwrap(test.RightOperand) is not IPropertyReferenceOperation { Property.Name: "Count", Instance: { } list }
            || !IsWorldList(list)) return null;

        counter = local;
        bool startsAtZero = loop.Before.SelectMany(statement => statement.DescendantsAndSelf()).OfType<IVariableDeclaratorOperation>()
            .Any(declarator => IsLocal(declarator.Symbol) && declarator.Initializer?.Value.ConstantValue is { HasValue: true, Value: 0 });
        bool stepsByOne = loop.AtLoopBottom.Length == 1 && loop.AtLoopBottom[0].DescendantsAndSelf().OfType<IIncrementOrDecrementOperation>()
            .Any(step => step.Kind == OperationKind.Increment && step.Target is ILocalReferenceOperation target && IsLocal(target.Local));
        bool skips = loop.Body.DescendantsAndSelf().Any(operation => operation switch
        {
            IIncrementOrDecrementOperation { Target: ILocalReferenceOperation target } => IsLocal(target.Local),
            IAssignmentOperation { Target: ILocalReferenceOperation target } => IsLocal(target.Local),
            IArgumentOperation { Parameter.RefKind: not RefKind.None, Value: ILocalReferenceOperation target } => IsLocal(target.Local),
            _ => false
        });
        return startsAtZero && stepsByOne && !skips ? list : null;

        bool IsLocal(ILocalSymbol other) => SymbolEqualityComparer.Default.Equals(other, local);
    }

    // if (all[i].Tag == "x"), or the same with var e = all[i]; first.
    private string? QueryFor(IForLoopOperation loop, ILocalSymbol counter)
    {
        var statements = StatementsOf(loop.Body);
        if (statements.FirstOrDefault() is IVariableDeclarationGroupOperation { Declarations.Length: 1 } group && group.Declarations[0].Declarators.Length == 1
            && group.Declarations[0].Declarators[0] is { Initializer.Value: { } value } declarator && IsElement(value))
            return QueryFor(statements.Skip(1).ToList(), operation => Refers(operation, declarator.Symbol));
        return QueryFor(statements, IsElement);

        bool IsElement(IOperation operation) => EngineTypes.Unwrap(operation) is IPropertyReferenceOperation { Property.IsIndexer: true, Instance: { } list } element
            && IsWorldList(list) && Refers(element.Arguments[0].Value, counter);
    }

    private string? QueryFor(IForEachLoopOperation loop) => loop.Locals.FirstOrDefault() is { } variable
        ? QueryFor(StatementsOf(loop.Body), operation => Refers(operation, variable)) : null;

    private static IReadOnlyList<IOperation> StatementsOf(IOperation body) => body is IBlockOperation block ? block.Operations : [body];

    // { if (e.Tag == "x") ... } or { if (e.Tag != "x") continue; ... }
    private string? QueryFor(IReadOnlyList<IOperation> statements, Func<IOperation, bool> isEntity)
    {
        if (statements.FirstOrDefault() is not IConditionalOperation filter) return null;
        var then = StatementsOf(filter.WhenTrue);
        bool skips = then.Count == 1 && then[0] is IBranchOperation { BranchKind: BranchKind.Continue };
        bool wholeBody = statements.Count == 1 && filter.WhenFalse == null;
        return skips || wholeBody ? QueryFor(filter.Condition, isEntity, wanted: !skips) : null;
    }

    // GetEntities().Where(e => e.Tag == "x"), and First, Any, Count and the rest.
    private string? QueryFor(IInvocationOperation call)
    {
        if (call.Arguments.Length < 2
            || EngineTypes.Unwrap(call.Arguments[1].Value) is not IDelegateCreationOperation { Target: IAnonymousFunctionOperation filter }
            || filter.Body.Operations.FirstOrDefault() is not IReturnOperation { ReturnedValue: { } test }
            || test.Type?.SpecialType != SpecialType.System_Boolean)
            return null;
        return QueryFor(test, operation => Refers(operation, filter.Symbol.Parameters[0]), wanted: true);
    }

    private string? QueryFor(IOperation condition, Func<IOperation, bool> isEntity, bool wanted)
    {
        switch (EngineTypes.Unwrap(condition))
        {
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not:
                return QueryFor(not.Operand, isEntity, !wanted);
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd } both when wanted:
                return QueryFor(both.LeftOperand, isEntity, wanted) ?? QueryFor(both.RightOperand, isEntity, wanted);
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalOr } either when !wanted:
                return QueryFor(either.LeftOperand, isEntity, wanted) ?? QueryFor(either.RightOperand, isEntity, wanted);
            case IBinaryOperation comparison when comparison.OperatorKind == (wanted ? BinaryOperatorKind.Equals : BinaryOperatorKind.NotEquals):
                var (tag, value) = types.IsTagOf(comparison.LeftOperand, out var owned)
                    ? (owned, comparison.RightOperand)
                    : types.IsTagOf(comparison.RightOperand, out owned) ? (owned, comparison.LeftOperand) : (null, null);
                return tag != null && isEntity(tag) && value != null ? $"GetEntitiesWithTag({value.Syntax})" : null;
            case IIsPatternOperation match when types.IsTagOf(match.Value, out var tagged) && tagged != null && isEntity(tagged):
                var pattern = match.Pattern is INegatedPatternOperation negated && !wanted ? negated.Pattern : wanted ? match.Pattern : null;
                return pattern is IConstantPatternOperation constant ? $"GetEntitiesWithTag({constant.Value.Syntax})" : null;
            case IInvocationOperation { TargetMethod: { Name: "HasComponent" or "TryGetComponent", TypeArguments.Length: 1 } method } call
                when wanted && EngineTypes.Is(method.ContainingType, types.Entity) && call.Instance != null && isEntity(call.Instance)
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
