using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// Turns C# expressions into short phrases. It never evaluates anything: a phrase it cannot
// improve on falls back to the source text, so the graph is wordier rather than wrong.
internal sealed class ExpressionText(CodeModel code, TimerIndex timers, string? tagPrefix)
{
    public string Tag(string tag) => Words.Tag(tag, tagPrefix);

    private int depth;

    // How the phrase just made is joined at its outermost level: " and ", " or " or not at all.
    private string joined = "";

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
        joined = "";
        try
        {
            string said = Test(CodeModel.Strip(expression), scope, negated);
            var core = CodeModel.Strip(expression);
            while (core is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not) core = CodeModel.Strip(not.Operand);
            if (!core.IsKind(SyntaxKind.LogicalAndExpression) && !core.IsKind(SyntaxKind.LogicalOrExpression)) joined = "";
            return said;
        }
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
            case IdentifierNameSyntax when code.Symbol(e) is { } symbol && scope.Facts.TryGetValue(symbol, out bool fact): return fact;
            case IdentifierNameSyntax: return Passed(e, scope) as bool?;
            default: return null;
        }
    }

    private object? Passed(ExpressionSyntax e, Binding scope) =>
        code.Symbol(e) is IParameterSymbol && code.Resolve(e, scope) is var (argument, _) && argument.Expression != e ? code.Constant(argument.Expression) : null;

    private string Join(BinaryExpressionSyntax binary, Binding scope, bool negated)
    {
        if (!negated && Collision(binary) is { } hit) return hit;
        bool and = binary.IsKind(SyntaxKind.LogicalAndExpression);
        var terms = Flatten(binary, binary.Kind()).Where(t => Known(t, scope) == null).ToList();
        if (terms.Count == 1) return Condition(terms[0], scope, negated);
        if (!and && SameSubject(terms, scope, negated) is { } merged) { joined = ""; return merged; }
        string word = and != negated ? " and " : " or ";
        var texts = new List<string>();
        foreach (var term in terms)
        {
            string said = Condition(term, scope, negated);
            // Brackets go wherever a different joining word sits inside, counting lists such as "1 or 2".
            texts.Add(joined.Length > 0 && joined != word || joined.Length == 0 && (said.Contains(" or ", StringComparison.Ordinal) || said.Contains(" and ", StringComparison.Ordinal)) && !Words.IsBracketed(said) ? $"({said})" : said);
        }
        joined = word;
        return string.Join(word, texts.Distinct());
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
        return $"{Subject(tests[0].Left, scope)} is {OneOf(tests.Select(t => Answer(t, scope)).ToList(), negated)}";
    }

    // "not 1 or 2" can be read two ways; "neither 1 nor 2" cannot.
    private static string OneOf(List<string> choices, bool negated) => !negated ? Words.List(choices)
        : choices.Count == 1 ? "not " + choices[0] : choices.Count == 2 ? $"neither {choices[0]} nor {choices[1]}" : "none of " + Words.List(choices);

    private bool IsTag(ExpressionSyntax e) => CodeModel.Strip(e) is MemberAccessExpressionSyntax { Name.Identifier.Text: "Tag" } m && CodeModel.Is(code.Type(m.Expression), "Entity");

    private string Subject(ExpressionSyntax e, Binding scope) => IsTag(e) ? Describe(((MemberAccessExpressionSyntax)CodeModel.Strip(e)).Expression, scope) : Describe(e, scope);

    private string Answer(BinaryExpressionSyntax test, Binding scope) =>
        IsTag(test.Left) && code.Constant(test.Right) is string tag ? Tag(tag) : Unquote(Describe(test.Right, scope));

    // "There is a boss", or "no boss".
    public string Exists(ExpressionSyntax e, Binding scope, bool negated)
    {
        string what = Describe(e, scope);
        if (what == "it") return negated ? "it is missing" : "it exists";
        return negated ? "no " + what : "there is " + (what.StartsWith("the ", StringComparison.Ordinal) ? "" : what[0] is 'a' or 'e' or 'i' or 'o' or 'u' ? "an " : "a ") + what;
    }

    private string? Comparison(BinaryExpressionSyntax b, Binding scope, bool negated)
    {
        var kind = b.Kind();
        // `x is Stage.Won` parses as a type test, but asks the same question as `==`.
        if (kind == SyntaxKind.IsExpression)
        {
            if (code.Constant(b.Right) == null) return $"{Describe(b.Left, scope)} is {(negated ? "not " : "")}{Words.A(Words.ComponentName(b.Right.ToString()))}";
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
        if (IsNull(b.Right) && (equal || unequal)) return Exists(b.Left, scope, negated: equal);
        if ((equal || unequal) && code.Constant(b.Right) is 0 && CodeModel.Strip(b.Left) is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.ModuloExpression } mod)
            return $"{Describe(mod.Left, scope)} is {(equal ? "" : "not ")}a multiple of {Describe(mod.Right, scope)}";
        if (equal && Chance(b, scope) is { } chance) return chance;

        string left = Subject(b.Left, scope);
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
        return verb == null ? null : left + verb + Answer(b, scope);
    }

    private string? Chance(BinaryExpressionSyntax b, Binding scope)
    {
        if (CodeModel.Strip(b.Left) is not InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Next" } } call
            || code.Type(((MemberAccessExpressionSyntax)call.Expression).Expression)?.Name != "Random") return null;
        var arguments = call.ArgumentList.Arguments;
        if (arguments.Count == 0) return null;
        double low = arguments.Count > 1 && code.Constant(arguments[0].Expression) is { } l ? Convert.ToDouble(l) : 0;
        return code.Constant(b.Right) is { } wanted && Convert.ToDouble(wanted) >= low && code.Constant(arguments[^1].Expression) is { } high && Convert.ToDouble(wanted) < Convert.ToDouble(high) && Convert.ToDouble(high) - low is > 1 and var sides
            ? $"a 1 in {sides} chance comes up" : null;
    }

    private string Truth(ExpressionSyntax e, Binding scope, bool negated)
    {
        var symbol = code.Symbol(e);
        if (symbol != null && scope.Claims.TryGetValue(symbol, out var claims)) return negated ? claims.No : claims.Yes;
        if (symbol is ILocalSymbol local && code.Initializer(local) is { } value && LooksLikeCollisionTest(value) && !negated
            && Collision(value) is { } hit) return hit;
        if (symbol is ILocalSymbol { Type.SpecialType: SpecialType.System_Boolean } named && code.Initializer(named) is { } meaning
            && CodeModel.Strip(meaning) is BinaryExpressionSyntax && Condition(meaning, scope) is { Length: < 60 } because)
            return $"{(negated ? "not " : "")}{Describe(e, scope)} ({because})";
        if (e is MemberAccessExpressionSyntax { Name.Identifier.Text: "Active" } active && CodeModel.Is(code.Type(active.Expression), "Entity"))
            return Describe(active.Expression, scope) + (negated ? " is already gone" : " is still active");
        if (e is InvocationExpressionSyntax call && symbol is IMethodSymbol method)
        {
            if (method.Name is "TryGetComponent" or "HasComponent" && method.TypeArguments.Length == 1 && Receiver(call) is { } owner)
                return $"{Describe(owner, scope)} {(negated ? "has no" : "has")} {Words.ComponentName(method.TypeArguments[0].Name)}";
            if (method.ContainingType?.Name == "CollisionEvent" && CodeModel.InEngine(method) && ContactWords(call, method, scope) is { } contact)
                return negated ? $"not ({contact})" : contact;
            if (method.Name is "Contains" or "ContainsKey" or "TryGetValue" && call.ArgumentList.Arguments.Count > 0 && Receiver(call) is { } holder)
                return $"{Describe(holder, scope)} {(negated ? "does not contain" : "contains")} {Describe(call.ArgumentList.Arguments[0].Expression, scope)}";
            if (method.Name is "StartsWith" && call.ArgumentList.Arguments.Count > 0 && Receiver(call) is { } text)
                return $"{Describe(text, scope)} {(negated ? "does not start" : "starts")} with {Describe(call.ArgumentList.Arguments[0].Expression, scope)}";
        }
        string claim = Describe(e, scope);
        if (!negated) return claim.StartsWith("is ", StringComparison.Ordinal) ? claim[3..] : claim;
        // Only a plain name such as `target.IsEnemy` can be turned round inside its own words.
        if (e is not InvocationExpressionSyntax) return Words.Not(claim);
        string head = claim.Split(" (")[0];
        return head.StartsWith("for ", StringComparison.Ordinal) || head.Contains(" is ", StringComparison.Ordinal) || head.Contains(" has ", StringComparison.Ordinal) ? $"not ({claim})" : "not " + claim;
    }

    // Both helpers also refuse a contact with something destroyed earlier in the same frame.
    private string? ContactWords(InvocationExpressionSyntax call, IMethodSymbol method, Binding scope)
    {
        const string alive = ", with neither gone yet";
        var arguments = call.ArgumentList.Arguments;
        return method.Name switch
        {
            "TryMatch" when arguments.Count >= 2 => $"{TagWords(arguments[0].Expression, scope)} hits {TagWords(arguments[1].Expression, scope)}{alive}",
            "TryGetOther" when arguments.Count >= 1 => $"{Describe(arguments[0].Expression, scope)} hits something{alive}",
            _ => null
        };
    }

    private string TagWords(ExpressionSyntax e, Binding scope) => code.Constant(code.Resolve(e, scope).Argument.Expression) is string tag ? Tag(tag) : Describe(e, scope);

    // The cases of a `switch` on a tag are tags too.
    public string CaseWords(PatternSyntax pattern, ExpressionSyntax subject, Binding scope)
    {
        if (!IsTag(subject)) return PatternWords(pattern, scope);
        var choices = Alternatives(pattern).ToList();
        return choices.All(c => c is ConstantPatternSyntax k && code.Constant(k.Expression) is string)
            ? Words.List(choices.Select(c => Tag((string)code.Constant(((ConstantPatternSyntax)c).Expression)!)).ToList()) : PatternWords(pattern, scope);
    }

    public string CaseWords(ExpressionSyntax value, ExpressionSyntax subject, Binding scope) =>
        IsTag(subject) && code.Constant(value) is string tag ? Tag(tag) : Describe(value, scope).Trim('"');

    public string SwitchSubject(ExpressionSyntax e, Binding scope) => Subject(e, scope);

    private static ExpressionSyntax? Receiver(InvocationExpressionSyntax call) => CodeModel.Receiver(call);

    private bool LooksLikeCollisionTest(ExpressionSyntax e) => Collision(e) != null;

    // "A is ball and B is wall, or the other way round" is how scenes ask one question: did the
    // ball hit the wall. Only exactly that shape is read so; one order alone means less.
    private string? Collision(ExpressionSyntax e)
    {
        var orders = Flatten(e, SyntaxKind.LogicalOrExpression).ToList();
        if (orders.Count != 2) return null;
        var first = Order(orders[0]);
        var second = Order(orders[1]);
        if (first == null || second == null || first.Value.A == first.Value.B) return null;
        return first.Value.A == second.Value.B && first.Value.B == second.Value.A ? $"{first.Value.A} hits {first.Value.B}" : null;
    }

    private (string A, string B)? Order(ExpressionSyntax e)
    {
        var parts = Flatten(e, SyntaxKind.LogicalAndExpression).Select(p => SideTest(p, 0)).ToList();
        if (parts.Count != 2 || parts[0] is not { } x || parts[1] is not { } y || x.Side == y.Side) return null;
        return x.Side == "A" ? (x.Tag, y.Tag) : (y.Tag, x.Tag);
    }

    private (string Side, string Tag)? SideTest(ExpressionSyntax e, int level)
    {
        e = CodeModel.Strip(e);
        if (level > 4) return null;
        return e switch
        {
            BinaryExpressionSyntax b when b.IsKind(SyntaxKind.EqualsExpression) && Side(b.Left) is { } side && code.Constant(b.Right) is string tag => (side, Tag(tag)),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "StartsWith" } m, ArgumentList.Arguments: [var start] }
                when Side(m.Expression) is { } from && code.Constant(start.Expression) is string prefix => (from, "any " + Tag(prefix)),
            IdentifierNameSyntax when code.Symbol(e) is ILocalSymbol local && code.Initializer(local) is { } value => SideTest(value, level + 1),
            _ => null
        };
    }

    private string? Side(ExpressionSyntax e)
    {
        e = CodeModel.Strip(e);
        if (e is IdentifierNameSyntax && code.Symbol(e) is ILocalSymbol local && code.Initializer(local) is { } value) e = CodeModel.Strip(value);
        return e is MemberAccessExpressionSyntax { Name.Identifier.Text: "Tag", Expression: MemberAccessExpressionSyntax side }
            && code.Type(side.Expression)?.Name == "CollisionEvent" ? side.Name.Identifier.Text : null;
    }

    public string PatternWords(PatternSyntax pattern, Binding scope)
    {
        string words = Pattern(pattern, scope, false);
        return Bare(words);
    }

    // What follows "is" when the pattern is one of several, or part of a larger one.
    private static string Bare(string text) => text.StartsWith("is ", StringComparison.Ordinal) ? text[3..] == "missing" ? "nothing" : text[3..] : text == "exists" ? "something" : text;

    // Lists of different kinds inside each other keep their brackets.
    private string PatternPart(PatternSyntax pattern, Binding scope, string inside)
    {
        string words = Bare(Pattern(pattern, scope, false));
        return !Words.IsBracketed(words, inside == " and " ? " or " : " and ") ? $"({words})" : words;
    }

    private string Pattern(PatternSyntax pattern, Binding scope, bool negated)
    {
        string not = negated ? "is not " : "is ";
        switch (pattern)
        {
            case ParenthesizedPatternSyntax p: return Pattern(p.Pattern, scope, negated);
            case UnaryPatternSyntax u: return Pattern(u.Pattern, scope, !negated);
            case ConstantPatternSyntax c: return IsNull(c.Expression) ? (negated ? "exists" : "is missing") : not + Unquote(Describe(c.Expression, scope));
            case BinaryPatternSyntax { RawKind: (int)SyntaxKind.OrPattern }:
                return "is " + OneOf(Alternatives(pattern).Select(p => PatternPart(p, scope, " or ")).ToList(), negated);
            case BinaryPatternSyntax both:
                string range = PatternPart(both.Left, scope, " and ") + " and " + PatternPart(both.Right, scope, " and ");
                return negated ? $"is not ({range})" : "is " + range;
            case RelationalPatternSyntax r: return (negated ? "is not " : "is ") + r.OperatorToken.Text.Replace(">=", "≥").Replace("<=", "≤") + " " + Describe(r.Expression, scope);
            case VarPatternSyntax: return not + "anything";
            case RecursivePatternSyntax { Type: null, PositionalPatternClause: null, PropertyPatternClause.Subpatterns.Count: 0 }: return negated ? "is missing" : "exists";
            case DeclarationPatternSyntax d: return not + Words.A(Words.ComponentName(d.Type.ToString()));
            case TypePatternSyntax t: return not + Words.A(Words.ComponentName(t.Type.ToString()));
            default: return not + Raw(pattern);
        }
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
            case CastExpressionSyntax cast:
                string whole = Describe(cast.Expression, scope);
                bool cuts = code.Type(cast)?.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 && code.Type(cast.Expression)?.SpecialType is SpecialType.System_Double or SpecialType.System_Single or SpecialType.System_Decimal;
                return !cuts || whole.EndsWith(" rounded down", StringComparison.Ordinal) || whole.EndsWith(" rounded up", StringComparison.Ordinal) || whole.EndsWith(" rounded", StringComparison.Ordinal) ? whole : "the whole part of " + Part(cast.Expression, scope);
            case ThisExpressionSyntax: return "this scene";
            case FieldExpressionSyntax kept: return Words.Lower(kept.FirstAncestorOrSelf<PropertyDeclarationSyntax>()?.Identifier.Text ?? "field");
            case IdentifierNameSyntax or QualifiedNameSyntax: return Name(e, scope);
            case MemberAccessExpressionSyntax member: return Member(member, scope);
            case ConditionalAccessExpressionSyntax conditional: return Conditional(conditional, scope);
            case InvocationExpressionSyntax call: return Call(call, scope);
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } or IsPatternExpressionSyntax:
                return Condition(e, scope);
            case PrefixUnaryExpressionSyntax prefix:
                return prefix.OperatorToken.Text is "++" or "--" ? Describe(prefix.Operand, scope) : prefix.OperatorToken.Text + Part(prefix.Operand, scope);
            // `x++` hands over the value from before the change, which is listed as its own step.
            case PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } postfix when code.Symbol(CodeModel.Strip(postfix.Operand)) is not ILocalSymbol:
                return $"{Describe(postfix.Operand, scope)} before its {(postfix.OperatorToken.Text == "++" ? "+1" : "-1")}";
            case PostfixUnaryExpressionSyntax postfix: return Describe(postfix.Operand, scope);
            case ArrayCreationExpressionSyntax { Initializer: null, Type.RankSpecifiers: [{ Sizes: [var size] }] }: return "an empty list of " + Describe(size, scope);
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
                    SyntaxKind.ModuloExpression => "the remainder of " + Math(" ÷ "),
                    SyntaxKind.CoalesceExpression => $"{Describe(binary.Left, scope)}, or {Describe(binary.Right, scope)} if missing",
                    SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression or SyntaxKind.LessThanExpression
                        or SyntaxKind.LessThanOrEqualExpression or SyntaxKind.GreaterThanExpression or SyntaxKind.GreaterThanOrEqualExpression or SyntaxKind.IsExpression => Condition(e, scope),
                    _ => Raw(e)
                };
                string Math(string symbol) => Side(binary.Left, false) + symbol + Side(binary.Right, true);
                // Sums run left to right on the page as in the code, so only that much needs no brackets.
                string Side(ExpressionSyntax side, bool right) => side is BinaryExpressionSyntax inner && !right && !binary.IsKind(SyntaxKind.ModuloExpression) && !inner.IsKind(SyntaxKind.ModuloExpression)
                    || side is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.MultiplyExpression } && binary.Kind() is SyntaxKind.AddExpression or SyntaxKind.SubtractExpression
                    ? Describe(side, scope) : Part(side, scope);
            case ConditionalExpressionSyntax choice:
                if (Known(choice.Condition, scope) is { } settled) return Describe(settled ? choice.WhenTrue : choice.WhenFalse, scope);
                string yes = Describe(choice.WhenTrue, scope);
                return $"{(yes.Contains(" if ", StringComparison.Ordinal) && !Words.IsBracketed(yes, " if ") ? $"({yes})" : yes)} if {Condition(choice.Condition, scope)}, otherwise {Describe(choice.WhenFalse, scope)}";
            case SwitchExpressionSyntax choice: return $"depends on {Describe(choice.GoverningExpression, scope)}";
            case BaseObjectCreationExpressionSyntax created:
                var type = code.Type(created)?.Name ?? "";
                var arguments = created.ArgumentList?.Arguments.Select(a => Item(a.Expression, scope)).ToList() ?? [];
                return type == "Vec2" ? $"({string.Join(", ", arguments)})" : "new " + Words.ComponentName(type);
            case InterpolatedStringExpressionSyntax text:
                return "\"" + string.Concat(text.Contents.Select(part => part is InterpolationSyntax hole
                    ? "{" + Words.Clip(Describe(hole.Expression, scope), 24) + "}" : part.ToString())) + "\"";
            case ElementAccessExpressionSyntax element:
                if (element.ArgumentList.Arguments is [{ Expression: PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.IndexExpression, Operand: LiteralExpressionSyntax { Token.ValueText: "1" } } }]) return "last of " + Describe(element.Expression, scope);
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

    // One amount inside a larger one. Anything of more than one part gets brackets, because "the
    // remainder of a ÷ 5 + 1" could be read two ways.
    private string Part(ExpressionSyntax e, Binding scope)
    {
        string words = Describe(e, scope);
        var core = CodeModel.Strip(e);
        while (core is CastExpressionSyntax cast) core = CodeModel.Strip(cast.Expression);
        bool several = core is BinaryExpressionSyntax or ConditionalExpressionSyntax or SwitchExpressionSyntax or PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.UnaryMinusExpression }
            || core is InvocationExpressionSyntax call && code.Symbol(call)?.ContainingType?.Name is "Math" or "MathF" && words.Contains(' ') && !words.StartsWith('|')
            || words.StartsWith("the whole part of ", StringComparison.Ordinal);
        return several && !(words.StartsWith('(') && Words.IsWhole(words)) ? $"({words})" : words;
    }

    // One entry in a list. A plain sum is clear there; words with their own "and" or comma are not.
    private string Item(ExpressionSyntax e, Binding scope)
    {
        string words = Describe(e, scope);
        if (CodeModel.Strip(e) is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.UnaryMinusExpression }) return words;
        return CodeModel.Strip(e) is BinaryExpressionSyntax { RawKind: not (int)SyntaxKind.ModuloExpression and not (int)SyntaxKind.CoalesceExpression } && !words.Contains(" and ", StringComparison.Ordinal) ? words : Part(e, scope);
    }

    private string Name(ExpressionSyntax e, Binding scope)
    {
        var symbol = code.Symbol(e);
        if (symbol == null) return Raw(e);
        if (scope.Names.TryGetValue(symbol, out var given)) return given;
        if (symbol is IParameterSymbol { Type.SpecialType: SpecialType.System_Double or SpecialType.System_Single } && symbol.Name is "deltaSeconds" or "deltaTime" or "dt") return "the frame's time";
        if (symbol is IParameterSymbol && scope.Arguments.TryGetValue(symbol.OriginalDefinition, out var bound))
            return Describe(bound.Expression, bound.Scope);
        return NameOf(symbol, scope);
    }

    public string NameOf(ISymbol symbol, Binding scope)
    {
        if (symbol is IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum }) return Words.Split(symbol.Name);
        if (symbol is INamedTypeSymbol { SpecialType: not SpecialType.None } basic) return basic.ToDisplayString();
        if (symbol is INamedTypeSymbol) return Words.ComponentName(symbol.Name);
        if (symbol is IParameterSymbol { Name: "value", ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.PropertySet } }) return "the new value";
        if (symbol is ILocalSymbol local)
        {
            if (EntityBehind(local, scope) is { } entity) return entity;
            // Another name for something else: a change to it is a change to that.
            if (local.IsRef && Behind(local) is { } real) return Describe(real, scope);
            if (code.Initializer(local) is { } same && CodeModel.Strip(same) is IdentifierNameSyntax or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax }) return Describe(same, scope);
        }
        var type = (symbol as ILocalSymbol)?.Type ?? (symbol as IParameterSymbol)?.Type;
        if (CodeModel.Is(type, "Component"))
        {
            if (symbol.Name.Equals(type!.Name, StringComparison.OrdinalIgnoreCase)) return Words.ComponentName(type.Name);
            if (type.Name.Length > 1 && symbol.Name.Length > type.Name.Length && symbol.Name.EndsWith(type.Name[1..], StringComparison.Ordinal))
                return Words.Lower(symbol.Name[..^(type.Name.Length - 1)]);
        }
        return Words.Lower(symbol.Name);
    }

    private ExpressionSyntax? Behind(ILocalSymbol local) => local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: RefExpressionSyntax { Expression: var real } } declared && CodeModel.Strip(real) is IdentifierNameSyntax or MemberAccessExpressionSyntax
        && !declared.FirstAncestorOrSelf<MemberDeclarationSyntax>()!.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(a => a.Right is RefExpressionSyntax && SymbolEqualityComparer.Default.Equals(code.Symbol(a.Left), local)) ? real : null;

    // `ballTransform` is a handle to the ball, so it reads as "ball"; what was fetched from it is
    // already said by the property that follows.
    private string? EntityBehind(ILocalSymbol local, Binding scope)
    {
        if (code.Initializer(local) is { } value)
        {
            value = CodeModel.Strip(value);
            while (value is CastExpressionSyntax cast) value = CodeModel.Strip(cast.Expression);
            if (IsComponentLookup(value, out var owner)) return Describe(owner, scope);
            if (value is InvocationExpressionSyntax call && code.Symbol(call) is IMethodSymbol { Name: "GetEntityWithTag" or "RequireEntityWithTag" } && call.ArgumentList.Arguments.Count == 1
                && code.Constant(call.ArgumentList.Arguments[0].Expression) is string tag) return Tag(tag);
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
        while (value is CastExpressionSyntax cast) value = CodeModel.Strip(cast.Expression);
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
        if (symbol?.Name == "Center" && CodeModel.Is(symbol.ContainingType, "Entity")) return "centre of " + Describe(member.Expression, scope);
        if (symbol?.Name == "AngleDegrees" && CodeModel.InEngine(symbol)) return $"angle of {Part(member.Expression, scope)} in degrees";
        if (symbol?.ContainingType?.Name == "CollisionEvent" && member.Name.Identifier.Text is "A" or "B") return member.Name.Identifier.Text == "A" ? "the first thing" : "the second thing";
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
            InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax { Name.Identifier.Text: "Invoke" } } call when code.Symbol(call) is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke } => Describe(call, scope),
            InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax m } => m.Name.Identifier.Text is "GetComponent" or "TryGetComponent"
                ? owner : owner + " " + Words.Lower(m.Name.Identifier.Text),
            _ => owner
        };
    }

    private string Call(InvocationExpressionSyntax call, Binding scope)
    {
        if (IsComponentLookup(call, out var owner)) return Describe(owner, scope);
        var method = code.Symbol(call) as IMethodSymbol;
        if (method?.MethodKind == MethodKind.DelegateInvoke)
        {
            string held = Describe(DelegateSources.Called(call), scope);
            return call.ArgumentList.Arguments.Count == 0 ? held : $"{held} ({string.Join(", ", call.ArgumentList.Arguments.Select(a => Item(a.Expression, scope)))})";
        }
        string name = method?.Name ?? Raw(call.Expression);
        var arguments = call.ArgumentList.Arguments.Where(a => a.Expression is not DeclarationExpressionSyntax && !a.RefKindKeyword.IsKind(SyntaxKind.OutKeyword)).Select(a => a.Expression).ToList();
        string First() => arguments.Count > 0 ? Describe(arguments[0], scope) : "";
        if (method?.ContainingType?.Name == "Math")
            return name switch
            {
                "Abs" => $"|{First()}|",
                "Max" when arguments.Count == 2 => $"the larger of {Item(arguments[0], scope)} and {Item(arguments[1], scope)}",
                "Min" when arguments.Count == 2 => $"the smaller of {Item(arguments[0], scope)} and {Item(arguments[1], scope)}",
                "Clamp" when arguments.Count == 3 => $"{Part(arguments[0], scope)} kept within {Part(arguments[1], scope)} to {Part(arguments[2], scope)}",
                "Floor" or "Ceiling" or "Round" when arguments.Count == 1 => Part(arguments[0], scope) + (name == "Floor" ? " rounded down" : name == "Ceiling" ? " rounded up" : " rounded"),
                "Pow" when arguments.Count == 2 => $"{Part(arguments[0], scope)} to the power of {Part(arguments[1], scope)}",
                _ => $"{Words.Lower(name)}({string.Join(", ", arguments.Select(a => Item(a, scope)))})"
            };
        var receiver = Receiver(call);
        string on = receiver == null || method is { IsStatic: true, IsExtensionMethod: false } || IsRulebook(receiver) ? ""
            : receiver is ParenthesizedExpressionSyntax && CodeModel.Strip(receiver) is BinaryExpressionSyntax ? $"({Describe(receiver, scope)})" : Describe(receiver, scope);
        switch (code.IsOwn(method) && name is not ("DistanceTo" or "Distance") ? "" : name)
        {
            case "DistanceTo" or "Distance" when arguments.Count == 1: return $"distance from {on} to {Part(arguments[0], scope)}";
            case "VelocityOf" when arguments.Count == 1 && method?.ContainingType?.Name == "CollisionEvent": return $"velocity of {First()} on impact";
            case "Normalize": return "direction of " + on;
            case "Length" or "LengthSquared" or "Count" when arguments.Count == 0: return (name == "Count" ? "number of " : name == "Length" ? "length of " : "squared length of ") + on;
            case "Any" or "All" or "Count" when arguments is [LambdaExpressionSyntax { ExpressionBody: { } test } each] && Only(each) is { } item:
                return name == "Count" ? $"number of {on} where {Condition(test, scope.Name(item, "it"))}" : $"for {(name == "Any" ? "at least one" : "every one")} in {on}, {Condition(test, scope.Name(item, "it"))}";
            case "Where" or "First" or "FirstOrDefault" or "Single" or "SingleOrDefault" or "Last" or "LastOrDefault" when arguments is [LambdaExpressionSyntax { ExpressionBody: { } match } finder] && Only(finder) is { } one:
                return $"{(name == "Where" ? "" : name.StartsWith("Last", StringComparison.Ordinal) ? "last " : "first ")}{on} where {Condition(match, scope.Name(one, "it"))}";
            case "Any" when arguments.Count == 0: return "any " + on;
            case "First" or "FirstOrDefault" or "Single" or "SingleOrDefault" or "Last" or "LastOrDefault" when arguments.Count == 0:
                return (name.StartsWith("Last", StringComparison.Ordinal) ? "last " : "first ") + on;
            case "ToArray" or "ToList" when receiver != null && arguments.Count == 0: return on;
            case "ToString": return on;
            case "GetEntitiesWithTag" or "GetEntityWithTag" or "RequireEntityWithTag" when arguments.Count == 1: return code.Constant(arguments[0]) is string tag ? Tag(tag) : Unquote(First());
            case "GetEntitiesWithComponent" or "GetEntitiesWithComponents" or "GetEntitiesWith" when method!.TypeArguments.Length > 0:
                return "entities with " + Words.List(method.TypeArguments.Select(t => Words.ComponentName(t.Name)).ToList(), "and");
            case "GetValues" when method!.TypeArguments.Length == 1: return "every " + Words.Lower(method.TypeArguments[0].Name);
            case "With" when receiver != null && CodeModel.Is(method?.ContainingType, "Entity"): return on;
            case "CreateEntity" when arguments.Count == 1 && CodeModel.Is(method?.ContainingType, "EntityManager"): return TagWords(arguments[0], scope);
            case "NextDouble": return "a random amount";
            case "Next" when code.Type(receiver ?? call)?.Name == "Random": return "a random number";
        }
        string phrase = Words.Lower(name);
        string prefix = on.Length > 0 && on != "this scene" ? on + " " : "";
        if (arguments.Count == 0) return prefix + phrase;
        var shown = arguments.Select(a => Item(a, scope)).ToList();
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

    public static bool IsDelta(ExpressionSyntax e) =>
        CodeModel.Strip(e) switch
        {
            CastExpressionSyntax cast => IsDelta(cast.Expression),
            IdentifierNameSyntax id => DeltaNames.Contains(id.Identifier.Text),
            _ => false
        };
}
