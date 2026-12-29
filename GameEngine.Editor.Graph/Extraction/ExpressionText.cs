using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// Turns C# expressions into short phrases. It never evaluates anything: a phrase it cannot
// improve on falls back to the source text, so the graph is wordier rather than wrong.
internal sealed class ExpressionText(CodeModel code, TimerIndex timers)
{
    private int depth;

    public string Describe(ExpressionSyntax expression, Binding scope)
    {
        if (depth > 24) return Raw(expression);
        depth++;
        try { return Phrase(CodeModel.Strip(expression), scope); }
        finally { depth--; }
    }

    public string Condition(ExpressionSyntax expression, Binding scope, bool negated = false)
    {
        if (depth > 24) return Raw(expression);
        depth++;
        try { return Test(CodeModel.Strip(expression), scope, negated); }
        finally { depth--; }
    }

    private static string Raw(SyntaxNode node) => string.Join(' ', node.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private string Test(ExpressionSyntax e, Binding scope, bool negated)
    {
        switch (e)
        {
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not:
                return Condition(not.Operand, scope, !negated);
            case BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) || binary.IsKind(SyntaxKind.LogicalOrExpression):
                return Join(binary, scope, negated);
            case BinaryExpressionSyntax binary when Comparison(binary, scope, negated) is { } text:
                return text;
            case IsPatternExpressionSyntax pattern:
                return Describe(pattern.Expression, scope) + " " + Pattern(pattern.Pattern, scope, negated);
            case ConditionalExpressionSyntax choice when Known(choice.Condition, scope) is { } decided:
                return Condition(decided ? choice.WhenTrue : choice.WhenFalse, scope, negated);
            case ConditionalExpressionSyntax choice:
                return $"{Condition(choice.WhenTrue, scope, negated)} (if {Condition(choice.Condition, scope)}), otherwise {Condition(choice.WhenFalse, scope, negated)}";
            case IdentifierNameSyntax or MemberAccessExpressionSyntax or InvocationExpressionSyntax:
                return Truth(e, scope, negated);
            default:
                return (negated ? "not " : "") + Describe(e, scope);
        }
    }

