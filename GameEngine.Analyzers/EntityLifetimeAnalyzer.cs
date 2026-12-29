using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

/// <summary>GAME005: setting Active back to true, which does not return an entity to the world.</summary>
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
            start.RegisterOperationAction(operation =>
            {
                var assignment = (ISimpleAssignmentOperation)operation.Operation;
                if (assignment.Target is IPropertyReferenceOperation { Property.Name: "Active" } target
                    && EngineTypes.Is(target.Property.ContainingType, types.Entity)
                    && assignment.Value.ConstantValue is { HasValue: true, Value: true })
                    operation.ReportDiagnostic(Diagnostic.Create(Rules.CannotRevive, assignment.Syntax.GetLocation()));
            }, OperationKind.SimpleAssignment);
        });
    }
}
