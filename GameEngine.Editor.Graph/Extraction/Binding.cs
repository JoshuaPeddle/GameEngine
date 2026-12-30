using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// What a parameter stands for when a helper is read at one particular call site. Scenes wrap
// input binding in small helpers, so the key and the callback are only known at the caller.
internal sealed record Binding(ImmutableDictionary<ISymbol, BoundArgument> Arguments, ImmutableDictionary<ISymbol, string> Names,
    ImmutableDictionary<ISymbol, bool> Facts, ImmutableDictionary<ISymbol, (string Yes, string No)> Claims, INamedTypeSymbol? Self = null, int Reading = 0)
{
    private static int readings;

    public static Binding None { get; } = new(
        ImmutableDictionary.Create<ISymbol, BoundArgument>(SymbolEqualityComparer.Default),
        ImmutableDictionary.Create<ISymbol, string>(SymbolEqualityComparer.Default),
        ImmutableDictionary.Create<ISymbol, bool>(SymbolEqualityComparer.Default),
        ImmutableDictionary.Create<ISymbol, (string, string)>(SymbolEqualityComparer.Default));

    public Binding Name(ISymbol symbol, string name) => this with { Names = Names.SetItem(symbol, name) };
    public Binding Fact(ISymbol symbol, bool value) => this with { Facts = Facts.SetItem(symbol, value) };
    public Binding Claim(ISymbol symbol, string yes, string no) => this with { Claims = Claims.SetItem(symbol, (yes, no)) };
    public Binding For(INamedTypeSymbol? self) => this with { Self = self };

    // Marks everything read under this binding as one caller's view of shared code.
    public Binding Reread() => this with { Reading = Interlocked.Increment(ref readings) };

    public Binding With(Binding other) => this with { Names = Names.SetItems(other.Names), Facts = Facts.SetItems(other.Facts), Claims = Claims.SetItems(other.Claims), Reading = other.Reading == 0 ? Reading : other.Reading };

    public Binding Enter(CodeModel code, IMethodSymbol method, ArgumentListSyntax? arguments)
    {
        var result = Arguments;
        if (arguments != null)
            foreach (var (parameter, expression) in Match(method, arguments))
                if (code.IsSettled(parameter)) result = result.SetItem(parameter, new BoundArgument(expression, this));
        return this with { Arguments = result };
    }

    public static IEnumerable<(IParameterSymbol Parameter, ExpressionSyntax Expression)> Match(IMethodSymbol method, ArgumentListSyntax arguments)
    {
        var parameters = method.OriginalDefinition.Parameters;
        for (int i = 0; i < arguments.Arguments.Count; i++)
        {
            var argument = arguments.Arguments[i];
            var parameter = argument.NameColon is { } name ? parameters.FirstOrDefault(p => p.Name == name.Name.Identifier.Text)
                : i < parameters.Length ? parameters[i] : null;
            if (parameter != null) yield return (parameter, argument.Expression);
        }
    }

    public static ExpressionSyntax? Argument(IMethodSymbol method, InvocationExpressionSyntax call, string name) =>
        Match(method, call.ArgumentList).FirstOrDefault(a => a.Parameter.Name == name).Expression;

    public static ExpressionSyntax? Argument(InvocationExpressionSyntax call, int index) =>
        index < call.ArgumentList.Arguments.Count ? call.ArgumentList.Arguments[index].Expression : null;
}

internal sealed record BoundArgument(ExpressionSyntax Expression, Binding Scope);
