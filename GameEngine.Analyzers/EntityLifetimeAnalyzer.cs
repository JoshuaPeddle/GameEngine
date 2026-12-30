using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

/// <summary>
/// GAME005: setting Active back to true, which does not return an entity to the world. It does
/// take back a removal from earlier in the same frame, and is harmless on an entity that was just
/// created, so it is let pass where either may have come first, here or in a method that calls this.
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
                if (!symbol.Symbol.DeclaringSyntaxReferences.Any(part => Mentions(part, "Active", symbol.CancellationToken))) return;
                var members = new ConcurrentDictionary<ISymbol, Member>(SymbolEqualityComparer.Default);
                symbol.RegisterOperationBlockAction(block => members[block.OwningSymbol] = Member.Of(block.OperationBlocks, types));
                symbol.RegisterSymbolEndAction(end =>
                {
                    foreach (var member in members)
                        foreach (var revival in member.Value.Revivals)
                            if (IsCertain(member.Key, revival, members))
                                end.ReportDiagnostic(Diagnostic.Create(Rules.CannotRevive, revival.Syntax.GetLocation()));
                });
            }, SymbolKind.NamedType);
        });
    }

    private static bool Mentions(SyntaxReference part, string word, CancellationToken cancellation)
    {
        var text = part.SyntaxTree.GetText(cancellation);
        return text.ToString(part.Span).IndexOf(word, StringComparison.Ordinal) >= 0;
    }

    private static bool IsCertain(ISymbol member, ISimpleAssignmentOperation revival, ConcurrentDictionary<ISymbol, Member> members)
    {
        var receiver = ((IPropertyReferenceOperation)revival.Target).Instance;
        if (receiver == null) return false;
        receiver = EngineTypes.Unwrap(receiver);
        if (receiver is IInvocationOperation) return false;

        // What a parameter holds is known only by callers, and only a private method's are all here.
        if (receiver is IParameterReferenceOperation && member.DeclaredAccessibility != Accessibility.Private) return false;
        return !MayFollowRemovalOrCreation(member, revival, members, new(SymbolEqualityComparer.Default));
    }

    private static bool MayFollowRemovalOrCreation(ISymbol member, IOperation at, ConcurrentDictionary<ISymbol, Member> members, HashSet<ISymbol> visited)
    {
        if (!members.TryGetValue(member, out var body)) return false;
        if (body.Changes.Any(change => change.CanComeBefore(at) || at.DescendantsAndSelf().Contains(change))) return true;
        if (body.Calls.Any(call => call.CanComeBefore(at) && Changes(call.TargetMethod.OriginalDefinition, members, new(SymbolEqualityComparer.Default)))) return true;
        return visited.Add(member) && members.Any(caller => caller.Value.Calls.Any(call =>
            SymbolEqualityComparer.Default.Equals(call.TargetMethod.OriginalDefinition, member)
            && MayFollowRemovalOrCreation(caller.Key, call, members, visited)));
    }

    private static bool Changes(ISymbol method, ConcurrentDictionary<ISymbol, Member> members, HashSet<ISymbol> visited) =>
        visited.Add(method) && members.TryGetValue(method, out var body)
        && (body.Changes.Count > 0 || body.Calls.Any(call => Changes(call.TargetMethod.OriginalDefinition, members, visited)));

    /// <summary>What one method does to entities, and the methods it calls.</summary>
    private sealed class Member
    {
        public List<ISimpleAssignmentOperation> Revivals { get; } = [];
        public List<IInvocationOperation> Calls { get; } = [];

        /// <summary>Removals of an entity, and expressions that make a new one.</summary>
        public List<IOperation> Changes { get; } = [];

        public static Member Of(ImmutableArray<IOperation> blocks, EngineTypes types)
        {
            var member = new Member();
            foreach (var operation in blocks.SelectMany(block => block.DescendantsAndSelf()))
            {
                if (operation is IInvocationOperation call) member.Calls.Add(call);
                if (operation is ISimpleAssignmentOperation { Value.ConstantValue: { HasValue: true, Value: true } } assignment && IsActive(assignment.Target, types))
                    member.Revivals.Add(assignment);
                else if (IsChange(operation, types)) member.Changes.Add(operation);
            }

            return member;
        }

        private static bool IsActive(IOperation target, EngineTypes types) =>
            target is IPropertyReferenceOperation { Property.Name: "Active" } property && EngineTypes.Is(property.Property.ContainingType, types.Entity);

        private static bool IsChange(IOperation operation, EngineTypes types) => operation switch
        {
            IAssignmentOperation assignment => IsActive(assignment.Target, types),
            IInvocationOperation call => (call.TargetMethod.Name == "Destroy" && EngineTypes.Is(call.TargetMethod.ContainingType, types.Entity))
                || (call.TargetMethod.Name == "CreateEntity" && EngineTypes.Is(call.TargetMethod.ContainingType, types.EntityManager)),
            _ => false
        };
    }
}
