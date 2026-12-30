using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// Answers "could calling this change anything?". Only code that is known to compute a value and
// nothing else counts as harmless; an unknown call counts as an effect.
internal sealed class EffectIndex(CodeModel code, ImplicitCalls unseen, DelegateSources delegates)
{
    private readonly Dictionary<ISymbol, bool> effects = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, bool> gameplay = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, bool> making = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, bool> first = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, IParameterSymbol?> tags = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, bool> building = new(SymbolEqualityComparer.Default);

    public static bool IsCreateEntity(IMethodSymbol method) => method.Name == "CreateEntity" && CodeModel.Is(method.ContainingType, "EntityManager");

    public bool HasEffects(IMethodSymbol method) => Search(method, effects, _ => true);

    public bool HasEffects(SyntaxNode node) => Contains(node, effects, _ => true);

    // Changes that only affect how something looks: text, animation, scale, rotation, layer.
    public bool IsCosmetic(IMethodSymbol method) => HasEffects(method) && !Search(method, gameplay, e => !IsLook(e));

    private bool Search(IMethodSymbol method, Dictionary<ISymbol, bool> cache, Func<ExpressionSyntax, bool> counts)
    {
        method = method.OriginalDefinition;
        if (cache.TryGetValue(method, out bool known)) return known;
        if (method.MethodKind == MethodKind.Constructor)
        {
            // Filling in the new object is what a constructor is for; only what reaches outside it counts.
            cache[method] = false;
            var made = code.HowMade(method);
            var store = cache == gameplay ? cache : making;
            bool outside(ExpressionSyntax e) => counts(e) && !IsOnThis(e);
            return cache[method] = made.Fields.Any(f => Contains(f, store, outside)) || made.Passed != null && Contains(made.Passed, store, outside)
                || made.Above != null && Search(made.Above, cache, counts) || made.Body != null && Contains(made.Body, store, outside);
        }
        if (CodeModel.BodyOf(method) is not { } body)
            return cache[method] = method.MethodKind is not (MethodKind.PropertyGet or MethodKind.Constructor) && !method.IsImplicitlyDeclared;
        // A generated property fills in its own cache; nobody wrote that as part of the game.
        if (method.MethodKind == MethodKind.PropertyGet && body.SyntaxTree.FilePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)) return cache[method] = false;
        cache[method] = false;
        return cache[method] = Contains(body, cache, counts);
    }

    private bool Contains(SyntaxNode body, Dictionary<ISymbol, bool> cache, Func<ExpressionSyntax, bool> counts)
    {
        foreach (var node in body.DescendantNodesAndSelf(n => n is not LocalFunctionStatementSyntax))
            if (Itself(node, cache, counts) || unseen.At(node).Any(call => Does(call, cache, counts))) return true;
        return false;
    }

    // Whether this one piece of syntax changes anything, leaving out the parts it is made of.
    public bool DoesItself(SyntaxNode node) => Itself(node, effects, _ => true);

    public bool Does(ImplicitCall call) => Does(call, effects, _ => true);

    private bool Does(ImplicitCall call, Dictionary<ISymbol, bool> cache, Func<ExpressionSyntax, bool> counts) => call switch
    {
        { Method: null } => true,
        // What a type keeps for itself the first time it is used changes nothing yet.
        { Kind: Runs.First } => code.FirstUse(call.Method.ContainingType).Any(part => part is ExpressionSyntax value && !IsStaticBody(value) ? Contains(part, first, e => counts(e) && !SymbolEqualityComparer.Default.Equals(code.Symbol(CodeModel.Strip(e))?.ContainingType, call.Method.ContainingType)) : Contains(part, cache, counts)),
        // Braces after `new` fill in the new object, like a constructor does.
        { Kind: Runs.Write } => !code.OnlyStores(call.Method) && Search(call.Method, cache == gameplay ? cache : making, e => counts(e) && !IsOnThis(e)),
        _ => Search(call.Method, cache, counts)
    };

    private static bool IsStaticBody(ExpressionSyntax value) => value.Parent is ArrowExpressionClauseSyntax { Parent: ConstructorDeclarationSyntax };

    private bool IsOnThis(ExpressionSyntax target) => CodeModel.Strip(target) switch
    {
        IdentifierNameSyntax name => code.Symbol(name) is IFieldSymbol { IsStatic: false } or IPropertySymbol { IsStatic: false },
        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } => true,
        ElementAccessExpressionSyntax e => IsOnThis(e.Expression),
        FieldExpressionSyntax => true,
        _ => false
    };

    private bool Itself(SyntaxNode node, Dictionary<ISymbol, bool> cache, Func<ExpressionSyntax, bool> counts)
    {
            return node switch
            {
                AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } => false,
                AssignmentExpressionSyntax a => Changes(a.Left) && counts(a.Left) || Setters(a.Left, null).Any(s => Search(s, cache, counts)),
                ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword } given => Changes(given.Expression) && counts(given.Expression),
                PostfixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => Changes(p.Operand) && counts(p.Operand),
                PrefixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => Changes(p.Operand) && counts(p.Operand),
                // A method may stop its caller by failing; a getter's own guard is only a safety net.
                ThrowStatementSyntax => node.FirstAncestorOrSelf<AccessorDeclarationSyntax>() == null,
                InvocationExpressionSyntax call => Calls(call, cache, counts),
                BaseObjectCreationExpressionSyntax created => Creates(created, cache, counts),
                IdentifierNameSyntax or MemberAccessExpressionSyntax when code.Symbol(node) is IPropertySymbol { GetMethod: { } getter } property && code.IsOwn(property) && CodeModel.BodyOf(getter) != null => code.Targets(getter, (node as MemberAccessExpressionSyntax)?.Expression, null).Any(t => !code.IsIterator(t.Method) && Search(t.Method, cache, counts)),
                _ => false
            };
    }

    public bool CreatingDoesMore(BaseObjectCreationExpressionSyntax created) => Creates(created, effects, _ => true);

    private bool Creates(BaseObjectCreationExpressionSyntax created, Dictionary<ISymbol, bool> cache, Func<ExpressionSyntax, bool> counts)
    {
        if (code.Symbol(created) is not IMethodSymbol constructor) return code.Type(created) is null or IErrorTypeSymbol;
        return code.IsOwn(constructor) ? Search(constructor, cache, counts) : !KnownCalls.IsPlainValue(constructor.ContainingType);
    }

    // The code that setting an own property runs, wherever that is more than keeping the value.
    public IReadOnlyList<IMethodSymbol> Setters(ExpressionSyntax target, INamedTypeSymbol? self)
    {
        target = CodeModel.Strip(target);
        if (target is TupleExpressionSyntax several) return several.Arguments.SelectMany(a => Setters(a.Expression, self)).ToList();
        if (code.Symbol(target) is not IPropertySymbol { SetMethod: { } setter } property || !code.IsOwn(property)) return [];
        var owner = target switch { MemberAccessExpressionSyntax m => m.Expression, ElementAccessExpressionSyntax e => e.Expression, _ => null };
        return code.Targets(setter, owner, self).Select(t => t.Method).Where(m => !code.OnlyStores(m)).ToList();
    }

    private bool Calls(InvocationExpressionSyntax call, Dictionary<ISymbol, bool> cache, Func<ExpressionSyntax, bool> counts)
    {
        if (code.Symbol(call) is not IMethodSymbol target) return !IsNameOf(call);
        if (target.MethodKind == MethodKind.DelegateInvoke)
        {
            if (CodeModel.ChangesScene(code.Type(DelegateSources.Called(call)))) return true;
            var (held, open) = delegates.Of(DelegateSources.Called(call));
            return open || held.Any(h => h.Lambda != null ? LambdaDoes(h.Lambda, cache, counts) : !code.IsOwn(h.Method) ? KnownCalls.Kind(h.Method!) != KnownCall.Pure : Search(h.Method!, cache, counts));
        }
        if (KnownCalls.Kind(target) is { } kind)
            return kind switch
            {
                KnownCall.Pure => false,
                KnownCall.Mutation => Mutated(call, target) is not { } changed || !IsBeingBuilt(changed),
                _ => true
            };
        if (!code.IsOwn(target)) return true;
        var targets = code.Targets(target, CodeModel.Receiver(call), null);
        return targets.Count == 0 || targets.Any(t => !code.IsIterator(t.Method) && Search(t.Method, cache, counts));
    }

    private readonly HashSet<SyntaxNode> inside = [];

    private bool LambdaDoes(AnonymousFunctionExpressionSyntax lambda, Dictionary<ISymbol, bool> cache, Func<ExpressionSyntax, bool> counts)
    {
        if (!inside.Add(lambda)) return false;
        bool does = Contains(lambda.Body, cache, counts);
        inside.Remove(lambda);
        return does;
    }

    // What a list call changes: its receiver, or the first argument of a static helper.
    public static ExpressionSyntax? Mutated(InvocationExpressionSyntax call, IMethodSymbol method) =>
        method is { IsStatic: true, IsExtensionMethod: false } ? Binding.Argument(call, 0) : CodeModel.Receiver(call);

    public static bool IsNameOf(InvocationExpressionSyntax call) => call.Expression is IdentifierNameSyntax { Identifier.Text: "nameof" };

    // Whether writing to this reaches anything that outlives the method.
    public bool Changes(ExpressionSyntax target)
    {
        target = CodeModel.Strip(target);
        switch (target)
        {
            case ElementAccessExpressionSyntax e: return !IsBeingBuilt(e.Expression);
            case TupleExpressionSyntax t: return t.Arguments.Any(a => Changes(a.Expression));
            case DeclarationExpressionSyntax: return false;
            case MemberAccessExpressionSyntax m when code.Symbol(m) is IFieldSymbol or IPropertySymbol: return !IsLocalValue(m.Expression) && !IsBeingBuilt(m.Expression);
        }
        return code.Symbol(target) switch
        {
            IDiscardSymbol => false,
            ILocalSymbol local => local.RefKind != RefKind.None || Outlives(local, target),
            // A class can keep using what its constructor was given; then it is a field in all but name.
            IParameterSymbol parameter => parameter.RefKind is RefKind.Ref || parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor } made && made.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is TypeDeclarationSyntax,
            _ => true
        };
    }

    // A local that a stored callback writes to is remembered between its calls.
    private static bool Outlives(ILocalSymbol local, SyntaxNode use) =>
        use.FirstAncestorOrSelf<AnonymousFunctionExpressionSyntax>() is { } function && local.DeclaringSyntaxReferences.FirstOrDefault() is { } declared && !function.Span.Contains(declared.Span);

    private bool IsLocalValue(ExpressionSyntax owner)
    {
        owner = CodeModel.Strip(owner);
        if (owner is MemberAccessExpressionSyntax m && code.Type(m)?.IsValueType == true && code.Symbol(m) is IFieldSymbol) return IsLocalValue(m.Expression);
        return code.Symbol(owner) is ILocalSymbol { RefKind: RefKind.None } or IParameterSymbol { RefKind: RefKind.None } && code.Type(owner)?.IsValueType == true;
    }

    // A list or array made in this method and not yet given to anything else is a scratch value.
    public bool IsBeingBuilt(ExpressionSyntax owner)
    {
        if (code.Symbol(CodeModel.Strip(owner)) is not ILocalSymbol local) return false;
        if (building.TryGetValue(local, out bool known)) return known;
        building[local] = false;
        if (code.Initializer(local) is not { } value) return false;
        value = CodeModel.Strip(value);
        bool made = value is ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax
            || value is BaseObjectCreationExpressionSyntax created && code.Type(created) is { } type && !code.IsOwn(type) && KnownCalls.IsPlainValue(type)
            || value is InvocationExpressionSyntax call && code.Symbol(call) is IMethodSymbol { Name: "ToList" or "ToArray" or "Split" or "ToDictionary" or "ToHashSet" };
        if (!made) return false;
        var body = value.FirstAncestorOrSelf<SyntaxNode>(n => n is MemberDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax);
        return building[local] = body != null && body.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(id => id.Identifier.Text == local.Name && SymbolEqualityComparer.Default.Equals(code.Symbol(id), local)).All(StaysHere);
    }

    private bool StaysHere(IdentifierNameSyntax id) => id.Parent switch
    {
        MemberAccessExpressionSyntax m => m.Expression == id,
        ElementAccessExpressionSyntax e => e.Expression == id,
        ForEachStatementSyntax or InterpolationSyntax or ReturnStatementSyntax => true,
        ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } => code.Symbol(call) is IMethodSymbol method && KnownCalls.Kind(method) == KnownCall.Pure,
        _ => false
    };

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
        if (method.ReturnsVoid || CodeModel.IsVirtual(method) || CodeModel.BodyOf(method) is not { } body) return null;
        var created = body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Select(call => (Call: call, Method: code.Symbol(call) as IMethodSymbol))
            .Where(c => c.Method != null && (IsCreateEntity(c.Method) || code.IsOwn(c.Method) && !SymbolEqualityComparer.Default.Equals(c.Method.OriginalDefinition, method) && TagParameter(c.Method) != null)).ToList();
        // One entity, made every time: a helper that sometimes spawns, or spawns two, is a behaviour.
        if (created.Count != 1 || !OnlyBuilds(body, created[0].Call)) return null;
        var (single, target) = created[0];
        var tag = IsCreateEntity(target!) ? Binding.Argument(single, 0)
            : Binding.Match(target!, single.ArgumentList).FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.Parameter, TagParameter(target!))).Expression;
        return tag != null && code.Symbol(tag) is IParameterSymbol parameter && SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, method) && code.IsSettled(parameter)
            ? tags[method] = parameter : null;
    }

    // "Sprite(tag, ...)" may only make the entity and set it up; anything else it does to the
    // game would be lost by showing the call as a plain spawn.
    private bool OnlyBuilds(SyntaxNode body, InvocationExpressionSyntax spawn)
    {
        if (spawn.Ancestors().TakeWhile(a => a != body).Any(a => a is IfStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or SwitchStatementSyntax or ConditionalExpressionSyntax or AnonymousFunctionExpressionSyntax)) return false;
        return !body.DescendantNodesAndSelf().Any(node => node switch
        {
            AssignmentExpressionSyntax a => Changes(a.Left) && !IsLook(a.Left) && !OnNewThing(a.Left),
            PostfixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => Changes(p.Operand),
            PrefixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => Changes(p.Operand),
            InvocationExpressionSyntax call when call != spawn => code.Symbol(call) is not IMethodSymbol target || KnownCalls.Kind(target) switch
            {
                KnownCall.Pure or KnownCall.AddComponent => false,
                KnownCall.Mutation => !IsBookkeeping(call),
                null when code.IsOwn(target) => HasEffects(target),
                null when CodeModel.InEngine(target) && CodeModel.Receiver(call) is { } on && IsNew(on) => false,
                _ => true
            },
            _ => false
        });
    }

    // Whether a spawn helper also keeps the entity somewhere, which is worth being able to open.
    public bool KeepsWhatItSpawns(IMethodSymbol method) => CodeModel.BodyOf(method) is { } body
        && body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(call => code.Symbol(call) is IMethodSymbol target && (KnownCalls.Kind(target) == KnownCall.Mutation || code.IsOwn(target) && TagParameter(target) != null && KeepsWhatItSpawns(target)));

    private bool IsNew(ExpressionSyntax owner) => code.Symbol(CodeModel.Strip(owner)) is ILocalSymbol local && code.Initializer(local) is { } made && CodeModel.Strip(made) is BaseObjectCreationExpressionSyntax;

    private bool IsBookkeeping(InvocationExpressionSyntax call) => call.ArgumentList.Arguments is [{ Expression: var added }] && code.Symbol(CodeModel.Strip(added)) is ILocalSymbol local && CodeModel.Is(local.Type, "Entity");

    private bool OnNewThing(ExpressionSyntax target) => CodeModel.Strip(target) is MemberAccessExpressionSyntax { Expression: var owner }
        && code.Symbol(CodeModel.Strip(owner) is MemberAccessExpressionSyntax inner ? CodeModel.Strip(inner.Expression) : CodeModel.Strip(owner)) is ILocalSymbol local && code.Initializer(local) is { } made && CodeModel.Strip(made) is BaseObjectCreationExpressionSyntax;

    public bool BuildsText(IMethodSymbol method) => CodeModel.Is(method.ReturnType, "CText")
        || CodeModel.BodyOf(method)!.DescendantNodesAndSelf().OfType<ObjectCreationExpressionSyntax>().Any(c => CodeModel.Is(code.Type(c), "CText"));
}
