using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace GameEngine.Analyzers;

/// <summary>
/// Turns <c>input.ActionMapper.MapActionToComponent(action, entity, (_, active) => { if (active) Jump(); }, oneShot: true)</c>
/// into <c>input.OnPressed(action, () => Jump())</c>. Offered only when the keys are certainly mapped first, because OnPressed throws otherwise.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp), Shared]
public sealed class OnPressedFix : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => [Rules.UseOnPressed.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root?.FindNode(context.Span, getInnermostNodeForTie: true) is not ParenthesizedLambdaExpressionSyntax callback
            || callback.FirstAncestorOrSelf<InvocationExpressionSyntax>() is not
                {
                    Expression: MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ActionMapper" } mapper }
                } call
            || ActionOf(call) is not { } action
            || !context.Diagnostics[0].Properties.ContainsKey(Rules.KeysMappedKey)
            || callback.Block is not { Statements.Count: 1 } body || body.Statements[0] is not IfStatementSyntax filter) return;

        context.RegisterCodeFix(CodeAction.Create("Use OnPressed", _ =>
        {
            var target = SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
                mapper.Expression, SyntaxFactory.IdentifierName("OnPressed"));
            var replacement = SyntaxFactory.InvocationExpression(target, SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(
                [SyntaxFactory.Argument(action.WithoutTrivia()), SyntaxFactory.Argument(Handler(filter))])))
                .NormalizeWhitespace(eol: "\n").WithTriviaFrom(call).WithAdditionalAnnotations(Formatter.Annotation);
            return Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(call, replacement)));
        }, nameof(OnPressedFix)), context.Diagnostics);
    }

    private static ExpressionSyntax? ActionOf(InvocationExpressionSyntax call) => call.ArgumentList.Arguments
        .Select((argument, index) => (argument, index))
        .FirstOrDefault(candidate => candidate.argument.NameColon is { } named
            ? named.Name.Identifier.Text == "actionName" : candidate.index == 0).argument?.Expression;

    private static ParenthesizedLambdaExpressionSyntax Handler(IfStatementSyntax filter)
    {
        var lambda = SyntaxFactory.ParenthesizedLambdaExpression();
        if (Rest(filter.Condition) is { } rest)
            return lambda.WithBlock(SyntaxFactory.Block(filter.WithCondition(rest)));

        return filter.Statement switch
        {
            ExpressionStatementSyntax single => lambda.WithExpressionBody(single.Expression),
            BlockSyntax { Statements.Count: 1 } block when block.Statements[0] is ExpressionStatementSyntax only =>
                lambda.WithExpressionBody(only.Expression),
            BlockSyntax block => lambda.WithBlock(block),
            var statement => lambda.WithBlock(SyntaxFactory.Block(statement))
        };
    }

    // The condition without its first test, which is the one that asks whether the key went down.
    private static ExpressionSyntax? Rest(ExpressionSyntax condition)
    {
        if (condition is ParenthesizedExpressionSyntax parenthesized) return Rest(parenthesized.Expression);
        if (condition is not BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both) return null;
        return Rest(both.Left) is { } left ? both.WithLeft(left) : both.Right;
    }
}
