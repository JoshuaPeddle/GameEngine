using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Analyzers;

/// <summary>Replaces a misspelled asset or tag with the name it is a near miss for.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp), Shared]
public sealed class SuggestedNameFix : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => [Rules.UnknownAsset.Id, Rules.MisspelledTag.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var diagnostic = context.Diagnostics[0];
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (!diagnostic.Properties.TryGetValue(Rules.SuggestionKey, out string? suggestion) || suggestion == null
            || root?.FindNode(context.Span, getInnermostNodeForTie: true) is not LiteralExpressionSyntax literal) return;

        context.RegisterCodeFix(CodeAction.Create($"Change to '{suggestion}'", _ =>
        {
            var replacement = SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(suggestion))
                .WithTriviaFrom(literal);
            return Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceNode(literal, replacement)));
        }, nameof(SuggestedNameFix)), diagnostic);
    }
}
