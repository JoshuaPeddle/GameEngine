using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// A method that runs in pieces, and the call on the way that decides how many of them, if any.
internal sealed record Pieces(IMethodSymbol Method, string? Limit);

// Answers "which `yield` methods run when this is asked for its next value?". Calling such a
// method runs nothing; asking what it returned does, however far that has travelled since.
internal sealed class Sequences(CodeModel code, DelegateSources stored)
{
    private static readonly HashSet<string> Limits = ["Take", "TakeWhile", "Zip", "Index"];
    private readonly Dictionary<ISymbol, bool> asked = new(SymbolEqualityComparer.Default);
    private readonly HashSet<ISymbol> searching = new(SymbolEqualityComparer.Default);
    private bool? any;

    // Whether the game has methods that run in pieces at all. Without any, nothing can hide in one.
    public bool Any => any ??= code.Compilation.SyntaxTrees.Any(t => t.GetRoot(code.Cancel).DescendantNodes().Any(n => n is YieldStatementSyntax && !t.FilePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)));

    public static bool IsSequence(ITypeSymbol? type) => type is INamedTypeSymbol { Name: "IEnumerable" or "IEnumerator" or "IAsyncEnumerable" or "IAsyncEnumerator", TypeKind: TypeKind.Interface };

    // `Open` means the value may come from somewhere this search does not reach.
    public (IReadOnlyList<Pieces> Held, bool Open) Of(ExpressionSyntax value)
    {
        var held = new List<Pieces>();
        bool open = Collect(value, null, held);
        return (held.DistinctBy(h => h.Method, SymbolEqualityComparer.Default).ToList(), open && Any);
    }

    private bool Collect(ExpressionSyntax value, string? limit, List<Pieces> held)
    {
        value = CodeModel.Strip(value);
        switch (value)
        {
            case BaseObjectCreationExpressionSyntax when Own(value, limit, held): return false;
            case LiteralExpressionSyntax or DefaultExpressionSyntax or BaseObjectCreationExpressionSyntax or CollectionExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax: return false;
            case CastExpressionSyntax cast: return Collect(cast.Expression, limit, held);
            case ConditionalExpressionSyntax either: return Collect(either.WhenTrue, limit, held) | Collect(either.WhenFalse, limit, held);
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } both: return Collect(both.Left, limit, held) | Collect(both.Right, limit, held);
            case AssignmentExpressionSyntax kept: return Collect(kept.Right, limit, held);
            case ConditionalAccessExpressionSyntax maybe: return Collect(maybe.WhenNotNull, limit, held);
            case QueryExpressionSyntax query: return Collect(query.FromClause.Expression, limit, held);
            case InvocationExpressionSyntax call: return Called(call, limit, held);
        }
        var symbol = code.Symbol(value);
        if (symbol is IPropertySymbol { GetMethod: { } getter } && code.IsIterator(getter)) { held.Add(new Pieces(getter, limit)); return false; }
        if (Own(value, limit, held)) return false;
        if (code.Type(value) is { } type && !IsSequence(type)) return false;
        if (stored.TakenFrom(value) is { } collection)
        {
            var (inside, unknown) = stored.ElementsOf(collection);
            foreach (var one in inside.Where(v => IsSequence(code.Type(v)))) unknown |= Collect(one, limit, held);
            return unknown;
        }
        if (symbol is not (IFieldSymbol or IPropertySymbol or ILocalSymbol or IParameterSymbol)) return true;
        // A tuple or a pair can carry one along; the engine and the library have none of their own.
        if (!code.IsOwn(symbol) && symbol is not (ILocalSymbol or IParameterSymbol)) return ((symbol as IFieldSymbol)?.OriginalDefinition.Type ?? (symbol as IPropertySymbol)?.OriginalDefinition.Type)?.TypeKind == TypeKind.TypeParameter || symbol.ContainingType is { IsTupleType: true } or { IsAnonymousType: true };
        if (!searching.Add(symbol.OriginalDefinition)) return false;
        var (values, open) = stored.ValuesOf(symbol.OriginalDefinition);
        foreach (var one in values) open |= Collect(one, limit, held);
        searching.Remove(symbol.OriginalDefinition);
        return open;
    }

    // An object of the game's own kind that can be gone through runs its own code for that.
    private bool Own(ExpressionSyntax value, string? limit, List<Pieces> held)
    {
        if (code.Type(value) is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } type || !code.IsOwn(type)) return false;
        foreach (var contract in type.AllInterfaces.Where(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T))
            foreach (var target in code.Implementations(contract.GetMembers("GetEnumerator").OfType<IMethodSymbol>().First(), type)) held.Add(new Pieces(target, limit));
        return true;
    }

    private bool Called(InvocationExpressionSyntax call, string? limit, List<Pieces> held)
    {
        if (code.Symbol(call) is not IMethodSymbol method) return true;
        if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            var (inside, open) = stored.Of(DelegateSources.Called(call));
            foreach (var one in inside)
                if (one.Method != null && code.IsIterator(one.Method)) held.Add(new Pieces(one.Method.OriginalDefinition, limit));
                else if (one.Lambda?.ExpressionBody is { } body) open |= Collect(body, limit, held);
                else open = true;
            return open;
        }
        if (stored.TakenFrom(call) is { } collection)
        {
            var (inside, open) = stored.ElementsOf(collection);
            foreach (var one in inside.Where(v => IsSequence(code.Type(v)))) open |= Collect(one, limit, held);
            return open;
        }
        if (!code.IsOwn(method))
        {
            // The engine and the library never hand back the game's own code, except what they were given.
            bool passes = method.Name is "GetEnumerator" or "GetAsyncEnumerator" || method.ContainingType?.ToDisplayString() is "System.Linq.Enumerable" or "System.Linq.AsyncEnumerable" && IsLazy(method);
            if (!passes) return false;
            string? through = Limits.Contains(method.Name) ? Words.Lower(method.Name) : limit;
            bool open = CodeModel.Receiver(call) is { } on && code.Type(on) is not INamedTypeSymbol { TypeKind: TypeKind.Error } && Collect(on, through, held);
            foreach (var argument in call.ArgumentList.Arguments) if (IsSequence(code.ConvertedType(argument.Expression))) open |= Collect(argument.Expression, through, held);
            return open;
        }
        bool more = false;
        foreach (var (target, _) in code.Targets(method, CodeModel.Receiver(call), null))
        {
            if (code.IsIterator(target)) { held.Add(new Pieces(target, limit)); continue; }
            if (!searching.Add(target)) continue;
            foreach (var answer in Answers(target)) more |= Collect(answer, limit, held);
            searching.Remove(target);
        }
        return more;
    }

    // What a method in pieces still does when it is ended before its last piece.
    public bool HasAfterwards(IMethodSymbol method) => CodeModel.BodyOf(method)?.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).Any(n => n is FinallyClauseSyntax or UsingStatementSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }) == true;

    // Library calls that only wrap a sequence give back an interface; the ones that go through it
    // give back a value, a list or an array.
    public static bool IsLazy(IMethodSymbol method) => method.ReturnType.TypeKind == TypeKind.Interface && method.Name != "ToLookup";

    // `Where`, `Select` and the like: they run nothing until their own result is asked for values.
    public bool IsWrapper(InvocationExpressionSyntax call) => code.Symbol(call) is IMethodSymbol method && method.ContainingType?.ToDisplayString() is "System.Linq.Enumerable" or "System.Linq.AsyncEnumerable" && IsLazy(method);

    private static IEnumerable<ExpressionSyntax> Answers(IMethodSymbol method) => CodeModel.BodyOf(method) switch
    {
        ExpressionSyntax arrow => [arrow],
        { } body => body.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<ReturnStatementSyntax>().Select(r => r.Expression).OfType<ExpressionSyntax>(),
        _ => []
    };

    // False only when it is certain that nobody will ask: the value is dropped, or kept somewhere
    // that is never read.
    public bool IsEverAsked(ExpressionSyntax started)
    {
        SyntaxNode at = started;
        while (true)
        {
            if (at.Parent is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax or CastExpressionSyntax) at = at.Parent;
            // Wrapping a sequence in another asks nothing of it either.
            else if (at.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax wrap } on && on.Expression == at && IsWrapper(wrap)) at = wrap;
            else break;
        }
        var keeper = at.Parent switch
        {
            ExpressionStatementSyntax => null,
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declared } => code.Declared(declared),
            AssignmentExpressionSyntax { Parent: ExpressionStatementSyntax } kept when kept.Right == at => code.Symbol(kept.Left),
            _ => started.SyntaxTree == null ? null : (ISymbol?)code.Compilation.Assembly
        };
        if (keeper is null or IDiscardSymbol) return false;
        if (keeper is not ILocalSymbol && !(keeper is IFieldSymbol or IPropertySymbol && keeper.DeclaredAccessibility == Accessibility.Private)) return true;
        keeper = keeper.OriginalDefinition;
        if (asked.TryGetValue(keeper, out bool known)) return known;
        var places = keeper is ILocalSymbol ? [started.FirstAncestorOrSelf<MemberDeclarationSyntax>()!] : keeper.ContainingType.DeclaringSyntaxReferences.Select(r => r.GetSyntax(code.Cancel));
        return asked[keeper] = places.SelectMany(p => p.DescendantNodes()).OfType<IdentifierNameSyntax>().Any(id => id.Identifier.Text == keeper.Name && !CodeModel.IsOnlyWritten(id) && SymbolEqualityComparer.Default.Equals(code.Symbol(id)?.OriginalDefinition, keeper));
    }
}
