using GameEngine.Editor.Graph.Extraction;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Runtime;

// Adds the counters and redirects file paths. Works on whole categories of syntax, so a place it
// does not reach ends up in `Unmeasured` and never as a silent zero.
internal sealed class Instrumenter : CSharpSyntaxRewriter
{
    public const string Probe = "GameEngineLogicProbe";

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

    public static string Source(int sites, string contentFolder) => $$"""
        public static class {{Probe}}
        {
            public static readonly int[] Counts = new int[{{sites}}];
            public static string Store = "";
            public static object? Current;
            private static readonly string Content = System.IO.Path.GetFullPath({{SymbolDisplay.FormatLiteral(contentFolder, true)}});
            public static void Hit(int site) => Counts[site]++;
            public static T Hit<T>(int site, T value) { Counts[site]++; return value; }
            public static T There<T>(int site, T value) { if (value is not null) Counts[site]++; return value; }
            public static string Path(string path)
            {
                if (string.IsNullOrEmpty(path)) return path;
                string full = System.IO.Path.GetFullPath(path, Content);
                if (full == Store || full.StartsWith(Store + System.IO.Path.DirectorySeparatorChar, System.StringComparison.Ordinal)) return full;
                string root = System.IO.Path.GetPathRoot(full) ?? "";
                string kept = System.IO.Path.Combine(Store, "files", full.Substring(root.Length));
                // The game may read what ships with it; its own copy is what it then changes.
                if (full.StartsWith(Content + System.IO.Path.DirectorySeparatorChar, System.StringComparison.Ordinal) && System.IO.File.Exists(full) && !System.IO.File.Exists(kept))
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(kept)!);
                    System.IO.File.Copy(full, kept);
                }
                string? folder = System.IO.Path.GetDirectoryName(full);
                if (folder != null && System.IO.Directory.Exists(folder)) System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(kept)!);
                return kept;
            }
        }
        """;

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
            var counted = Counted(statement);
            return counted.Count == 1 ? counted[0] : SyntaxFactory.Block(counted);
        }
        return base.Visit(node);
    }

    private readonly HashSet<SyntaxNode> visiting = [];

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        var visited = Redirect(node, (InvocationExpressionSyntax)base.VisitInvocationExpression(node)!);
        return Value(node, visited);
    }

    public override SyntaxNode? VisitAssignmentExpression(AssignmentExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitAssignmentExpression(node)!);
    public override SyntaxNode? VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitPostfixUnaryExpression(node)!);
    public override SyntaxNode? VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node) => Value(node, (ExpressionSyntax)base.VisitPrefixUnaryExpression(node)!);
    public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node) => Value(node, Redirect(node, (BaseObjectCreationExpressionSyntax)base.VisitObjectCreationExpression(node)!));
    public override SyntaxNode? VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax node) => Redirect(node, (BaseObjectCreationExpressionSyntax)base.VisitImplicitObjectCreationExpression(node)!);
    public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) => Named(node, (ExpressionSyntax)base.VisitIdentifierName(node)!);
    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node) => Named(node, (ExpressionSyntax)base.VisitMemberAccessExpression(node)!);

    private ExpressionSyntax Named(ExpressionSyntax node, ExpressionSyntax visited)
    {
        if (sites.ContainsKey(new SiteKey(node, Place.Callback))) return Callback(node, visited);
        return Value(node, visited);
    }

    private ExpressionSyntax Value(ExpressionSyntax node, ExpressionSyntax visited)
    {
        if (!sites.TryGetValue(new SiteKey(node, Place.Value), out int site)) return visited;
        bool statement = node.Parent is ExpressionStatementSyntax or ArrowExpressionClauseSyntax or AnonymousFunctionExpressionSyntax or ForStatementSyntax;
        var type = model.GetTypeInfo(node).Type;
        // A call reached through `?.` is counted at the thing before it, which is what decides it.
        if (node.Ancestors().OfType<ConditionalAccessExpressionSyntax>().FirstOrDefault(a => a.WhenNotNull.Span.Contains(node.Span)) is not null) return visited;
        if (type == null || type.SpecialType == SpecialType.System_Void || type.IsRefLikeType || type.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer || statement && type.SpecialType == SpecialType.System_Void) return visited;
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
        if (certain.Count == 0 || node.Expression is MemberBindingExpressionSyntax || model.GetTypeInfo(node.Expression).Type is not { IsRefLikeType: false } || StartsWithBinding(node.Expression) || IsInExpressionTree(node)) return visited;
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

    // `Bind(..., World.Eat)` becomes a lambda that counts and then calls, when the thing the
    // method belongs to cannot change in between.
    private ExpressionSyntax Callback(ExpressionSyntax node, ExpressionSyntax visited)
    {
        if (model.GetTypeInfo(node).ConvertedType is not INamedTypeSymbol { DelegateInvokeMethod: { } invoke } || invoke.Parameters.Any(p => p.RefKind != RefKind.None)) return visited;
        bool steady = node is IdentifierNameSyntax || node is MemberAccessExpressionSyntax { Expression: var owner } && (owner is ThisExpressionSyntax or BaseExpressionSyntax || model.GetSymbolInfo(owner).Symbol is INamedTypeSymbol or IFieldSymbol { IsReadOnly: true } or IPropertySymbol { SetMethod: null });
        if (!steady) return visited;
        int site = Take(node, Place.Callback)!.Value;
        string parameters = string.Join(", ", invoke.Parameters.Select((_, i) => $"__p{i}"));
        string call = $"{visited.WithoutTrivia()}({parameters})";
        return SyntaxFactory.ParseExpression($"({parameters}) => {{ {Probe}.Hit({site}); {(invoke.ReturnsVoid ? "" : "return ")}{call}; }}");
    }

    private T Redirect<T>(ExpressionSyntax node, T visited) where T : ExpressionSyntax
    {
        if (model.GetSymbolInfo(node).Symbol is not IMethodSymbol method || !Sandbox.IsFileType(method.ContainingType)) return visited;
        var list = visited switch { InvocationExpressionSyntax i => i.ArgumentList, BaseObjectCreationExpressionSyntax c => c.ArgumentList, _ => null };
        if (list == null) return visited;
        var arguments = list.Arguments.Select((argument, i) =>
        {
            var parameter = argument.NameColon is { } name ? method.Parameters.FirstOrDefault(p => p.Name == name.Name.Identifier.Text) : i < method.Parameters.Length ? method.Parameters[i] : null;
            return parameter != null && Sandbox.TakesPath(method, parameter) ? argument.WithExpression(SyntaxFactory.ParseExpression($"{Probe}.Path({argument.Expression.WithoutTrivia()})")) : argument;
        });
        return visited.ReplaceNode(list, list.WithArguments(SyntaxFactory.SeparatedList(arguments, list.Arguments.GetSeparators())));
    }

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
        if (node.Identifier.Text == "Initialize" && node.Body != null && model.GetDeclaredSymbol(node) is { IsOverride: true } start && CodeModel.Is(start.ContainingType, "Scene"))
            visited = visited.WithBody(visited.Body!.WithStatements(visited.Body.Statements.Insert(0, SyntaxFactory.ParseStatement($"{Probe}.Current = this;"))));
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
