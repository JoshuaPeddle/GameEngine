using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// Reads a piece of text the way a player gets to see it: whole, and with every way it can turn
// out. Text that is kept elsewhere, in a property or behind a helper, is followed to where it is
// written. What cannot be followed stays as a hole with its name, "{coins}", and is never guessed.
internal sealed class ShownTexts(CodeModel code, ExpressionText text)
{
    private const int MostWays = 24, Deepest = 8;

    // Texts that are worked out in one place and shown in others, as a quest's title is.
    public IReadOnlyCollection<ExpressionSyntax> Followed => followed;
    private readonly HashSet<ExpressionSyntax> followed = [];

    private sealed record Piece(string Text, IReadOnlyList<string> When);

    public IReadOnlyList<ShownText> Of(ExpressionSyntax value, Binding scope) =>
        Read(value, scope, 0).Where(p => HasWords(p.Text) || p.Text.Contains('{')).DistinctBy(p => (p.Text, Words.All(p.When)))
            .Select(p => new ShownText(p.Text, p.When.Count == 0 ? null : Words.All(p.When))).ToList();

    // Something to read beside its holes.
    public static bool HasWords(string shown)
    {
        int level = 0, letters = 0;
        foreach (char c in shown)
        {
            if (c == '{') level++;
            else if (c == '}') level = Math.Max(0, level - 1);
            else if (level == 0 && char.IsLetter(c)) letters++;
        }
        return letters > 1;
    }

    private List<Piece> Read(ExpressionSyntax value, Binding scope, int depth)
    {
        value = CodeModel.Strip(value);
        if (code.Constant(value) is string fixedText) return [new Piece(fixedText.ReplaceLineEndings(" "), [])];
        if (code.Constant(value) is { } number) return [new Piece(Convert.ToString(number, System.Globalization.CultureInfo.InvariantCulture) ?? "", [])];
        if (depth > Deepest) return Hole();
        switch (value)
        {
            case ConditionalExpressionSyntax choice:
                if (text.Known(choice.Condition, scope) is { } settled) return Read(settled ? choice.WhenTrue : choice.WhenFalse, scope, depth + 1);
                return [.. When(choice.WhenTrue, text.Condition(choice.Condition, scope)), .. When(choice.WhenFalse, text.Condition(choice.Condition, scope, negated: true))];
            case SwitchExpressionSyntax choice:
                string subject = text.Describe(choice.GoverningExpression, scope);
                return choice.Arms.SelectMany(arm => When(arm.Expression, (arm.Pattern is DiscardPatternSyntax ? $"{subject} is anything else" : $"{subject} is {text.PatternWords(arm.Pattern, scope)}")
                    + (arm.WhenClause == null ? "" : " when " + text.Condition(arm.WhenClause.Condition, scope)))).ToList();
            case InterpolatedStringExpressionSyntax parts:
                return Join(parts.Contents.Select(part => part is InterpolationSyntax hole ? IsText(hole.Expression) ? Read(hole.Expression, scope, depth + 1) : [new Piece("{" + text.Describe(hole.Expression, scope) + "}", [])]
                    : [new Piece(((InterpolatedStringTextSyntax)part).TextToken.ValueText.ReplaceLineEndings(" "), [])]).ToList());
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } joined when IsText(joined):
                return Join(ExpressionText.Flatten(joined, SyntaxKind.AddExpression).Select(part => IsText(part) || code.Constant(part) != null ? Read(part, scope, depth + 1) : [new Piece("{" + text.Describe(part, scope) + "}", [])]).ToList());
            case InvocationExpressionSyntax call when code.Symbol(call) is IMethodSymbol method:
                if (method.ContainingType.SpecialType == SpecialType.System_String && CodeModel.Receiver(call) is { } plain && method.Name is "ToUpper" or "ToUpperInvariant")
                    return Read(plain, scope, depth + 1).Select(p => p with { Text = Upper(p.Text) }).ToList();
                if (method.ContainingType.SpecialType == SpecialType.System_String && CodeModel.Receiver(call) is { } same && method.Name is "Trim" or "TrimEnd" or "TrimStart") return Read(same, scope, depth + 1);
                if (!code.IsOwn(method) || CodeModel.IsVirtual(method) || CodeModel.BodyOf(method) is not { } body) return Hole();
                if (body is ExpressionSyntax arrow) return Read(arrow, scope.Enter(code, method, call.ArgumentList).For(method.ContainingType), depth + 1);
                // A helper that breaks a text into lines shows that text.
                return call.ArgumentList.Arguments.Where(a => IsText(a.Expression)).ToList() is [var only] ? Read(only.Expression, scope, depth + 1) : Hole();
            case IdentifierNameSyntax or MemberAccessExpressionSyntax:
                var (argument, symbol) = code.Resolve(value, scope);
                if (argument.Expression != value) return Read(argument.Expression, argument.Scope, depth + 1);
                if (symbol is ILocalSymbol local && code.Initializer(local) is { } built && IsText(built)) return Read(built, scope, depth + 1);
                if (symbol is IPropertySymbol { SetMethod: null, GetMethod: { } getter } && code.IsOwn(getter) && !CodeModel.IsVirtual(getter) && Given(getter) is { } given)
                {
                    followed.Add(given);
                    return Read(given, Binding.None.For(getter.ContainingType), depth + 1);
                }
                return Hole();
            default: return Hole();
        }

