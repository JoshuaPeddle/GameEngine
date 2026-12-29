using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// Answers "does calling this change anything?" for the project's own methods, so that helpers
// which only compute a value never earn a node.
internal sealed class EffectIndex(CodeModel code)
{
    private readonly Dictionary<ISymbol, bool> effects = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, bool> gameplay = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, IParameterSymbol?> tags = new(SymbolEqualityComparer.Default);

    public static bool IsCreateEntity(IMethodSymbol method) =>
        method.Name == "CreateEntity" && CodeModel.Is(method.ContainingType, "EntityManager");

    public bool HasEffects(IMethodSymbol method) => Search(method, effects, _ => true);

    // Changes that only affect how something looks: text, animation, scale, rotation, layer.
    public bool IsCosmetic(IMethodSymbol method) => HasEffects(method) && !Search(method, gameplay, node => node is not ExpressionSyntax e || !IsLook(e));

    private bool Search(IMethodSymbol method, Dictionary<ISymbol, bool> cache, Func<SyntaxNode, bool> counts)
    {
        method = method.OriginalDefinition;
        if (cache.TryGetValue(method, out bool known)) return known;
        cache[method] = false;
        bool found = false;
        foreach (var node in CodeModel.BodyOf(method)?.DescendantNodesAndSelf() ?? [])
        {
            found = node switch
            {
                AssignmentExpressionSyntax a => Outside(a.Left) && counts(a.Left),
                PostfixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => Outside(p.Operand) && counts(p.Operand),
                PrefixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => Outside(p.Operand) && counts(p.Operand),
                InvocationExpressionSyntax call when code.Symbol(call) is IMethodSymbol target => Calls(call, target, cache, counts),
                _ => false
            };
            if (found) break;
        }
        return cache[method] = found;
    }

    private bool Calls(InvocationExpressionSyntax call, IMethodSymbol target, Dictionary<ISymbol, bool> cache, Func<SyntaxNode, bool> counts)
    {
        if (target.MethodKind == MethodKind.DelegateInvoke) return target.ReturnsVoid;
        if (IsCreateEntity(target) || target.ContainingType?.Name == "AudioSystem" && target.Name == "Play") return true;
        if (code.IsOwn(target)) return CodeModel.BodyOf(target) == null ? target.ReturnsVoid : Search(target, cache, counts);
        return target.Name is "Add" or "Clear" or "Remove" or "Enqueue" or "Dequeue" or "TryDequeue" or "Push" or "Pop" or "Insert" or "RemoveAt"
            && call.Expression is MemberAccessExpressionSyntax { Expression: var receiver } && Outside(receiver);
    }

    private bool Outside(ExpressionSyntax target)
    {
        target = CodeModel.Strip(target);
        return target switch
        {
            ElementAccessExpressionSyntax e => Outside(e.Expression),
            TupleExpressionSyntax t => t.Arguments.Any(a => Outside(a.Expression)),
            MemberAccessExpressionSyntax m when code.Symbol(m) is IFieldSymbol or IPropertySymbol => !IsLocalValue(m.Expression),
            _ => code.Symbol(target) is IFieldSymbol or IPropertySymbol or IEventSymbol
        };
    }

    private bool IsLocalValue(ExpressionSyntax owner) =>
        code.Symbol(CodeModel.Strip(owner)) is ILocalSymbol && code.Type(owner)?.IsValueType == true;

    private bool IsLook(ExpressionSyntax target)
    {
        var symbol = code.Symbol(CodeModel.Strip(target));
        var owner = symbol?.ContainingType;
        return symbol?.Name is "Scale" or "Rotation" or "Layer" or "Text" or "ShouldDraw" || CodeModel.Is(owner, "CText") || CodeModel.Is(owner, "CAnimation") || owner?.Name is "SKPaint" or "SKFont";
    }

    // The parameter a helper forwards to CreateEntity as the tag, if it is that kind of helper.
    public IParameterSymbol? TagParameter(IMethodSymbol method)
    {
        method = method.OriginalDefinition;
        if (tags.TryGetValue(method, out var known)) return known;
        tags[method] = null;
        foreach (var call in CodeModel.BodyOf(method)?.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>() ?? [])
        {
            if (code.Symbol(call) is not IMethodSymbol target) continue;
            ExpressionSyntax? tag = IsCreateEntity(target) ? call.ArgumentList.Arguments[0].Expression
                : code.IsOwn(target) && TagParameter(target) is { } inner
                    ? Binding.Match(target, call.ArgumentList).FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.Parameter, inner)).Expression : null;
            if (tag != null && code.Symbol(tag) is IParameterSymbol parameter && SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, method)
                && !method.ReturnsVoid)
                return tags[method] = parameter;
        }
        return null;
    }

    public bool BuildsText(IMethodSymbol method) => CodeModel.Is(method.ReturnType, "CText")
        || CodeModel.BodyOf(method)!.DescendantNodesAndSelf().OfType<ObjectCreationExpressionSyntax>().Any(c => CodeModel.Is(code.Type(c), "CText"));
}
