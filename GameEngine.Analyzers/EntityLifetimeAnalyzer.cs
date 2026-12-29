using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

/// <summary>
/// GAME005: setting Active back to true, which does not return an entity to the world. It does
/// take back a removal from earlier in the same frame, so it is let pass where one can come first.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EntityLifetimeAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Rules.CannotRevive];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (EngineTypes.Find(start.Compilation) is not { } types) return;
            start.RegisterSymbolStartAction(symbol =>
            {
                var revivals = new ConcurrentBag<(IOperation Assignment, List<IMethodSymbol> CalledBefore)>();
                var removers = new ConcurrentDictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
                var calls = new ConcurrentDictionary<ISymbol, List<IMethodSymbol>>(SymbolEqualityComparer.Default);
                symbol.RegisterOperationBlockAction(block => Read(block, types, revivals, removers, calls));
                symbol.RegisterSymbolEndAction(end =>
                {
                    foreach (var (assignment, calledBefore) in revivals)
                        if (!calledBefore.Any(method => Removes(method, removers, calls, new(SymbolEqualityComparer.Default))))
                            end.ReportDiagnostic(Diagnostic.Create(Rules.CannotRevive, assignment.Syntax.GetLocation()));
                });
            }, SymbolKind.NamedType);
        });
    }

    private static void Read(OperationBlockAnalysisContext context, EngineTypes types,
        ConcurrentBag<(IOperation, List<IMethodSymbol>)> revivals, ConcurrentDictionary<ISymbol, bool> removers,
        ConcurrentDictionary<ISymbol, List<IMethodSymbol>> calls)
    {
        var operations = context.OperationBlocks.SelectMany(block => block.DescendantsAndSelf()).ToList();
        var removals = operations.Where(operation => IsRemoval(operation, types)).ToList();
        var called = operations.OfType<IInvocationOperation>().ToList();
        if (removals.Count > 0) removers[context.OwningSymbol] = true;
        calls[context.OwningSymbol] = [.. called.Select(call => call.TargetMethod.OriginalDefinition)];

        foreach (var operation in operations)
        {
            if (operation is not ISimpleAssignmentOperation { Value.ConstantValue: { HasValue: true, Value: true } } assignment
                || !IsActive(assignment.Target, types)) continue;
            if (removals.Any(removal => CanComeBefore(removal, assignment))) continue;
            revivals.Add((assignment, [.. called.Where(call => CanComeBefore(call, assignment)).Select(call => call.TargetMethod.OriginalDefinition)]));
        }
    }

    private static bool Removes(IMethodSymbol method, ConcurrentDictionary<ISymbol, bool> removers,
        ConcurrentDictionary<ISymbol, List<IMethodSymbol>> calls, HashSet<ISymbol> visited) =>
        visited.Add(method) && (removers.ContainsKey(method)
            || (calls.TryGetValue(method, out var called) && called.Any(next => Removes(next, removers, calls, visited))));

    private static bool IsActive(IOperation target, EngineTypes types) =>
        target is IPropertyReferenceOperation { Property.Name: "Active" } property && EngineTypes.Is(property.Property.ContainingType, types.Entity);

    private static bool IsRemoval(IOperation operation, EngineTypes types) => operation switch
    {
        IAssignmentOperation assignment => IsActive(assignment.Target, types)
            && assignment.Value.ConstantValue is not { HasValue: true, Value: true },
        IInvocationOperation call => call.TargetMethod.Name == "Destroy" && EngineTypes.Is(call.TargetMethod.ContainingType, types.Entity),
        _ => false
    };

    // Written earlier, or in the same loop, and not on the other side of the same if.
    private static bool CanComeBefore(IOperation first, IOperation second)
    {
        var above = Ancestors(second).ToList();
        IOperation below = first;
        foreach (var ancestor in Ancestors(first))
        {
            int shared = above.IndexOf(ancestor);
            if (shared < 0)
            {
                below = ancestor;
                continue;
            }

            var other = shared == 0 ? second : above[shared - 1];
            bool repeats = above.Skip(shared).Any(operation => operation is ILoopOperation);
            if (repeats) return true;
            if (ancestor is IConditionalOperation choice && below != choice.Condition && other != choice.Condition && below != other) return false;
            if (ancestor is ISwitchOperation or ISwitchExpressionOperation && below != other) return false;
            return first.Syntax.SpanStart < second.Syntax.SpanStart;
        }

        return first.Syntax.SpanStart < second.Syntax.SpanStart;
    }

    private static IEnumerable<IOperation> Ancestors(IOperation operation)
    {
        for (var current = operation.Parent; current != null; current = current.Parent) yield return current;
    }
}
