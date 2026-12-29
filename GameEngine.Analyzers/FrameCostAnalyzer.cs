using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace GameEngine.Analyzers;

/// <summary>
/// GAME006 and GAME007: costly work in code that certainly runs in every frame. That is the body
/// of a scene's or system's Update, and the methods of the same type it reaches, leaving out
/// everything behind a condition, after an early return or inside a lambda.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class FrameCostAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [Rules.LoadsEveryFrame, Rules.WalksEveryEntity];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            if (EngineTypes.Find(start.Compilation) is not { } types) return;
            start.RegisterSymbolStartAction(symbol => Start(symbol, types), SymbolKind.NamedType);
        });
    }

    private static void Start(SymbolStartAnalysisContext context, EngineTypes types)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        var updates = Updates(type, types).ToList();
        if (updates.Count == 0) return;

        var methods = new ConcurrentDictionary<IMethodSymbol, MethodCosts>(SymbolEqualityComparer.Default);
        context.RegisterOperationBlockAction(block =>
        {
            if (block.OwningSymbol is not IMethodSymbol method || !EngineTypes.Is(method.ContainingType, type)) return;
            var body = block.OperationBlocks.FirstOrDefault(operation => operation.Kind == OperationKind.Block);
            if (body != null) methods[method] = MethodCosts.Of(body, types, type);
        });
        context.RegisterSymbolEndAction(end => Report(end, updates, methods));
    }

    private static IEnumerable<IMethodSymbol> Updates(INamedTypeSymbol type, EngineTypes types)
    {
        if (EngineTypes.Inherits(type, types.Scene))
            foreach (var method in type.GetMembers("Update").OfType<IMethodSymbol>())
                if (method is { IsOverride: true, Parameters.Length: 3 }) yield return method;

        if (types.System != null && type.AllInterfaces.Contains(types.System, SymbolEqualityComparer.Default)
            && types.System.GetMembers("Update").FirstOrDefault() is { } declared
            && type.FindImplementationForInterfaceMember(declared) is IMethodSymbol update
            && EngineTypes.Is(update.ContainingType, type))
            yield return update;
    }

    private static void Report(SymbolAnalysisContext context, List<IMethodSymbol> updates,
        ConcurrentDictionary<IMethodSymbol, MethodCosts> methods)
    {
        foreach (var update in updates)
        {
            var reached = new HashSet<(ISymbol Method, bool InLoop)>();
            var pending = new Stack<(IMethodSymbol Method, bool InLoop)>();
            pending.Push((update, false));
            while (pending.Count > 0)
            {
                var (method, inLoop) = pending.Pop();
                if (!methods.TryGetValue(method, out var costs) || !reached.Add((method, inLoop))) continue;
                foreach (var (called, calledInLoop) in costs.Calls) pending.Push((called, inLoop || calledInLoop));
            }

            string name = $"{update.ContainingType.Name}.Update";
            foreach (var method in methods)
            {
                bool once = reached.Contains((method.Key, false));
                bool looped = reached.Contains((method.Key, true));
                if (once)
                    foreach (var (what, location) in method.Value.Loads)
                        context.ReportDiagnostic(Diagnostic.Create(Rules.LoadsEveryFrame, location, what, name));
                if (!once && !looped) continue;
                foreach (var (location, find, inLoop) in method.Value.Walks)
                {
                    string? message = find != null
                        ? $"{name} walks every entity in every frame to pick some out. {find} returns just those, from a cache."
                        : looped || inLoop
                            ? $"{name} walks every entity again for each pass of a loop, in every frame. Walk them once before "
                              + "the loop, or ask for the ones you need with GetEntitiesWithComponents<T1, T2>(), which is cached."
                            : null;
                    if (message != null) context.ReportDiagnostic(Diagnostic.Create(Rules.WalksEveryEntity, location, message));
                }
            }
        }
    }
}
