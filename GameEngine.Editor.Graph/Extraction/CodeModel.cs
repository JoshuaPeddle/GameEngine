using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

internal sealed class CodeModel(Compilation compilation, CancellationToken cancel)
{
    private readonly Dictionary<SyntaxTree, SemanticModel> models = [];
    private readonly Dictionary<ISymbol, bool> settled = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<INamedTypeSymbol, IReadOnlyList<INamedTypeSymbol>> concrete = new(SymbolEqualityComparer.Default);
    private List<INamedTypeSymbol>? ownTypes;

    public Compilation Compilation { get; } = compilation;
    public CancellationToken Cancel { get; } = cancel;

    private SemanticModel For(SyntaxNode node)
    {
        Cancel.ThrowIfCancellationRequested();
        if (!models.TryGetValue(node.SyntaxTree, out var model)) models[node.SyntaxTree] = model = Compilation.GetSemanticModel(node.SyntaxTree);
        return model;
    }

    // Only a symbol the compiler settled on: a guess among candidates would be shown as fact.
    public ISymbol? Symbol(SyntaxNode node)
    {
        // The right side of `x is Stage.Won` is parsed as a type name even when it is a constant.
        if (node is QualifiedNameSyntax { Parent: BinaryExpressionSyntax } name)
            return For(node).GetSpeculativeSymbolInfo(node.SpanStart, SyntaxFactory.ParseExpression(name.ToString()), SpeculativeBindingOption.BindAsExpression).Symbol;
        var info = For(node).GetSymbolInfo(node);
        return info.Symbol ?? (info.CandidateReason == CandidateReason.MemberGroup && info.CandidateSymbols.Length == 1 ? info.CandidateSymbols[0] : null);
    }

    public ISymbol? Declared(SyntaxNode node) => For(node).GetDeclaredSymbol(node, Cancel);
    public ITypeSymbol? Type(ExpressionSyntax node) => For(node).GetTypeInfo(node, Cancel).Type;
    public ITypeSymbol? ConvertedType(ExpressionSyntax node) => For(node).GetTypeInfo(node, Cancel).ConvertedType;
    public object? Constant(ExpressionSyntax node) => For(node).GetConstantValue(node, Cancel) is { HasValue: true } c ? c.Value
        : Symbol(node) is IFieldSymbol { HasConstantValue: true } field ? field.ConstantValue : null;

    public bool IsOwn(ISymbol? symbol) => SymbolEqualityComparer.Default.Equals(symbol?.ContainingAssembly, Compilation.Assembly);