        List<Piece> Hole() => [new Piece("{" + text.Describe(value, scope) + "}", [])];

        IEnumerable<Piece> When(ExpressionSyntax arm, string condition) => Read(arm, scope, depth + 1).Select(p => p with { When = [condition, .. p.When] });
    }

    private bool IsText(ExpressionSyntax e) => code.Type(e)?.SpecialType == SpecialType.System_String;

    private static ExpressionSyntax? Given(IMethodSymbol getter) => CodeModel.BodyOf(getter) switch
    {
        ExpressionSyntax arrow => arrow,
        BlockSyntax { Statements: [ReturnStatementSyntax { Expression: { } returned }] } => returned,
        _ => null
    };

    // Every way the whole can read. A text with too many ways keeps the later parts as they are named.
    private static List<Piece> Join(List<List<Piece>> parts)
    {
        var whole = new List<Piece> { new("", []) };
        foreach (var part in parts)
            whole = part.Count == 0 ? whole : whole.Count * part.Count > MostWays
                ? whole.Select(w => w with { Text = w.Text + "{…}" }).ToList()
                : whole.SelectMany(w => part.Select(p => new Piece(w.Text + p.Text, [.. w.When, .. p.When]))).ToList();
        return whole;
    }

    private static string Upper(string shown)
    {
        int level = 0;
        return string.Concat(shown.Select(c =>
        {
            if (c == '{') level++;
            else if (c == '}') level--;
            return level == 0 ? char.ToUpperInvariant(c) : c;
        }));
    }

    // Works a text out for given stages, "THE COPPER PROMISE" for a quest at its first. Null as
    // soon as something decides that is not one of them.
    public string? Decide(ExpressionSyntax value, IReadOnlyDictionary<ISymbol, long> stages, int depth = 0)
    {
        value = CodeModel.Strip(value);
        if (code.Constant(value) is string known) return known;
        if (depth > Deepest) return null;
        return value switch
        {
            ConditionalExpressionSyntax choice => Holds(choice.Condition, stages) is { } yes ? Decide(yes ? choice.WhenTrue : choice.WhenFalse, stages, depth + 1) : null,
            SwitchExpressionSyntax choice when Stage(choice.GoverningExpression, stages) is { } at => choice.Arms.FirstOrDefault(arm => arm.WhenClause == null && Matches(arm.Pattern, at) != false) is { } arm && Matches(arm.Pattern, at) == true ? Decide(arm.Expression, stages, depth + 1) : null,
            _ => code.Symbol(value) is IPropertySymbol { SetMethod: null, GetMethod: { } getter } && code.IsOwn(getter) && !CodeModel.IsVirtual(getter) && Given(getter) is { } given ? Decide(given, stages, depth + 1) : null
        };
    }

    private long? Stage(ExpressionSyntax e, IReadOnlyDictionary<ISymbol, long> stages) =>
        code.Constant(CodeModel.Strip(e)) is { } fixedValue and not string and not bool ? Convert.ToInt64(fixedValue) : code.Symbol(CodeModel.Strip(e))?.OriginalDefinition is { } symbol && stages.TryGetValue(symbol, out long at) ? at : null;

    private bool? Matches(PatternSyntax pattern, long at) => pattern switch
    {
        DiscardPatternSyntax => true,
        ConstantPatternSyntax c when code.Constant(c.Expression) is { } value and not string and not bool => Convert.ToInt64(value) == at,
        RelationalPatternSyntax r when code.Constant(r.Expression) is { } value and not string and not bool => Compare(r.OperatorToken.Text, at, Convert.ToInt64(value)),
        ParenthesizedPatternSyntax p => Matches(p.Pattern, at),
        UnaryPatternSyntax n => !Matches(n.Pattern, at),
        BinaryPatternSyntax b => b.OperatorToken.IsKind(SyntaxKind.OrKeyword) ? Either(Matches(b.Left, at), Matches(b.Right, at)) : Both(Matches(b.Left, at), Matches(b.Right, at)),
        _ => null
    };

    private bool? Holds(ExpressionSyntax condition, IReadOnlyDictionary<ISymbol, long> stages)
    {
        condition = CodeModel.Strip(condition);
        return condition switch
        {
            PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not => !Holds(not.Operand, stages),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both => Both(Holds(both.Left, stages), Holds(both.Right, stages)),
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalOrExpression } either => Either(Holds(either.Left, stages), Holds(either.Right, stages)),
            BinaryExpressionSyntax compared when Stage(compared.Left, stages) is { } left && Stage(compared.Right, stages) is { } right => Compare(compared.OperatorToken.Text, left, right),
            IsPatternExpressionSyntax matched when Stage(matched.Expression, stages) is { } at => Matches(matched.Pattern, at),
            _ => code.Constant(condition) as bool?
        };
    }

    private static bool? Both(bool? a, bool? b) => a == false || b == false ? false : a == true && b == true ? true : null;
    private static bool? Either(bool? a, bool? b) => a == true || b == true ? true : a == false && b == false ? false : null;

    private static bool? Compare(string how, long a, long b) => how switch { "==" => a == b, "!=" => a != b, "<" => a < b, "<=" => a <= b, ">" => a > b, ">=" => a >= b, _ => null };
}
