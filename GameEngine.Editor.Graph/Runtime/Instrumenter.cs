using GameEngine.Editor.Graph.Extraction;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Runtime;

// Adds the counters. It may do two things only: put a counting statement between the game's own
// statements, and pass a finished value through a method that counts and hands the same value
// back. It never replaces, wraps or makes a delegate or an object, so the game cannot tell. A
// place it cannot count that way ends up in `Unmeasured` and never as a silent zero.
internal sealed class Instrumenter : CSharpSyntaxRewriter
{
    public const string Probe = Worker.SharedLayout.Probe;

    private readonly Dictionary<SiteKey, int> sites;
    private readonly SemanticModel model;

    public Instrumenter(Dictionary<SiteKey, int> sites, SemanticModel model)
    {
        this.sites = sites;
        this.model = model;
        Unmeasured = sites.Values.ToHashSet();
    }

    // Starts as every site and loses each one as its counter is placed.
    public HashSet<int> Unmeasured { get; }

    public static string Source(int sites) => $$"""
        public static class {{Probe}}
        {
            public static readonly int[] Counts = new int[{{sites}}];
            public static void Hit(int site) => Counts[site]++;
            public static T Hit<T>(int site, T value) { Counts[site]++; return value; }
            public static T There<T>(int site, T value) { if (value is not null) Counts[site]++; return value; }
        }
        """;

    // Checks the rule above on the finished text: every word of the game is still there in the
    // same order, and nothing was added but counters and the braces they need. Returns the first
    // place where that is not so.
    public static string? Difference(SyntaxNode original, SyntaxNode counted)
    {
        using var words = original.DescendantTokens().GetEnumerator();
        bool more = words.MoveNext();
        string last = "", beforeLast = "";
        foreach (var token in counted.DescendantTokens())
        {
            string text = token.Text;
            // An arrow gives way to braces when a counter has to go in front of its value.
            while (more && words.Current.Text == "=>" && text != "=>") more = words.MoveNext();
            if (more && words.Current.Text == text) more = words.MoveNext();
            else if (!(text is "{" or "}" or "(" or ")" or "," or ";" or "." or "return" or "get" or "Hit" or "There" or "" || text == Probe
                || token.IsKind(SyntaxKind.NumericLiteralToken) && last == "(" && beforeLast is "Hit" or "There")) return text;
            (beforeLast, last) = (last, text);
        }
        while (more && words.Current.Text is "=>" or "") more = words.MoveNext();
        return more ? words.Current.Text : null;
    }

    private int? Take(SyntaxNode node, Place place)
    {
        if (!sites.TryGetValue(new SiteKey(node, place), out int site)) return null;
        Unmeasured.Remove(site);
        return site;
    }

    private static StatementSyntax Hit(int site) => SyntaxFactory.ParseStatement($"{Probe}.Hit({site});");