    // A helper's condition is sometimes already decided by what this caller passed in.
    public bool? Known(ExpressionSyntax e, Binding scope)
    {
        e = CodeModel.Strip(e);
        switch (e)
        {
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not: return !Known(not.Operand, scope);
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.LogicalOrExpression):
                return Known(b.Left, scope) is var x && Known(b.Right, scope) is var y && (x == true || y == true) ? true : x == false && y == false ? false : null;
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.LogicalAndExpression):
                return Known(b.Left, scope) is var first && Known(b.Right, scope) is var second && (first == false || second == false) ? false : first == true && second == true ? true : null;
            case BinaryExpressionSyntax b when (b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.IsExpression)) && Passed(b.Left, scope) is { } value && code.Constant(b.Right) is { } wanted:
                return value.Equals(wanted);
            case IsPatternExpressionSyntax p when Passed(p.Expression, scope) is { } value && Alternatives(p.Pattern).All(a => a is ConstantPatternSyntax):
                return Alternatives(p.Pattern).Any(a => value.Equals(code.Constant(((ConstantPatternSyntax)a).Expression)));
            case IdentifierNameSyntax: return Passed(e, scope) as bool?;
            default: return null;
        }
    }

    private object? Passed(ExpressionSyntax e, Binding scope) =>
        code.Symbol(e) is IParameterSymbol && code.Resolve(e, scope) is var (argument, _) && argument.Expression != e ? code.Constant(argument.Expression) : null;

    private string Join(BinaryExpressionSyntax binary, Binding scope, bool negated)
    {
        if (!negated && Collision(binary, scope) is { } hit) return hit;
        bool and = binary.IsKind(SyntaxKind.LogicalAndExpression);
        var terms = Flatten(binary, binary.Kind()).Where(t => Known(t, scope) == null).ToList();
        if (!and && SameSubject(terms, scope, negated) is { } merged) return merged;
        bool joinedByAnd = and != negated;
        var texts = terms.Select(term =>
        {
            string text = Condition(term, scope, negated);
            var inner = CodeModel.Strip(term);
            bool mixed = inner is BinaryExpressionSyntax b && b.Kind() != binary.Kind()
                && (b.IsKind(SyntaxKind.LogicalAndExpression) || b.IsKind(SyntaxKind.LogicalOrExpression));
            return mixed ? $"({text})" : text;
        });
        return string.Join(joinedByAnd ? " and " : " or ", texts.Distinct());
    }

    public static IEnumerable<ExpressionSyntax> Flatten(ExpressionSyntax e, SyntaxKind kind)
    {
        e = CodeModel.Strip(e);
        if (e is BinaryExpressionSyntax binary && binary.IsKind(kind))
            return Flatten(binary.Left, kind).Concat(Flatten(binary.Right, kind));
        return [e];
    }

    private string? SameSubject(List<ExpressionSyntax> terms, Binding scope, bool negated)
    {
        var tests = terms.Select(CodeModel.Strip).OfType<BinaryExpressionSyntax>()
            .Where(b => b.IsKind(SyntaxKind.EqualsExpression)).ToList();
        if (tests.Count != terms.Count || tests.Select(t => t.Left.ToString()).Distinct().Count() != 1) return null;
        return $"{Describe(tests[0].Left, scope)} is {(negated ? "not " : "")}"
            + Words.List(tests.Select(t => Unquote(Describe(t.Right, scope))).ToList());
    }

    private string? Comparison(BinaryExpressionSyntax b, Binding scope, bool negated)
    {
        var kind = b.Kind();
        // `x is Stage.Won` parses as a type test, but asks the same question as `==`.
        if (kind == SyntaxKind.IsExpression)
        {
            if (code.Constant(b.Right) == null) return $"{Describe(b.Left, scope)} is {(negated ? "not " : "")}a {Words.ComponentName(b.Right.ToString())}";
            kind = SyntaxKind.EqualsExpression;
        }
        if (negated)
            kind = kind switch
            {
                SyntaxKind.EqualsExpression => SyntaxKind.NotEqualsExpression,
                SyntaxKind.NotEqualsExpression => SyntaxKind.EqualsExpression,
                SyntaxKind.LessThanExpression => SyntaxKind.GreaterThanOrEqualExpression,
                SyntaxKind.LessThanOrEqualExpression => SyntaxKind.GreaterThanExpression,
                SyntaxKind.GreaterThanExpression => SyntaxKind.LessThanOrEqualExpression,
                SyntaxKind.GreaterThanOrEqualExpression => SyntaxKind.LessThanExpression,
                _ => SyntaxKind.None
            };
        bool equal = kind == SyntaxKind.EqualsExpression, unequal = kind == SyntaxKind.NotEqualsExpression;
        if (IsNull(b.Right) && (equal || unequal) && Describe(b.Left, scope) == "it") return equal ? "it is missing" : "it exists";
        if (IsNull(b.Right) && (equal || unequal))
            return equal ? "no " + Describe(b.Left, scope) : "there is a " + Describe(b.Left, scope);
        if (equal && Chance(b, scope) is { } chance) return chance;

        string left = Describe(b.Left, scope);
        if (timers.IsTimer(code.Symbol(CodeModel.Strip(b.Left))))
        {
            bool zero = code.Constant(b.Right) is { } c && Convert.ToDouble(c) == 0;
            if (zero && kind is SyntaxKind.LessThanOrEqualExpression or SyntaxKind.LessThanExpression) return left + " has run out";
            if (zero && kind is SyntaxKind.GreaterThanExpression) return left + " is still running";
        }
        string? verb = kind switch
        {
            SyntaxKind.EqualsExpression => " is ",
            SyntaxKind.NotEqualsExpression => " is not ",
            SyntaxKind.LessThanExpression => " < ",
            SyntaxKind.LessThanOrEqualExpression => " ≤ ",
            SyntaxKind.GreaterThanExpression => " > ",
            SyntaxKind.GreaterThanOrEqualExpression => " ≥ ",
            _ => null
        };
        return verb == null ? null : left + verb + Unquote(Describe(b.Right, scope));
    }

    private string? Chance(BinaryExpressionSyntax b, Binding scope)
    {
        if (CodeModel.Strip(b.Left) is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Next" } } call
            || code.Type(((MemberAccessExpressionSyntax)call.Expression).Expression)?.Name != "Random") return null;
        var arguments = call.ArgumentList.Arguments;
        if (arguments.Count == 0) return null;
        double low = arguments.Count > 1 && code.Constant(arguments[0].Expression) is { } l ? Convert.ToDouble(l) : 0;
        return code.Constant(arguments[^1].Expression) is { } high && Convert.ToDouble(high) - low is > 1 and var sides
            ? $"a 1 in {sides} chance comes up" : null;
    }

    private string Truth(ExpressionSyntax e, Binding scope, bool negated)
    {
        var symbol = code.Symbol(e);
        if (symbol is ILocalSymbol local && Initializer(local) is { } value && LooksLikeCollisionTest(value) && !negated
            && Collision(value, scope) is { } hit) return hit;
        if (symbol is ILocalSymbol { Type.SpecialType: SpecialType.System_Boolean } named && Initializer(named) is { } meaning
            && CodeModel.Strip(meaning) is BinaryExpressionSyntax && Condition(meaning, scope) is { Length: < 60 } because)
            return $"{(negated ? "not " : "")}{Describe(e, scope)} ({because})";
        if (e is MemberAccessExpressionSyntax { Name.Identifier.Text: "Active" } active && CodeModel.Is(code.Type(active.Expression), "Entity"))
            return Describe(active.Expression, scope) + (negated ? " is already gone" : " is still active");
        if (e is InvocationExpressionSyntax call && symbol is IMethodSymbol method)
        {
            if (method.Name is "TryGetComponent" or "HasComponent" && method.TypeArguments.Length == 1 && Receiver(call) is { } owner)
                return $"{Describe(owner, scope)} {(negated ? "has no" : "has")} {Words.ComponentName(method.TypeArguments[0].Name)}";
            if (method.Name is "StartsWith" && call.ArgumentList.Arguments.Count > 0 && Receiver(call) is { } text)
                return $"{Describe(text, scope)} {(negated ? "does not start" : "starts")} with {Describe(call.ArgumentList.Arguments[0].Expression, scope)}";
        }
        string claim = Describe(e, scope);
        return negated ? Words.Not(claim) : claim.StartsWith("is ", StringComparison.Ordinal) ? claim[3..] : claim;
    }

    private static ExpressionSyntax? Receiver(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax m => m.Expression,
        MemberBindingExpressionSyntax when call.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>() is { } c => c.Expression,
        _ => null
    };

    private bool LooksLikeCollisionTest(ExpressionSyntax e) => CollisionAtoms(e, 0) is { Count: > 1 };

    // "A is ball and B is wall, or the other way round" is how every scene asks one question:
    // did the ball hit the wall. Each side's tag tests are collected and read as that question.
    private string? Collision(ExpressionSyntax e, Binding scope)
    {
        var atoms = CollisionAtoms(e, 0);
        if (atoms == null) return null;
        var tags = atoms.Select(a => a.Tag).Distinct().ToList();
        return atoms.Select(a => a.Side).Distinct().Count() == 2 && tags.Count == 2 ? $"{tags[0]} hits {tags[1]}" : null;
    }

    private List<(string Side, string Tag)>? CollisionAtoms(ExpressionSyntax e, int level)
    {
        e = CodeModel.Strip(e);
        if (level > 8) return null;
        switch (e)
        {
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.LogicalAndExpression) || b.IsKind(SyntaxKind.LogicalOrExpression):
                var left = CollisionAtoms(b.Left, level + 1);
                var right = CollisionAtoms(b.Right, level + 1);
                return left == null || right == null ? null : [.. left, .. right];
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.EqualsExpression):
                return Side(b.Left) is { } side && Tag(b.Right) is { } tag ? [(side, tag)] : null;
            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "StartsWith" } m } call:
                return Side(m.Expression) is { } from && Tag(call.ArgumentList.Arguments[0].Expression) is { } prefix ? [(from, prefix)] : null;
            case IdentifierNameSyntax when code.Symbol(e) is ILocalSymbol local && Initializer(local) is { } value:
                return CollisionAtoms(value, level + 1);
            default:
                return null;
        }

        string? Tag(ExpressionSyntax value) => code.Constant(value) as string;
    }

    private string? Side(ExpressionSyntax e)
    {
        e = CodeModel.Strip(e);
        if (e is IdentifierNameSyntax && code.Symbol(e) is ILocalSymbol local && Initializer(local) is { } value) e = CodeModel.Strip(value);
        return e is MemberAccessExpressionSyntax { Name.Identifier.Text: "Tag", Expression: MemberAccessExpressionSyntax side }
            && code.Type(side.Expression)?.Name == "CollisionEvent" ? side.Name.Identifier.Text : null;
    }

    public static ExpressionSyntax? Initializer(ILocalSymbol local) =>
        local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax v ? v.Initializer?.Value : null;

    private string Pattern(PatternSyntax pattern, Binding scope, bool negated)
    {
        string not = negated ? "is not " : "is ";
        switch (pattern)
        {
            case ParenthesizedPatternSyntax p: return Pattern(p.Pattern, scope, negated);
            case UnaryPatternSyntax u: return Pattern(u.Pattern, scope, !negated);
            case ConstantPatternSyntax c: return IsNull(c.Expression) ? (negated ? "exists" : "is missing") : not + Unquote(Describe(c.Expression, scope));
            case BinaryPatternSyntax { RawKind: (int)SyntaxKind.OrPattern }:
                return not + Words.List(Alternatives(pattern).Select(p => Trim(Pattern(p, scope, false))).ToList());
            case BinaryPatternSyntax both: return Pattern(both.Left, scope, negated) + (negated ? " or " : " and ") + Trim(Pattern(both.Right, scope, negated));
            case RelationalPatternSyntax r: return (negated ? "is not " : "is ") + r.OperatorToken.Text.Replace(">=", "≥").Replace("<=", "≤") + " " + Describe(r.Expression, scope);
            case RecursivePatternSyntax { PropertyPatternClause.Subpatterns.Count: 0 } or VarPatternSyntax: return negated ? "is missing" : "exists";
            case DeclarationPatternSyntax d: return $"{not}a {Words.ComponentName(d.Type.ToString())}";
            default: return not + Raw(pattern);
        }

        static string Trim(string text) => text.StartsWith("is ", StringComparison.Ordinal) ? text[3..] : text;
    }

    private static IEnumerable<PatternSyntax> Alternatives(PatternSyntax p) =>
        p is BinaryPatternSyntax { RawKind: (int)SyntaxKind.OrPattern } either
            ? Alternatives(either.Left).Concat(Alternatives(either.Right)) : [p];

    public static bool IsNull(ExpressionSyntax e) => CodeModel.Strip(e).IsKind(SyntaxKind.NullLiteralExpression);
    private static string Unquote(string text) => text.Trim('"');

    private string Phrase(ExpressionSyntax e, Binding scope)
    {
        switch (e)
        {
            case LiteralExpressionSyntax literal:
                return literal.Kind() switch
                {
                    SyntaxKind.TrueLiteralExpression => "yes",
                    SyntaxKind.FalseLiteralExpression => "no",
                    SyntaxKind.NullLiteralExpression => "nothing",
                    _ => literal.Token.Text
                };
            case ThisExpressionSyntax: return "this scene";
            case IdentifierNameSyntax or QualifiedNameSyntax: return Name(e, scope);
            case MemberAccessExpressionSyntax member: return Member(member, scope);
            case ConditionalAccessExpressionSyntax conditional: return Conditional(conditional, scope);
            case InvocationExpressionSyntax call: return Call(call, scope);
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } or IsPatternExpressionSyntax:
                return Condition(e, scope);
            case PrefixUnaryExpressionSyntax prefix:
                return prefix.OperatorToken.Text is "++" or "--" ? Describe(prefix.Operand, scope) : prefix.OperatorToken.Text + Describe(prefix.Operand, scope);
            case PostfixUnaryExpressionSyntax postfix: return Describe(postfix.Operand, scope);
            case ArrayCreationExpressionSyntax { Initializer: { } listed }: return $"{listed.Expressions.Count} listed values";
            case ImplicitArrayCreationExpressionSyntax { Initializer: var listed }: return $"{listed.Expressions.Count} listed values";
            case CollectionExpressionSyntax listed: return $"{listed.Elements.Count} listed values";
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } joined when code.Type(joined)?.SpecialType == SpecialType.System_String:
                return Template(joined, scope);
            case BinaryExpressionSyntax binary:
                return binary.Kind() switch
                {
                    SyntaxKind.AddExpression => Math(" + "),
                    SyntaxKind.SubtractExpression => Math(" - "),
                    SyntaxKind.MultiplyExpression => Math(" × "),
                    SyntaxKind.DivideExpression => Math(" / "),
                    SyntaxKind.ModuloExpression => Math(" mod "),
                    SyntaxKind.CoalesceExpression => Describe(binary.Left, scope),
                    _ => Condition(e, scope)
                };
                string Math(string symbol) => Operand(binary.Left) + symbol + Operand(binary.Right);
                string Operand(ExpressionSyntax side) => side is ParenthesizedExpressionSyntax && CodeModel.Strip(side) is BinaryExpressionSyntax or ConditionalExpressionSyntax
                    ? $"({Describe(side, scope)})" : Describe(side, scope);
            case ConditionalExpressionSyntax choice:
                return $"{Describe(choice.WhenTrue, scope)} if {Condition(choice.Condition, scope)}, otherwise {Describe(choice.WhenFalse, scope)}";
            case SwitchExpressionSyntax choice: return $"depends on {Describe(choice.GoverningExpression, scope)}";
            case BaseObjectCreationExpressionSyntax created:
                var type = code.Type(created)?.Name ?? "";
                var arguments = created.ArgumentList?.Arguments.Select(a => Describe(a.Expression, scope)).ToList() ?? [];
                return type == "Vec2" ? $"({string.Join(", ", arguments)})" : "new " + Words.ComponentName(type);
            case InterpolatedStringExpressionSyntax text:
                return "\"" + string.Concat(text.Contents.Select(part => part is InterpolationSyntax hole
                    ? "{" + Words.Clip(Describe(hole.Expression, scope), 24) + "}" : part.ToString())) + "\"";
            case ElementAccessExpressionSyntax element:
                return $"{Describe(element.Expression, scope)}[{string.Join(", ", element.ArgumentList.Arguments.Select(a => Describe(a.Expression, scope)))}]";
            case AssignmentExpressionSyntax assignment: return Describe(assignment.Left, scope);
            case DefaultExpressionSyntax: return "nothing";
            default: return Raw(e);
        }
    }

    // "Amount: " + quantity reads as one piece of text with a hole in it.
    private string Template(ExpressionSyntax e, Binding scope) => "\"" + string.Concat(Flatten(e, SyntaxKind.AddExpression).Select(part => part switch
    {
        LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } s => s.Token.ValueText.ReplaceLineEndings(" "),
        InterpolatedStringExpressionSyntax => Describe(part, scope).Trim('"'),
        _ => "{" + Words.Clip(Describe(part, scope), 24) + "}"
    })) + "\"";

    private string Name(ExpressionSyntax e, Binding scope)
    {
        var symbol = code.Symbol(e);
        if (symbol == null) return Raw(e);
        if (scope.Names.TryGetValue(symbol, out var given)) return given;
        if (symbol is IParameterSymbol && scope.Arguments.TryGetValue(symbol.OriginalDefinition, out var bound))
            return Describe(bound.Expression, bound.Scope);
        return NameOf(symbol, scope);
    }

    public string NameOf(ISymbol symbol, Binding scope)
    {
        if (symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum }) return Words.Split(symbol.Name);
        if (symbol is INamedTypeSymbol) return Words.ComponentName(symbol.Name);
        if (symbol is ILocalSymbol local && EntityBehind(local, scope) is { } entity) return entity;
        var type = (symbol as ILocalSymbol)?.Type ?? (symbol as IParameterSymbol)?.Type;
        if (CodeModel.Is(type, "Component"))
        {
            if (symbol.Name.Equals(type!.Name, StringComparison.OrdinalIgnoreCase)) return Words.ComponentName(type.Name);
            if (type.Name.Length > 1 && symbol.Name.Length > type.Name.Length && symbol.Name.EndsWith(type.Name[1..], StringComparison.Ordinal))
                return Words.Lower(symbol.Name[..^(type.Name.Length - 1)]);
        }
        return Words.Lower(symbol.Name);
    }

    // `ballTransform` is a handle to the ball, so it reads as "ball"; what was fetched from it is
    // already said by the property that follows.
    private string? EntityBehind(ILocalSymbol local, Binding scope)
    {
        if (Initializer(local) is { } value)
        {
            value = CodeModel.Strip(value);
            if (IsComponentLookup(value, out var owner)) return Describe(owner, scope);
            if (value is InvocationExpressionSyntax call && code.Symbol(call) is IMethodSymbol { Name: "GetEntityWithTag" } && call.ArgumentList.Arguments.Count == 1
                && code.Constant(call.ArgumentList.Arguments[0].Expression) is string tag) return tag;
            return null;
        }
        if (local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not SingleVariableDesignationSyntax designation) return null;
        if (designation.Parent?.Parent is ArgumentSyntax && designation.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } lookup
            && code.Symbol(lookup) is IMethodSymbol { Name: "TryGetComponent" } && Receiver(lookup) is { } from)
        {
            string name = Describe(from, scope);
            return name.Length > 1 ? name : null;
        }
        if (CodeModel.Is(local.Type, "Entity") && designation.FirstAncestorOrSelf<ForEachVariableStatementSyntax>() is { } loop
            && CodeModel.Strip(loop.Expression) is InvocationExpressionSyntax query && code.Symbol(query) is IMethodSymbol { TypeArguments.Length: > 0 } found)
            return Words.ComponentName(found.TypeArguments[0].Name);
        return null;
    }

    private bool IsComponentLookup(ExpressionSyntax value, out ExpressionSyntax owner)
    {
        owner = value;
        if (value is not InvocationExpressionSyntax call || code.Symbol(call) is not IMethodSymbol method) return false;
        if (method.Name is not ("GetComponent" or "TryGetComponent") || !CodeModel.Is(method.ContainingType, "Entity")) return false;
        if (Receiver(call) is not { } receiver) return false;
        owner = receiver;
        return true;
    }

    private string Member(MemberAccessExpressionSyntax member, Binding scope)
    {
        var symbol = code.Symbol(member);
        if (symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum }) return Words.Split(symbol.Name);
        if (symbol is { IsStatic: true } || member.Expression is ThisExpressionSyntax or BaseExpressionSyntax) return Words.Lower(member.Name.Identifier.Text);
        if (IsRulebook(member.Expression)) return Words.Lower(member.Name.Identifier.Text);
        string owner = Describe(member.Expression, scope);
        return member.Name.Identifier.Text switch
        {
            "Value" or "HasValue" => owner,
            "Count" or "Length" when !code.IsOwn(symbol) && !CodeModel.Is(symbol?.ContainingType, "Vec2") => "number of " + owner,
            "X" or "Y" => owner + " " + member.Name.Identifier.Text,
            var name => owner + " " + Words.Lower(name)
        };
    }

    // A scene often keeps its rules in one object ("World" of type EmberbrookWorld, "board" of
    // type TetrisBoard). Its members are the game's own state, so the holder's name adds nothing.
    private bool IsRulebook(ExpressionSyntax e)
    {
        var symbol = code.Symbol(e);
        var type = symbol switch { IFieldSymbol { IsStatic: false } f => f.Type, IPropertySymbol { IsStatic: false } p => p.Type, _ => null };
        return type is { TypeKind: TypeKind.Class } && code.IsOwn(type) && !CodeModel.Is(type, "Component") && e is IdentifierNameSyntax
            && type.Name.Length > symbol!.Name.Length && type.Name.EndsWith(symbol.Name.Trim('_'), StringComparison.OrdinalIgnoreCase);
    }

    private string Conditional(ConditionalAccessExpressionSyntax e, Binding scope)
    {
        string owner = Describe(e.Expression, scope);
        return e.WhenNotNull switch
        {
            MemberBindingExpressionSyntax m => owner + " " + Words.Lower(m.Name.Identifier.Text),
            InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax m } => m.Name.Identifier.Text is "GetComponent" or "TryGetComponent"
                ? owner : owner + " " + Words.Lower(m.Name.Identifier.Text),
            _ => owner
        };
    }

    private string Call(InvocationExpressionSyntax call, Binding scope)
    {
        if (IsComponentLookup(call, out var owner)) return Describe(owner, scope);
        var method = code.Symbol(call) as IMethodSymbol;
        string name = method?.Name ?? Raw(call.Expression);
        var arguments = call.ArgumentList.Arguments.Where(a => a.Expression is not DeclarationExpressionSyntax).Select(a => a.Expression).ToList();
        string First() => arguments.Count > 0 ? Describe(arguments[0], scope) : "";
        if (method?.ContainingType?.Name == "Math")
            return name switch
            {
                "Abs" => $"|{First()}|",
                "Max" when arguments.Count == 2 => $"the larger of {First()} and {Describe(arguments[1], scope)}",
                "Min" when arguments.Count == 2 => $"the smaller of {First()} and {Describe(arguments[1], scope)}",
                "Clamp" when arguments.Count == 3 => $"{First()} kept within {Describe(arguments[1], scope)} to {Describe(arguments[2], scope)}",
                "Floor" or "Ceiling" or "Round" => First(),
                _ => $"{Words.Lower(name)}({string.Join(", ", arguments.Select(a => Describe(a, scope)))})"
            };
        var receiver = Receiver(call);
        string on = receiver == null || method is { IsStatic: true, IsExtensionMethod: false } || IsRulebook(receiver) ? ""
            : receiver is ParenthesizedExpressionSyntax && CodeModel.Strip(receiver) is BinaryExpressionSyntax ? $"({Describe(receiver, scope)})" : Describe(receiver, scope);
        switch (code.IsOwn(method) && name is not ("DistanceTo" or "Distance") ? "" : name)
        {
            case "DistanceTo" or "Distance" when arguments.Count == 1: return $"distance from {on} to {First()}";
            case "Normalize": return "direction of " + on;
            case "Length" or "LengthSquared" or "Count" when arguments.Count == 0: return (name == "Count" ? "number of " : "length of ") + on;
            case "Count": return "how many " + on + " match";
            case "Any" or "All" or "Count" when arguments is [LambdaExpressionSyntax { ExpressionBody: { } test } each] && Only(each) is { } item:
                return $"{(name == "Any" ? "any of" : name == "All" ? "all of" : "number of")} {on} where {Condition(test, scope.Name(item, "it"))}";
            case "Any" or "FirstOrDefault" or "First" or "Single" or "SingleOrDefault" or "Last" or "LastOrDefault":
                return $"{(name == "Any" ? "any" : name.StartsWith("Last", StringComparison.Ordinal) ? "last" : "first")} {on}";
            case "Where" or "ToArray" or "ToList" or "Select" or "OrderBy" when receiver != null: return on;
            case "ToString": return on;
            case "GetEntitiesWithTag" or "GetEntityWithTag" when arguments.Count == 1: return Unquote(First());
            case "GetEntitiesWithComponent" or "GetEntitiesWithComponents" or "GetEntitiesWith" when method!.TypeArguments.Length > 0:
                return "entities with " + Words.List(method.TypeArguments.Select(t => Words.ComponentName(t.Name)).ToList(), "and");
            case "GetValues" when method!.TypeArguments.Length == 1: return "every " + Words.Lower(method.TypeArguments[0].Name);
            case "NextDouble": return "a random amount";
            case "Next" when code.Type(receiver ?? call)?.Name == "Random": return "a random number";
        }
        string phrase = Words.Lower(name);
        string prefix = on.Length > 0 && on != "this scene" ? on + " " : "";
        if (arguments.Count == 0) return prefix + phrase;
        var shown = arguments.Select(a => Describe(a, scope)).ToList();
        if (shown.Count == 1 && method is { ReturnsVoid: false } && method.ReturnType.SpecialType != SpecialType.System_Boolean)
            return prefix + phrase + (EndsWithPreposition(phrase) ? " " : " of ") + shown[0];
        if (shown.Count == 1 && phrase.StartsWith("is ", StringComparison.Ordinal)) return $"{prefix}{shown[0]} {phrase}";
        return $"{prefix}{phrase} ({string.Join(", ", shown)})";
    }

    private ISymbol? Only(LambdaExpressionSyntax lambda) => lambda switch
    {
        SimpleLambdaExpressionSyntax simple => code.Declared(simple.Parameter),
        ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: [var one] } => code.Declared(one),
        _ => null
    };

    private static bool EndsWithPreposition(string phrase) =>
        phrase.Split(' ')[^1] is "of" or "at" or "for" or "with" or "to" or "from" or "in" or "on" or "by";
}

