using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

/// <summary>GAME003 and GAME004: oneShot callbacks that forget, or only filter out, the release.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class InputAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Rules.RunsTwice, Rules.UseOnPressed];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (EngineTypes.Find(start.Compilation) is not { ActionMapper: { } mapper } types) return;
            var filters = new ConcurrentBag<(ITypeSymbol? Component, Diagnostic Warning)>();
            var removed = new ConcurrentDictionary<ITypeSymbol, bool>(SymbolEqualityComparer.Default);
            bool removesAny = false;

            start.RegisterOperationAction(operation =>
            {
                var call = (IInvocationOperation)operation.Operation;
                if (call.TargetMethod.Name == "RemoveComponent" && EngineTypes.Is(call.TargetMethod.ContainingType, types.Entity))
                {
                    if (call.TargetMethod.TypeArguments.FirstOrDefault() is INamedTypeSymbol component) removed[component] = true;
                    else removesAny = true;
                }
                else if (call.TargetMethod.Name == "MapActionToComponent" && EngineTypes.Is(call.TargetMethod.ContainingType, mapper))
                {
                    Check(operation, call, filters);
                }
            }, OperationKind.Invocation);

            // A binding stops when its component is removed, and OnPressed has none to lose.
            start.RegisterCompilationEndAction(end =>
            {
                if (removesAny) return;
                foreach (var (component, warning) in filters)
                    if (component is INamedTypeSymbol && !removed.ContainsKey(component)) end.ReportDiagnostic(warning);
            });
        });
    }

    private static void Check(OperationAnalysisContext context, IInvocationOperation call,
        ConcurrentBag<(ITypeSymbol?, Diagnostic)> filters)
    {
        if (EngineTypes.Argument(call, "oneShot")?.Value.ConstantValue is not { HasValue: true, Value: true }) return;
        if (EngineTypes.Argument(call, "updateAction") is not { } argument
            || EngineTypes.Unwrap(argument.Value) is not IDelegateCreationOperation { Target: IAnonymousFunctionOperation callback }
            || callback.Symbol.Parameters.Length != 2) return;

        var component = callback.Symbol.Parameters[0];
        var active = callback.Symbol.Parameters[1];
        if (!Mentions(callback.Body, active))
            context.ReportDiagnostic(Diagnostic.Create(Rules.RunsTwice, callback.Syntax.GetLocation()));
        else if (!Mentions(callback.Body, component) && OnlyActsWhen(active, callback.Body))
            filters.Add((component.Type, Diagnostic.Create(Rules.UseOnPressed, callback.Syntax.GetLocation(),
                KeysAreMappedBefore(call)
                    ? ImmutableDictionary<string, string?>.Empty.Add(Rules.KeysMappedKey, "true")
                    : ImmutableDictionary<string, string?>.Empty)));
    }

    // OnPressed throws for an action no key drives yet. Only MapKeys promises that one does, and
    // only when it certainly runs first.
    private static bool KeysAreMappedBefore(IInvocationOperation binding)
    {
        if (binding.Instance is not IPropertyReferenceOperation { Instance: { } input }
            || EngineTypes.Argument(binding, "actionName") is not { } action) return false;

        for (IOperation? inner = binding; inner?.Parent != null; inner = inner.Parent)
        {
            if (inner is IAnonymousFunctionOperation or ILocalFunctionOperation) return false;
            if (inner.Parent is not IBlockOperation block) continue;
            var earlier = block.Operations.TakeWhile(statement => statement != inner).ToList();
            if (earlier.SelectMany(statement => statement.DescendantsAndSelf()).OfType<IInvocationOperation>()
                .Any(call => call.TargetMethod.Name is "RemoveAction" or "Reset")) return false;
            foreach (var statement in earlier)
                if (statement is IExpressionStatementOperation { Operation: IInvocationOperation { TargetMethod.Name: "MapKeys", Instance: { } mapped } map }
                    && IsSame(mapped, input) && EngineTypes.Argument(map, "actionName") is { } name && IsSame(name.Value, action.Value))
                    return true;
        }

        return false;
    }

    private static bool IsSame(IOperation first, IOperation second)
    {
        first = EngineTypes.Unwrap(first);
        second = EngineTypes.Unwrap(second);
        if (EngineTypes.ConstantString(first) is { } text) return text == EngineTypes.ConstantString(second);
        return (first, second) switch
        {
            (IParameterReferenceOperation a, IParameterReferenceOperation b) => SymbolEqualityComparer.Default.Equals(a.Parameter, b.Parameter),
            (ILocalReferenceOperation a, ILocalReferenceOperation b) => SymbolEqualityComparer.Default.Equals(a.Local, b.Local),
            (IFieldReferenceOperation a, IFieldReferenceOperation b) => SymbolEqualityComparer.Default.Equals(a.Field, b.Field),
            (IPropertyReferenceOperation a, IPropertyReferenceOperation b) => SymbolEqualityComparer.Default.Equals(a.Property, b.Property),
            _ => false
        };
    }

    private static bool Mentions(IOperation body, IParameterSymbol parameter) => body.Descendants()
        .OfType<IParameterReferenceOperation>()
        .Any(reference => SymbolEqualityComparer.Default.Equals(reference.Parameter, parameter));

    private static bool OnlyActsWhen(IParameterSymbol active, IBlockOperation body)
    {
        var statements = body.Operations.Where(statement => !statement.IsImplicit).ToList();
        return statements.Count == 1 && statements[0] is IConditionalOperation { WhenFalse: null } filter
            && Requires(filter.Condition) && !Mentions(filter.WhenTrue, active);

        bool Requires(IOperation condition) => EngineTypes.Unwrap(condition) switch
        {
            IParameterReferenceOperation reference => SymbolEqualityComparer.Default.Equals(reference.Parameter, active),
            IBinaryOperation { OperatorKind: BinaryOperatorKind.ConditionalAnd } both =>
                Requires(both.LeftOperand) && !Mentions(both.RightOperand, active),
            _ => false
        };
    }
}
