using System.Reflection;
using System.Runtime.Loader;
using GameEngine.Core;
using GameEngine.Editor.Graph.Extraction;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Runtime;

// Runs a scene from a copy of its code that counts every step the graph shows. The counters go
// into the compilation only: nothing on disk changes and the engine needs no hook.
public sealed class LogicTrace : IDisposable
{
    private readonly GameLoadContext context;
    private readonly int[] counts;
    private readonly Type sceneType;

    private LogicTrace(GameLoadContext context, int[] counts, Type sceneType)
    {
        this.context = context;
        this.counts = counts;
        this.sceneType = sceneType;
    }

    // Written by the engine thread and read by the view. A stale read only delays a highlight.
    public ReadOnlySpan<int> Counts => counts;

    public Scene CreateScene() => (Scene)Activator.CreateInstance(sceneType)!;

    public void Dispose() => context.Unload();

    public static LogicTrace Compile(Compilation compilation, ExtractedScene scene)
    {
        const string probe = "GameEngineLogicProbe";
        var options = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        var traced = compilation.WithOptions(((CSharpCompilationOptions)compilation.Options)
            .WithGeneralDiagnosticOption(ReportDiagnostic.Default).WithSpecificDiagnosticOptions([]).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
        foreach (var group in scene.Sites.GroupBy(s => s.Key.SyntaxTree))
        {
            var root = new ProbeWriter(probe, group.ToDictionary(p => p.Key, p => p.Value), compilation.GetSemanticModel(group.Key)).Visit(group.Key.GetRoot());
            traced = traced.ReplaceSyntaxTree(group.Key, CSharpSyntaxTree.Create((CSharpSyntaxNode)root, options, group.Key.FilePath, System.Text.Encoding.UTF8));
        }
        traced = traced.AddSyntaxTrees(CSharpSyntaxTree.ParseText($$"""
            public static class {{probe}}
            {
                public static readonly int[] Counts = new int[{{Math.Max(1, scene.Sites.Count)}}];
                public static void Hit(int site) => Counts[site]++;
                public static T Hit<T>(int site, T value) { Counts[site]++; return value; }
            }
            """, options));

        using var image = new MemoryStream();
        var emitted = traced.Emit(image);
        if (!emitted.Success)
            throw new InvalidOperationException("The scene could not be compiled for tracing: "
                + string.Join("; ", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5)));
        image.Position = 0;
        var context = new GameLoadContext(compilation);
        var assembly = context.LoadFromStream(image);
        var counts = (int[])assembly.GetType(probe)!.GetField("Counts")!.GetValue(null)!;
        return new LogicTrace(context, counts, assembly.GetType(scene.Logic.FullName) ?? throw new InvalidOperationException($"{scene.Logic.FullName} is missing from the traced build."));
    }

