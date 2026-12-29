using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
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
            if (EngineTypes.Find(start.Compilation) is not { ActionMapper: { } mapper }) return;
            start.RegisterOperationAction(operation => Check(operation, mapper), OperationKind.Invocation);
        });
    }

    private static void Check(OperationAnalysisContext context, INamedTypeSymbol mapper)
    {
        var call = (IInvocationOperation)context.Operation;
        if (call.TargetMethod.Name != "MapActionToComponent" || !EngineTypes.Is(call.TargetMethod.ContainingType, mapper)) return;
        if (EngineTypes.Argument(call, "oneShot")?.Value.ConstantValue is not { HasValue: true, Value: true }) return;
        if (EngineTypes.Argument(call, "updateAction") is not { } argument
            || EngineTypes.Unwrap(argument.Value) is not IDelegateCreationOperation { Target: IAnonymousFunctionOperation callback }
            || callback.Symbol.Parameters.Length != 2) return;

        var component = callback.Symbol.Parameters[0];
        var active = callback.Symbol.Parameters[1];
        if (!Mentions(callback.Body, active))
            context.ReportDiagnostic(Diagnostic.Create(Rules.RunsTwice, callback.Syntax.GetLocation()));
        else if (!Mentions(callback.Body, component) && OnlyActsWhen(active, callback.Body))
            context.ReportDiagnostic(Diagnostic.Create(Rules.UseOnPressed, callback.Syntax.GetLocation()));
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
