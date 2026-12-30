using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// One thing a variable that holds code can hold: a lambda or a named method.
internal sealed record HeldCode(ExpressionSyntax Written, AnonymousFunctionExpressionSyntax? Lambda, IMethodSymbol? Method);

// Answers "what can this run?" for code kept in a variable, by finding everything the game puts
// there. `Open` means something else may be in it too.
internal sealed class DelegateSources(CodeModel code)
{
    // Which names are written to and called where, kept per file so an edit only rereads its own.
    private sealed class Places
    {
        public ILookup<string, (ExpressionSyntax Target, ExpressionSyntax? Value)> Writes { get; }
        public ILookup<string, SyntaxNode> Calls { get; }
        public ILookup<string, ExpressionSyntax> Passed { get; }
        // `list[0] = x`: what is put into a place inside the variable.
        public ILookup<string, (ExpressionSyntax Target, ExpressionSyntax Value)> Slots { get; }

        public Places(SyntaxNode root)
        {
            var writes = new List<(string, (ExpressionSyntax, ExpressionSyntax?))>();
            var calls = new List<(string, SyntaxNode)>();
            var passed = new List<(string, ExpressionSyntax)>();
            var slots = new List<(string, (ExpressionSyntax, ExpressionSyntax))>();
            foreach (var node in root.DescendantNodes())
            {
                if (node is IdentifierNameSyntax or MemberAccessExpressionSyntax && node.Parent is ArgumentSyntax or EqualsValueClauseSyntax or AssignmentExpressionSyntax or ReturnStatementSyntax or ConditionalExpressionSyntax or BinaryExpressionSyntax) passed.Add((Name(node), (ExpressionSyntax)node));
                switch (node)
                {
                    case AssignmentExpressionSyntax { Left: TupleExpressionSyntax into } a:
                        foreach (var part in into.Arguments) writes.Add((Name(part.Expression), (part.Expression, null)));
                        break;
                    case AssignmentExpressionSyntax { Left: ElementAccessExpressionSyntax slot } a: slots.Add((Name(slot.Expression), (slot.Expression, a.Right))); break;
                    case AssignmentExpressionSyntax a when !a.IsKind(SyntaxKind.SubtractAssignmentExpression): writes.Add((Name(a.Left), (a.Left, a.Right))); break;
                    case ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword } given: writes.Add((Name(given.Expression), (given.Expression, null))); break;
                    case RefExpressionSyntax taken: writes.Add((Name(taken.Expression), (taken.Expression, null))); break;
                    case InvocationExpressionSyntax call: calls.Add((Name(call.Expression), call)); break;
                    case ObjectCreationExpressionSyntax made: calls.Add((Name(made.Type), made)); break;
                    case ImplicitObjectCreationExpressionSyntax or ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax: calls.Add(("new", node)); break;
                }
            }
            Passed = passed.ToLookup(p => p.Item1, p => p.Item2);
            Slots = slots.ToLookup(p => p.Item1, p => p.Item2);
            Writes = writes.ToLookup(w => w.Item1, w => w.Item2);
            Calls = calls.ToLookup(c => c.Item1, c => c.Item2);
        }
    }

    private static readonly ConditionalWeakTable<SyntaxNode, Places> Files = [];
    private readonly Dictionary<ISymbol, (IReadOnlyList<HeldCode> Held, bool Open)> known = new(SymbolEqualityComparer.Default);
    private readonly HashSet<ISymbol> searching = new(SymbolEqualityComparer.Default);

    private static string Name(SyntaxNode node) => node switch
    {
        SimpleNameSyntax name => name.Identifier.Text,
        MemberAccessExpressionSyntax m => m.Name.Identifier.Text,
        MemberBindingExpressionSyntax m => m.Name.Identifier.Text,
        QualifiedNameSyntax q => q.Right.Identifier.Text,
        AliasQualifiedNameSyntax q => q.Name.Identifier.Text,
        ParenthesizedExpressionSyntax p => Name(p.Expression),
        ExpressionSyntax e when CodeModel.Strip(e) != e => Name(CodeModel.Strip(e)),
        _ => ""
    };

    private IEnumerable<Places> All() => code.Compilation.SyntaxTrees.Select(t => Files.GetValue(t.GetRoot(code.Cancel), root => new Places(root)));

    // Whether the only thing the game ever does with a method is give its name away here.
    public bool OnlyUse(IMethodSymbol method, ExpressionSyntax name) => All().All(f => f.Calls[method.Name].All(c => !Refers(c, method)) && f.Passed[method.Name].All(p => CodeModel.Strip(p) == name || !Refers(p, method)));

    private bool Refers(SyntaxNode node, IMethodSymbol method) => SymbolEqualityComparer.Default.Equals((code.Symbol(node) as IMethodSymbol)?.OriginalDefinition, method.OriginalDefinition);

    // The variable or value a call runs: `later()`, `later?.Invoke()`, `later.Invoke()`.
    public static ExpressionSyntax Called(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberBindingExpressionSyntax => CodeModel.Receiver(call) ?? call.Expression,
        MemberAccessExpressionSyntax { Name.Identifier.Text: "Invoke" } invoke => invoke.Expression,
        _ => call.Expression
    };

    public (IReadOnlyList<HeldCode> Held, bool Open) Of(ExpressionSyntax value)
    {
        var held = new List<HeldCode>();
        bool open = Collect(value, held);
        return (held.DistinctBy(h => (object?)h.Lambda ?? h.Method!.OriginalDefinition, Same.Comparer).ToList(), open);
    }

    private sealed class Same : IEqualityComparer<object>
    {
        public static readonly Same Comparer = new();
        bool IEqualityComparer<object>.Equals(object? a, object? b) => a is ISymbol x && b is ISymbol y ? SymbolEqualityComparer.Default.Equals(x, y) : ReferenceEquals(a, b);
        public int GetHashCode(object value) => value is ISymbol symbol ? SymbolEqualityComparer.Default.GetHashCode(symbol) : RuntimeHelpers.GetHashCode(value);
    }

    // Adds what an expression can stand for. True when there may be more.
    private bool Collect(ExpressionSyntax value, List<HeldCode> held)
    {
        value = CodeModel.Strip(value);
        switch (value)
        {
            case AnonymousFunctionExpressionSyntax lambda: held.Add(new HeldCode(value, lambda, null)); return false;
            case LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression } or DefaultExpressionSyntax: return false;
            case CastExpressionSyntax cast: return Collect(cast.Expression, held);
            case ConditionalExpressionSyntax either: return Collect(either.WhenTrue, held) | Collect(either.WhenFalse, held);
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression or (int)SyntaxKind.AddExpression } both: return Collect(both.Left, held) | Collect(both.Right, held);
            case AssignmentExpressionSyntax kept: return Collect(kept.Right, held);
            case BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var only] } when code.Type(value)?.TypeKind == TypeKind.Delegate: return Collect(only.Expression, held);
            case InvocationExpressionSyntax call when code.Symbol(call) is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } made && code.IsOwn(made) && !CodeModel.IsVirtual(made) && CodeModel.BodyOf(made) is { } body:
                if (!searching.Add(made.OriginalDefinition)) return false;
                bool more = false;
                var answers = body is ExpressionSyntax arrow ? [arrow] : body.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<ReturnStatementSyntax>().Select(r => r.Expression).OfType<ExpressionSyntax>().ToList();
                foreach (var answer in answers) more |= Collect(answer, held);
                searching.Remove(made.OriginalDefinition);
                return more || answers.Count == 0;
        }
        if (TakenFrom(value) is { } collection)
        {
            var (inside, unknown) = ElementsOf(collection);
            foreach (var one in inside.Where(v => code.ConvertedType(v)?.TypeKind == TypeKind.Delegate || code.Type(v)?.TypeKind == TypeKind.Delegate)) unknown |= Collect(one, held);
            return unknown;
        }
        switch (code.Symbol(value))
        {
            case IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } method when value is not InvocationExpressionSyntax:
                held.Add(new HeldCode(value, null, method));
                return false;
            case { Kind: SymbolKind.Field or SymbolKind.Property or SymbolKind.Local or SymbolKind.Event or SymbolKind.Parameter } symbol when code.IsOwn(symbol) || symbol is ILocalSymbol or IParameterSymbol:
                var (inside, open) = In(symbol.OriginalDefinition);
                held.AddRange(inside);
                return open;
            default: return true;
        }
    }

    private (IReadOnlyList<HeldCode> Held, bool Open) In(ISymbol symbol)
    {
        if (known.TryGetValue(symbol, out var before)) return before;
        if (!searching.Add(symbol)) return ([], false);
        var held = new List<HeldCode>();
        var (values, open) = ValuesOf(symbol);
        foreach (var value in values) open |= Collect(value, held);
        searching.Remove(symbol);
        var result = ((IReadOnlyList<HeldCode>)held, open);
        // An answer found while another search is still open may be missing what that one is about to find.
        if (searching.Count == 0) known[symbol] = result;
        return result;
    }

    // Every expression whose value the game puts in a variable. `Open` when something else can too.
    public (IReadOnlyList<ExpressionSyntax> Values, bool Open) ValuesOf(ISymbol symbol)
    {
        var values = new List<ExpressionSyntax>();
        bool open = false;
        foreach (var file in All())
            foreach (var (target, value) in file.Writes[symbol.Name])
                if (SymbolEqualityComparer.Default.Equals(code.Symbol(CodeModel.Strip(target))?.OriginalDefinition, symbol)) { if (value == null) open = true; else values.Add(value); }
        foreach (var reference in symbol.DeclaringSyntaxReferences)
            switch (reference.GetSyntax(code.Cancel))
            {
                case VariableDeclaratorSyntax { Initializer.Value: { } first }: values.Add(first); break;
                case PropertyDeclarationSyntax { Initializer.Value: { } first }: values.Add(first); break;
                case PropertyDeclarationSyntax { ExpressionBody.Expression: { } first }: values.Add(first); break;
                case PropertyDeclarationSyntax { AccessorList.Accessors: var accessors } when accessors.Any(a => a.Body != null || a.ExpressionBody != null): open = true; break;
                case SingleVariableDesignationSyntax: open = true; break;
                case ForEachStatementSyntax: open = true; break;
            }
        if (symbol is IParameterSymbol parameter) open |= Given(parameter, values);
        return (values, open);
    }

    private static readonly string[] Adders = ["Add", "Enqueue", "Push", "Insert", "TryAdd", "AddFirst", "AddLast", "Append"];
    private readonly HashSet<ISymbol> opening = new(SymbolEqualityComparer.Default);

    // Every expression the game puts into a list, queue or dictionary.
    public (IReadOnlyList<ExpressionSyntax> Values, bool Open) ElementsOf(ExpressionSyntax collection)
    {
        collection = CodeModel.Strip(collection);
        var values = new List<ExpressionSyntax>();
        switch (collection)
        {
            case BaseObjectCreationExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax:
                var braces = collection switch { BaseObjectCreationExpressionSyntax o => o.Initializer, ArrayCreationExpressionSyntax a => a.Initializer, _ => ((ImplicitArrayCreationExpressionSyntax)collection).Initializer };
                foreach (var one in braces?.Expressions ?? [])
                    if (one is AssignmentExpressionSyntax keyed) values.Add(keyed.Right); else if (one is InitializerExpressionSyntax pair) values.AddRange(pair.Expressions); else values.Add(one);
                return (values, collection is BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: var given } && given.Any(g => code.Type(g.Expression)?.SpecialType == SpecialType.None));
            case CollectionExpressionSyntax listed:
                values.AddRange(listed.Elements.OfType<ExpressionElementSyntax>().Select(e => e.Expression));
                return (values, listed.Elements.Any(e => e is not ExpressionElementSyntax));
            case LiteralExpressionSyntax or DefaultExpressionSyntax: return ([], false);
            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ToList" or "ToArray" or "Where" or "OrderBy" or "Reverse" or "AsEnumerable", Expression: var from } } call when code.Symbol(call)?.ContainingType?.Name == "Enumerable": return ElementsOf(from);
        }
        if (code.Symbol(collection) is not { Kind: SymbolKind.Field or SymbolKind.Property or SymbolKind.Local or SymbolKind.Parameter } symbol) return ([], true);
        symbol = symbol.OriginalDefinition;
        if (!opening.Add(symbol)) return ([], false);
        var (made, open) = ValuesOf(symbol);
        foreach (var one in made) { var (inside, more) = ElementsOf(one); values.AddRange(inside); open |= more; }
        foreach (var file in All())
        {
            foreach (var call in Adders.SelectMany(a => file.Calls[a]).OfType<InvocationExpressionSyntax>())
                if (CodeModel.Receiver(call) is { } on && SymbolEqualityComparer.Default.Equals(code.Symbol(CodeModel.Strip(on))?.OriginalDefinition, symbol)) values.AddRange(call.ArgumentList.Arguments.Select(a => a.Expression));
            foreach (var (target, value) in file.Slots[symbol.Name])
                if (SymbolEqualityComparer.Default.Equals(code.Symbol(CodeModel.Strip(target))?.OriginalDefinition, symbol)) values.Add(value);
        }
        opening.Remove(symbol);
        return (values, open);
    }

    // Where a value that was taken out of a collection can have come from: `queue.Peek()`,
    // `list[0]`, `map.Values`, or the variable of a `foreach`.
    public ExpressionSyntax? TakenFrom(ExpressionSyntax value)
    {
        value = CodeModel.Strip(value);
        if (value is ElementAccessExpressionSyntax element && !code.IsOwn(code.Symbol(element))) return element.Expression;
        if (value is InvocationExpressionSyntax call && code.Symbol(call) is IMethodSymbol { OriginalDefinition.ReturnType.TypeKind: TypeKind.TypeParameter } method && !code.IsOwn(method) && method.MethodKind != MethodKind.DelegateInvoke) return CodeModel.Receiver(call);
        if (code.Symbol(value) is ILocalSymbol local && local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(code.Cancel) is ForEachStatementSyntax loop) return loop.Expression;
        return null;
    }

    // Everything callers pass for a parameter.
    private bool Given(IParameterSymbol parameter, List<ExpressionSyntax> values)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol method || !code.IsOwn(method)) return true;
        if (method.MethodKind is not (MethodKind.Ordinary or MethodKind.LocalFunction or MethodKind.Constructor) || CodeModel.IsVirtual(method) || method.IsOverride || parameter.IsParams) return true;
        // A method that is itself passed along can be called with anything.
        bool constructor = method.MethodKind == MethodKind.Constructor;
        bool open = !constructor && All().Any(f => f.Passed[method.Name].Any(p => Refers(p, method)));
        foreach (var file in All())
            foreach (var call in constructor ? file.Calls[method.ContainingType.Name].Concat(file.Calls["new"]) : file.Calls[method.Name])
            {
                if (!Refers(call, method)) continue;
                var arguments = call switch
                {
                    InvocationExpressionSyntax i => i.ArgumentList,
                    BaseObjectCreationExpressionSyntax o => o.ArgumentList,
                    ConstructorInitializerSyntax c => c.ArgumentList,
                    PrimaryConstructorBaseTypeSyntax p => p.ArgumentList,
                    _ => null
                };
                if (arguments != null) foreach (var (to, value) in Binding.Match(method, arguments).Where(m => SymbolEqualityComparer.Default.Equals(m.Parameter, parameter.OriginalDefinition))) values.Add(value);
            }
        return open;
    }
}
