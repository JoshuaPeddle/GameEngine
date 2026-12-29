using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// What a parameter stands for when a helper is read at one particular call site. Scenes wrap
// input binding in small helpers, so the key and the callback are only known at the caller.
internal sealed record Binding(ImmutableDictionary<ISymbol, BoundArgument> Arguments,
    ImmutableDictionary<ISymbol, string> Names)
{
    public static Binding None { get; } = new(
        ImmutableDictionary.Create<ISymbol, BoundArgument>(SymbolEqualityComparer.Default),
        ImmutableDictionary.Create<ISymbol, string>(SymbolEqualityComparer.Default));

    public Binding Name(ISymbol symbol, string name) => this with { Names = Names.SetItem(symbol, name) };

    public Binding Enter(IMethodSymbol method, ArgumentListSyntax? arguments)
    {
        var result = Arguments;
        if (arguments != null)
            foreach (var (parameter, expression) in Match(method, arguments))
                result = result.SetItem(parameter, new BoundArgument(expression, this));
        return this with { Arguments = result };
    }

    public static IEnumerable<(IParameterSymbol Parameter, ExpressionSyntax Expression)> Match(
        IMethodSymbol method, ArgumentListSyntax arguments)
    {
        var parameters = method.OriginalDefinition.Parameters;
        for (int i = 0; i < arguments.Arguments.Count; i++)
        {
            var argument = arguments.Arguments[i];
            var parameter = argument.NameColon is { } name
                ? parameters.FirstOrDefault(p => p.Name == name.Name.Identifier.Text)
                : i < parameters.Length ? parameters[i] : null;
            if (parameter != null) yield return (parameter, argument.Expression);
        }
    }
}

internal sealed record BoundArgument(ExpressionSyntax Expression, Binding Scope);

internal sealed class CodeModel(Compilation compilation)
{
    private readonly Dictionary<SyntaxTree, SemanticModel> models = [];

    public Compilation Compilation { get; } = compilation;

    private SemanticModel For(SyntaxNode node)
    {
        if (!models.TryGetValue(node.SyntaxTree, out var model))
            models[node.SyntaxTree] = model = Compilation.GetSemanticModel(node.SyntaxTree);
        return model;
    }

    public ISymbol? Symbol(SyntaxNode node)
    {
        // The right side of `x is Stage.Won` is parsed as a type name even when it is a constant.
        var info = node is QualifiedNameSyntax { Parent: BinaryExpressionSyntax } name
            ? For(node).GetSpeculativeSymbolInfo(node.SpanStart, SyntaxFactory.ParseExpression(name.ToString()), SpeculativeBindingOption.BindAsExpression)
            : For(node).GetSymbolInfo(node);
        return info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
    }

    public ISymbol? Declared(SyntaxNode node) => For(node).GetDeclaredSymbol(node);
    public ITypeSymbol? Type(ExpressionSyntax node) => For(node).GetTypeInfo(node).Type;
    public ITypeSymbol? ConvertedType(ExpressionSyntax node) => For(node).GetTypeInfo(node).ConvertedType;
    public object? Constant(ExpressionSyntax node) => For(node).GetConstantValue(node) is { HasValue: true } c ? c.Value
        : Symbol(node) is IFieldSymbol { HasConstantValue: true } field ? field.ConstantValue : null;

    public bool IsOwn(ISymbol? symbol) =>
        SymbolEqualityComparer.Default.Equals(symbol?.ContainingAssembly, Compilation.Assembly);

    public (BoundArgument Argument, ISymbol? Symbol) Resolve(ExpressionSyntax expression, Binding scope)
    {
        while (true)
        {
            var symbol = Symbol(expression);
            if (symbol is not IParameterSymbol || !scope.Arguments.TryGetValue(symbol.OriginalDefinition, out var bound))
                return (new BoundArgument(expression, scope), symbol);
            expression = bound.Expression;
            scope = bound.Scope;
        }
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
                _ => null
            };
            if (body != null) return body;
        }
        return null;
    }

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
        type is INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: { Parameters.Length: 1 } invoke }
        && Is(invoke.Parameters[0].Type, "Scene");

    public static ExpressionSyntax Strip(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax p => Strip(p.Expression),
        PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } s => Strip(s.Operand),
        CastExpressionSyntax c => Strip(c.Expression),
        _ => expression
    };
}