    private static ExpressionSyntax Call(string method, int site, ExpressionSyntax value) => SyntaxFactory.InvocationExpression(
        SyntaxFactory.ParseExpression($"{Probe}.{method}"), SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(
            [SyntaxFactory.Argument(SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(site))), SyntaxFactory.Argument(value.WithoutTrivia())])));

    // The statement with whatever has to be counted before it, inside its body, and after it.
    private List<StatementSyntax> Counted(StatementSyntax statement)
    {
        var result = new List<StatementSyntax>();
        if (statement is not LocalFunctionStatementSyntax && Take(statement, Place.Before) is { } before) result.Add(Hit(before));
        if (statement is not BlockSyntax && Take(statement, Place.Body) is { } body) result.Add(Hit(body));
        result.Add((StatementSyntax)Visit(statement)!);
        if (Take(statement, Place.After) is { } after) result.Add(Hit(after));
        return result;
    }

    private SyntaxList<StatementSyntax> List(IEnumerable<StatementSyntax> statements) => SyntaxFactory.List(statements.SelectMany(Counted));

    public override SyntaxNode? VisitBlock(BlockSyntax node)
    {
        var statements = List(node.Statements);
        if (Take(node, Place.Body) is { } site) statements = statements.Insert(0, Hit(site));
        return node.WithStatements(statements);
    }

    public override SyntaxNode? VisitSwitchSection(SwitchSectionSyntax node)
    {
        var statements = List(node.Statements);
        if (Take(node, Place.Body) is { } site) statements = statements.Insert(0, Hit(site));
        return ((SwitchSectionSyntax)base.VisitSwitchSection(node)!).WithStatements(statements);
    }

    // Any statement standing alone where a block could be: after if, else, do, for, using and so on.
    public override SyntaxNode? Visit(SyntaxNode? node)
    {
        if (node is StatementSyntax statement and not BlockSyntax && node.Parent is StatementSyntax and not BlockSyntax or ElseClauseSyntax && !visiting.Contains(node))
        {
            visiting.Add(node);
            // A name declared after a label belongs to the block around it, so it cannot get braces of its own.
            if (node.Parent is LabeledStatementSyntax && statement is LocalDeclarationStatementSyntax or LocalFunctionStatementSyntax) return base.Visit(node);
            var counted = Counted(statement);
            return counted.Count == 1 ? counted[0] : SyntaxFactory.Block(counted);
        }
        return base.Visit(node);
    }

    private readonly HashSet<SyntaxNode> visiting = [];

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitInvocationExpression(node)!);

    public override SyntaxNode? VisitAssignmentExpression(AssignmentExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitAssignmentExpression(node)!);
    public override SyntaxNode? VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitPostfixUnaryExpression(node)!);
    public override SyntaxNode? VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitPrefixUnaryExpression(node)!);
    public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitObjectCreationExpression(node)!);
    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) => Value(node, (ExpressionSyntax)base.VisitIdentifierName(node)!);
    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitMemberAccessExpression(node)!);
    public override SyntaxNode? VisitElementAccessExpression(ElementAccessExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitElementAccessExpression(node)!);
    public override SyntaxNode? VisitBinaryExpression(BinaryExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitBinaryExpression(node)!);
    public override SyntaxNode? VisitCastExpression(CastExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitCastExpression(node)!);

    // Whether passing this value on can change what it is: something written to, something that
    // is changed in place, a constant the compiler treats specially, or text still being made.
    private bool IsMoreThanAValue(ExpressionSyntax node, ITypeSymbol type)
    {
        if (type.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic or TypeKind.TypeParameter || type.SpecialType == SpecialType.System_Void || type.IsRefLikeType) return true;
        if (model.GetConstantValue(node).HasValue || node is BinaryExpressionSyntax && type.SpecialType == SpecialType.System_String) return true;
        if (node.Parent is InitializerExpressionSyntax && node is AssignmentExpressionSyntax) return true;
        SyntaxNode at = node;
        while (at.Parent is ParenthesizedExpressionSyntax) at = at.Parent;
        if (at.Parent is ArgumentSyntax { RefKindKeyword.RawKind: not 0 } or RefExpressionSyntax or NameColonSyntax or NameEqualsSyntax or ExpressionColonSyntax) return true;
        if (node is not (IdentifierNameSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax)) return false;
        return at.Parent switch
        {
            AssignmentExpressionSyntax a => a.Left == at,
            PrefixUnaryExpressionSyntax p => p.OperatorToken.Text is "++" or "--" or "&",
            PostfixUnaryExpressionSyntax p => p.OperatorToken.Text is "++" or "--",
            MemberAccessExpressionSyntax m => m.Name == at || type.IsValueType,
            ElementAccessExpressionSyntax or InvocationExpressionSyntax or ConditionalAccessExpressionSyntax => true,
            ArgumentSyntax { Parent: TupleExpressionSyntax { Parent: AssignmentExpressionSyntax t } into } => t.Left == into,
            _ => model.GetSymbolInfo(node).Symbol is not (IPropertySymbol { RefKind: RefKind.None } or IFieldSymbol or ILocalSymbol or IParameterSymbol)
        };
    }

    private ExpressionSyntax Value(ExpressionSyntax node, ExpressionSyntax visited)
    {
        if (!sites.TryGetValue(new SiteKey(node, Place.Value), out int site)) return visited;
        var type = model.GetTypeInfo(node).Type;
        // A call reached through `?.` is counted at the thing before it, which is what decides it.
        if (node.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault(a => a.WhenNotNull.Span.Contains(node.Span)) is not null) return visited;
        if (type == null || IsMoreThanAValue(node, type)) return visited;
        if (model.GetSymbolInfo(node).Symbol is IMethodSymbol { RefKind: not RefKind.None } || node.Parent is RefExpressionSyntax) return visited;
        if (IsInExpressionTree(node)) return visited;
        Unmeasured.Remove(site);
        return Call("Hit", site, visited);
    }

    public override SyntaxNode? VisitConditionalAccessExpression(ConditionalAccessExpressionSyntax node)
    {
        var visited = (ConditionalAccessExpressionSyntax)base.VisitConditionalAccessExpression(node)!;
        // Only calls that run whenever the receiver is there: not ones behind a second `?.` or an argument's own test.
        var certain = Certain(node.WhenNotNull).Select(n => sites.TryGetValue(new SiteKey(n, Place.Value), out int site) ? site : -1).Where(s => s >= 0).ToList();
        if (certain.Count == 0 || node.Expression is MemberBindingExpressionSyntax || model.GetTypeInfo(node.Expression).Type is not { IsRefLikeType: false, TypeKind: not (TypeKind.TypeParameter or TypeKind.Dynamic) } || StartsWithBinding(node.Expression) || IsInExpressionTree(node)) return visited;
        foreach (int site in certain)
        {
            Unmeasured.Remove(site);
            visited = visited.WithExpression(Call("There", site, visited.Expression));
        }
        return visited;
    }

    private static bool StartsWithBinding(ExpressionSyntax e) => e.DescendantNodesAndSelf().Any(n => n is MemberBindingExpressionSyntax or ElementBindingExpressionSyntax);

    private static IEnumerable<ExpressionSyntax> Certain(ExpressionSyntax e)
    {
        if (e is ConditionalAccessExpressionSyntax) yield break;
        yield return e;
        var next = e switch { InvocationExpressionSyntax i => i.Expression, MemberAccessExpressionSyntax m => m.Expression, ElementAccessExpressionSyntax a => a.Expression, AssignmentExpressionSyntax a => null, _ => null };
        if (next != null) foreach (var inner in Certain(next)) yield return inner;
    }

    private bool IsInExpressionTree(SyntaxNode node) => node.Ancestors().OfType<LambdaExpressionSyntax>().Any(l => model.GetTypeInfo(l).ConvertedType is { Name: "Expression" });

    // Arrow bodies: a count needs a statement, so the arrow becomes a block.
    private BlockSyntax? Opened(ExpressionSyntax body, ExpressionSyntax visited, bool returnsValue)
    {
        var hits = new List<StatementSyntax>();
        if (Take(body, Place.Body) is { } site) hits.Add(Hit(site));
        if (Outer(body) is { } owner && Take(owner, Place.Body) is { } entered) hits.Insert(0, Hit(entered));
        if (hits.Count == 0) return null;
        visited = visited.WithoutTrivia();
        hits.Add(visited is ThrowExpressionSyntax fail ? SyntaxFactory.ThrowStatement(fail.Expression) : returnsValue ? SyntaxFactory.ReturnStatement(visited.WithLeadingTrivia(SyntaxFactory.Space)) : SyntaxFactory.ExpressionStatement(visited));
        return SyntaxFactory.Block(hits);

        static SyntaxNode? Outer(ExpressionSyntax body) => body.Parent as AnonymousFunctionExpressionSyntax;
    }

    private bool ReturnsValue(IMethodSymbol? method) => method != null && !method.ReturnsVoid && !(method.IsAsync && method.ReturnType is INamedTypeSymbol { TypeArguments.Length: 0 });

    private static bool Refs(IMethodSymbol? method) => method is { ReturnsByRef: true } or { ReturnsByRefReadonly: true };

    public override SyntaxNode? VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node) => Lambda(node, (LambdaExpressionSyntax)base.VisitParenthesizedLambdaExpression(node)!);
    public override SyntaxNode? VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node) => Lambda(node, (LambdaExpressionSyntax)base.VisitSimpleLambdaExpression(node)!);

    private LambdaExpressionSyntax Lambda(LambdaExpressionSyntax node, LambdaExpressionSyntax visited)
    {
        if (model.GetTypeInfo(node).ConvertedType is { Name: "Expression" }) return visited;
        if (node.Body is BlockSyntax && Take(node, Place.Body) is { } entered) return visited.WithBody(((BlockSyntax)visited.Body).WithStatements(((BlockSyntax)visited.Body).Statements.Insert(0, Hit(entered))));
        if (node.ExpressionBody is not { } body || visited.ExpressionBody is not { } inner) return visited;
        var symbol = model.GetSymbolInfo(node).Symbol as IMethodSymbol;
        return !Refs(symbol) && Opened(body, inner, ReturnsValue(symbol)) is { } block ? visited.WithBody(block) : visited;
    }

    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        var visited = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
        return Arrow(node, node.ExpressionBody, visited.ExpressionBody) is { } block ? visited.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block) : visited;
    }

    public override SyntaxNode? VisitLocalFunctionStatement(LocalFunctionStatementSyntax node)
    {
        var visited = (LocalFunctionStatementSyntax)base.VisitLocalFunctionStatement(node)!;
        return Arrow(node, node.ExpressionBody, visited.ExpressionBody) is { } block ? visited.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block) : visited;
    }

    public override SyntaxNode? VisitConstructorDeclaration(ConstructorDeclarationSyntax node)
    {
        var visited = (ConstructorDeclarationSyntax)base.VisitConstructorDeclaration(node)!;
        return Arrow(node, node.ExpressionBody, visited.ExpressionBody) is { } block ? visited.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block) : visited;
    }

    public override SyntaxNode? VisitAccessorDeclaration(AccessorDeclarationSyntax node)
    {
        var visited = (AccessorDeclarationSyntax)base.VisitAccessorDeclaration(node)!;
        return Arrow(node, node.ExpressionBody, visited.ExpressionBody) is { } block ? visited.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block) : visited;
    }

    public override SyntaxNode? VisitPropertyDeclaration(PropertyDeclarationSyntax node)
    {
        var visited = (PropertyDeclarationSyntax)base.VisitPropertyDeclaration(node)!;
        if (node.ExpressionBody is not { } arrow || node.Type is RefTypeSyntax || Opened(arrow.Expression, visited.ExpressionBody!.Expression, true) is not { } block) return visited;
        return visited.WithExpressionBody(null).WithSemicolonToken(default).WithAccessorList(SyntaxFactory.AccessorList(SyntaxFactory.SingletonList(SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration, block))));
    }

    private BlockSyntax? Arrow(SyntaxNode node, ArrowExpressionClauseSyntax? arrow, ArrowExpressionClauseSyntax? visited)
    {
        if (arrow == null || visited == null) return null;
        var method = model.GetDeclaredSymbol(node) as IMethodSymbol;
        return Refs(method) ? null : Opened(arrow.Expression, visited.Expression, ReturnsValue(method));
    }
}