    // The game shares this process's engine and UI assemblies; anything else it needs is loaded
    // from where the compilation found it.
    private sealed class GameLoadContext(Compilation compilation) : AssemblyLoadContext("logic trace", isCollectible: true)
    {
        private readonly Dictionary<string, string> paths = compilation.References.OfType<PortableExecutableReference>()
            .Where(r => r.FilePath != null).GroupBy(r => Path.GetFileNameWithoutExtension(r.FilePath!)).ToDictionary(g => g.Key, g => g.First().FilePath!, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Compilation> projects = compilation.References.OfType<CompilationReference>()
            .ToDictionary(r => r.Compilation.AssemblyName ?? "", r => r.Compilation, StringComparer.OrdinalIgnoreCase);

        protected override Assembly? Load(AssemblyName name)
        {
            try { return Default.LoadFromAssemblyName(name); }
            catch (FileNotFoundException) { }
            if (name.Name == null) return null;
            if (projects.TryGetValue(name.Name, out var project))
            {
                using var image = new MemoryStream();
                if (project.Emit(image).Success) { image.Position = 0; return LoadFromStream(image); }
            }
            return paths.TryGetValue(name.Name, out var path) && !path.Contains($"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                ? LoadFromAssemblyPath(path) : null;
        }
    }

    private sealed class ProbeWriter(string probe, Dictionary<SyntaxNode, int> sites, SemanticModel model) : CSharpSyntaxRewriter
    {
        private StatementSyntax Hit(int site) => SyntaxFactory.ParseStatement($"{probe}.Hit({site});");

        private IEnumerable<StatementSyntax> Probed(IEnumerable<StatementSyntax> statements)
        {
            foreach (var statement in statements)
            {
                if (sites.TryGetValue(statement, out int site) && statement is not BlockSyntax) yield return Hit(site);
                yield return (StatementSyntax)Visit(statement)!;
            }
        }

        private int? Own(SyntaxNode node) => sites.TryGetValue(node, out int site) ? site : null;

        public override SyntaxNode VisitBlock(BlockSyntax node)
        {
            var statements = Probed(node.Statements).ToList();
            if (Own(node) is { } site) statements.Insert(0, Hit(site));
            return node.WithStatements(SyntaxFactory.List(statements));
        }

        public override SyntaxNode VisitSwitchSection(SwitchSectionSyntax node)
        {
            var statements = Probed(node.Statements).ToList();
            if (Own(node) is { } site) statements.Insert(0, Hit(site));
            return node.WithStatements(SyntaxFactory.List(statements));
        }

        private StatementSyntax Embedded(StatementSyntax statement)
        {
            var visited = (StatementSyntax)Visit(statement)!;
            return statement is BlockSyntax || Own(statement) is not { } site ? visited : SyntaxFactory.Block(Hit(site), visited);
        }

        public override SyntaxNode VisitIfStatement(IfStatementSyntax node) => node.WithCondition((ExpressionSyntax)Visit(node.Condition)!)
            .WithStatement(Embedded(node.Statement)).WithElse(node.Else?.WithStatement(Embedded(node.Else.Statement)));
        public override SyntaxNode VisitForStatement(ForStatementSyntax node) => ((ForStatementSyntax)base.VisitForStatement(node)!).WithStatement(Embedded(node.Statement));
        public override SyntaxNode VisitForEachStatement(ForEachStatementSyntax node) => ((ForEachStatementSyntax)base.VisitForEachStatement(node)!).WithStatement(Embedded(node.Statement));
        public override SyntaxNode VisitForEachVariableStatement(ForEachVariableStatementSyntax node) => ((ForEachVariableStatementSyntax)base.VisitForEachVariableStatement(node)!).WithStatement(Embedded(node.Statement));
        public override SyntaxNode VisitWhileStatement(WhileStatementSyntax node) => ((WhileStatementSyntax)base.VisitWhileStatement(node)!).WithStatement(Embedded(node.Statement));

        public override SyntaxNode VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            var visited = (ExpressionSyntax)base.VisitInvocationExpression(node)!;
            bool whole = node.Parent is ExpressionStatementSyntax or ArrowExpressionClauseSyntax or LambdaExpressionSyntax or ConditionalAccessExpressionSyntax;
            return whole || Own(node) is not { } site || model.GetTypeInfo(node).Type is null or { SpecialType: SpecialType.System_Void } ? visited : Count(site, visited);
        }

        private ExpressionSyntax Count(int site, ExpressionSyntax value) => SyntaxFactory.InvocationExpression(
            SyntaxFactory.ParseExpression($"{probe}.Hit"), SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(
                [SyntaxFactory.Argument(SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(site))), SyntaxFactory.Argument(value.WithoutTrivia())])));

        private bool IsVoid(ExpressionSyntax e) => model.GetTypeInfo(e).Type is { SpecialType: SpecialType.System_Void }
            || model.GetSymbolInfo(e).Symbol is IMethodSymbol { ReturnsVoid: true };

        public override SyntaxNode VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node) => Lambda(node, (LambdaExpressionSyntax)base.VisitParenthesizedLambdaExpression(node)!);
        public override SyntaxNode VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node) => Lambda(node, (LambdaExpressionSyntax)base.VisitSimpleLambdaExpression(node)!);

        private LambdaExpressionSyntax Lambda(LambdaExpressionSyntax node, LambdaExpressionSyntax visited)
        {
            if (node.ExpressionBody is not { } body || Own(body) is not { } site || visited.ExpressionBody is not { } inner) return visited;
            bool returnsVoid = model.GetTypeInfo(node).ConvertedType is INamedTypeSymbol { DelegateInvokeMethod.ReturnsVoid: true };
            return returnsVoid ? visited.WithBody(SyntaxFactory.Block(Hit(site), SyntaxFactory.ExpressionStatement(inner.WithoutTrivia()))) : visited.WithBody(Count(site, inner));
        }

        public override SyntaxNode VisitMethodDeclaration(MethodDeclarationSyntax node)
        {
            var visited = (MethodDeclarationSyntax)base.VisitMethodDeclaration(node)!;
            if (node.ExpressionBody is not { } arrow || Own(arrow.Expression) is not { } site) return visited;
            var inner = visited.ExpressionBody!.Expression;
            return IsVoid(arrow.Expression) || node.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword }
                ? visited.WithExpressionBody(null).WithSemicolonToken(default).WithBody(SyntaxFactory.Block(Hit(site), SyntaxFactory.ExpressionStatement(inner.WithoutTrivia())))
                : visited.WithExpressionBody(visited.ExpressionBody!.WithExpression(Count(site, inner)));
        }
    }
}