    public (BoundArgument Argument, ISymbol? Symbol) Resolve(ExpressionSyntax expression, Binding scope)
    {
        for (int hops = 0; hops < 32; hops++)
        {
            var symbol = Symbol(expression);
            if (symbol is IParameterSymbol && scope.Arguments.TryGetValue(symbol.OriginalDefinition, out var bound))
            {
                expression = bound.Expression;
                scope = bound.Scope;
            }
            else if (symbol is ILocalSymbol local && Initializer(local) is { } value && (Strip(value) is AnonymousFunctionExpressionSyntax || Symbol(Strip(value)) is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } && Strip(value) is not InvocationExpressionSyntax))
                expression = Strip(value);
            else return (new BoundArgument(expression, scope), symbol);
        }
        return (new BoundArgument(expression, scope), null);
    }

    // The value a local was declared with, if nothing assigns to it afterwards.
    public ExpressionSyntax? Initializer(ILocalSymbol local) =>
        local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value } && IsSettled(local) ? value : null;

    // True when a local or parameter keeps the value it started with.
    public bool IsSettled(ISymbol symbol)
    {
        if (settled.TryGetValue(symbol, out bool known)) return known;
        var declaration = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        var body = declaration?.FirstAncestorOrSelf<SyntaxNode>(n => n is MemberDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax);
        if (declaration == null || body == null) return settled[symbol] = false;
        if (symbol is IParameterSymbol { RefKind: not RefKind.None and not RefKind.In }) return settled[symbol] = false;
        bool changed = body.DescendantNodes().OfType<IdentifierNameSyntax>().Any(id => id.Identifier.Text == symbol.Name && IsWritten(id) && SymbolEqualityComparer.Default.Equals(Symbol(id), symbol));
        return settled[symbol] = !changed;
    }

    // True when a variable never comes to hold anything but the one thing the code puts in it.
    public bool HoldsOneValue(ISymbol symbol)
    {
        if (symbol is ILocalSymbol or IParameterSymbol) return IsSettled(symbol);
        if (symbol is not (IFieldSymbol or IPropertySymbol) || symbol.DeclaredAccessibility != Accessibility.Private) return false;
        return symbol.ContainingType.DeclaringSyntaxReferences.SelectMany(r => r.GetSyntax().DescendantNodes()).OfType<IdentifierNameSyntax>()
            .Count(id => id.Identifier.Text == symbol.Name && IsWritten(id) && SymbolEqualityComparer.Default.Equals(Symbol(id), symbol)) == 1;
    }

    private static bool IsWritten(IdentifierNameSyntax id)
    {
        SyntaxNode node = id.Parent is MemberAccessExpressionSyntax through && through.Name == id ? through : id;
        while (node.Parent is ParenthesizedExpressionSyntax or TupleExpressionSyntax || node.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax }) node = node.Parent!;
        return node.Parent switch
        {
            AssignmentExpressionSyntax a => a.Left == node,
            PostfixUnaryExpressionSyntax p => p.OperatorToken.Text is "++" or "--",
            PrefixUnaryExpressionSyntax p => p.OperatorToken.Text is "++" or "--" or "&",
            ArgumentSyntax a => a.RefKindKeyword.RawKind is (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword,
            RefExpressionSyntax => true,
            _ => false
        };
    }

    // The code a method runs, or null when it is abstract, external or generated.
    public static SyntaxNode? BodyOf(IMethodSymbol method)
    {
        foreach (var reference in (method.PartialImplementationPart ?? method).OriginalDefinition.DeclaringSyntaxReferences)
        {
            SyntaxNode? body = reference.GetSyntax() switch
            {
                BaseMethodDeclarationSyntax m => (SyntaxNode?)m.Body ?? m.ExpressionBody?.Expression,
                LocalFunctionStatementSyntax f => (SyntaxNode?)f.Body ?? f.ExpressionBody?.Expression,
                AccessorDeclarationSyntax a => (SyntaxNode?)a.Body ?? a.ExpressionBody?.Expression,
                ArrowExpressionClauseSyntax arrow => arrow.Expression,
                _ => null
            };
            if (body != null) return body;
        }
        return null;
    }

    public static bool IsVirtual(IMethodSymbol method) =>
        (method.IsVirtual || method.IsAbstract || method.IsOverride && !method.IsSealed || method.ContainingType.TypeKind == TypeKind.Interface) && !method.IsStatic;

    // Every body a call could reach, with the concrete types that lead to each. One entry means
    // the reader knows which it is; none means there is no code here to show.
    public IReadOnlyList<(IMethodSymbol Method, IReadOnlyList<INamedTypeSymbol> Types)> Targets(IMethodSymbol method, ExpressionSyntax? receiver, INamedTypeSymbol? self)
    {
        method = method.OriginalDefinition;
        if (!IsVirtual(method) || receiver is BaseExpressionSyntax) return BodyOf(method) == null ? [] : [(method, [])];
        bool onSelf = receiver is null or ThisExpressionSyntax;
        if (onSelf && self is { IsAbstract: false } known && Implementation(known, method) is { } own) return BodyOf(own) == null ? [] : [(own, [])];
        var type = (receiver == null || onSelf ? self ?? method.ContainingType : Type(receiver) as INamedTypeSymbol) ?? method.ContainingType;
        if (receiver != null && Strip(receiver) is IdentifierNameSyntax id && Symbol(id) is ILocalSymbol local && Initializer(local) is { } value && Strip(value) is BaseObjectCreationExpressionSyntax created && Type(created) is INamedTypeSymbol exact)
            return Implementation(exact, method) is { } one && BodyOf(one) != null ? [(one, [])] : [];
        var found = new List<(IMethodSymbol Method, List<INamedTypeSymbol> Types)>();
        foreach (var candidate in Concrete(type))
            if (Implementation(candidate, method) is { } target && BodyOf(target) != null)
            {
                var entry = found.FirstOrDefault(f => SymbolEqualityComparer.Default.Equals(f.Method, target));
                if (entry.Method == null) found.Add((target, [candidate]));
                else entry.Types.Add(candidate);
            }
        return found.Select(f => (f.Method, (IReadOnlyList<INamedTypeSymbol>)f.Types)).ToList();
    }

    private static IMethodSymbol? Implementation(INamedTypeSymbol type, IMethodSymbol method)
    {
        if (method.ContainingType.TypeKind == TypeKind.Interface)
        {
            foreach (var contract in type.AllInterfaces.Where(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, method.ContainingType.OriginalDefinition)))
                if (contract.GetMembers(method.Name).OfType<IMethodSymbol>().FirstOrDefault(m => SymbolEqualityComparer.Default.Equals(m.OriginalDefinition, method)) is { } member)
                    return (type.FindImplementationForInterfaceMember(member) as IMethodSymbol)?.OriginalDefinition;
            return null;
        }
        for (var current = type; current != null; current = current.BaseType)
            foreach (var member in current.GetMembers(method.Name).OfType<IMethodSymbol>())
                for (var step = member; step != null; step = step.OverriddenMethod)
                    if (SymbolEqualityComparer.Default.Equals(step.OriginalDefinition, method)) return member.OriginalDefinition;
        return null;
    }

    private IReadOnlyList<INamedTypeSymbol> Concrete(INamedTypeSymbol type)
    {
        type = type.OriginalDefinition;
        if (concrete.TryGetValue(type, out var known)) return known;
        ownTypes ??= Types(Compilation.Assembly.GlobalNamespace).ToList();
        return concrete[type] = ownTypes.Where(t => !t.IsAbstract && t.TypeKind is TypeKind.Class or TypeKind.Struct && Inherits(t, type)).OrderBy(t => t.ToDisplayString(), StringComparer.Ordinal).ToList();

        static bool Inherits(INamedTypeSymbol candidate, INamedTypeSymbol wanted)
        {
            for (var current = candidate; current != null; current = current.BaseType)
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, wanted)) return true;
            return candidate.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, wanted));
        }
    }

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceOrTypeSymbol space) => space.GetMembers().SelectMany(member => member switch
    {
        INamedTypeSymbol type => Types(type).Prepend(type),
        INamespaceSymbol inner => Types(inner),
        _ => []
    });

    public static bool Is(ITypeSymbol? type, string name)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (current.Name == name && InEngine(current)) return true;
        return false;
    }

    public static bool InEngine(ISymbol symbol)
    {
        var space = symbol.ContainingNamespace?.ToDisplayString() ?? "";
        return space == "GameEngine.Core" || space.StartsWith("GameEngine.Core.", StringComparison.Ordinal);
    }

    public static bool ChangesScene(ITypeSymbol? type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { Parameters.Length: 1 } invoke } && Is(invoke.Parameters[0].Type, "Scene");

    public static ExpressionSyntax Strip(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax p => Strip(p.Expression),
        PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } s => Strip(s.Operand),
        CheckedExpressionSyntax c => Strip(c.Expression),
        AwaitExpressionSyntax a => Strip(a.Expression),
        _ => expression
    };

    public static ExpressionSyntax? Receiver(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax m => m.Expression,
        MemberBindingExpressionSyntax when call.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>(a => a.WhenNotNull.Span.Contains(call.Span)) is { } c => c.Expression,
        _ => null
    };
}