// Fields that a scene winds up or down by the frame time. Knowing them turns "fireTimer <= 0"
// into "fire timer has run out" and keeps the winding itself out of the way.
internal sealed class TimerIndex
{
    private static readonly HashSet<string> DeltaNames = new(StringComparer.OrdinalIgnoreCase)
        { "dt", "delta", "deltaSeconds", "deltaTime", "elapsed", "elapsedSeconds", "seconds" };

    private readonly HashSet<ISymbol> timers = new(SymbolEqualityComparer.Default);

    public TimerIndex(CodeModel code)
    {
        foreach (var tree in code.Compilation.SyntaxTrees)
            foreach (var assignment in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
                if (Winds(assignment) != 0 && code.Symbol(assignment.Left) is { Kind: SymbolKind.Field or SymbolKind.Property } target)
                    timers.Add(target.OriginalDefinition);
    }

    public bool IsTimer(ISymbol? symbol) => symbol != null && timers.Contains(symbol.OriginalDefinition);

    public static int Winds(AssignmentExpressionSyntax a)
    {
        if (a.IsKind(SyntaxKind.SubtractAssignmentExpression)) return IsDelta(a.Right) ? -1 : 0;
        if (a.IsKind(SyntaxKind.AddAssignmentExpression)) return IsDelta(a.Right) ? 1 : 0;
        return a.IsKind(SyntaxKind.SimpleAssignmentExpression)
            && CodeModel.Strip(a.Right) is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Max" } } max
            && max.ArgumentList.Arguments.Select(x => CodeModel.Strip(x.Expression)).OfType<BinaryExpressionSyntax>()
                .Any(b => b.IsKind(SyntaxKind.SubtractExpression) && IsDelta(b.Right) && b.Left.ToString() == a.Left.ToString()) ? -1 : 0;
    }

    private static bool IsDelta(ExpressionSyntax e) =>
        CodeModel.Strip(e) is IdentifierNameSyntax id && DeltaNames.Contains(id.Identifier.Text);
}
