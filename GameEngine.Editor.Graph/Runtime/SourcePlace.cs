using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Runtime;

// Where a step's code is now, when its file has been edited since the graph was read. The same
// words can stand in several methods, so a line counts only inside the member it came from, and
// only when there is no second one it could be. Being sent to the wrong method is worse than
// being told that the line cannot be found.
public static class SourcePlace
{
    public sealed record Answer(int? Line, string? Problem);

    public static Answer Find(SourceSpan span, string before, string now, CancellationToken cancel = default)
    {
        if (before == now) return new Answer(span.StartLine, null);
        var old = CSharpSyntaxTree.ParseText(before, cancellationToken: cancel).GetRoot(cancel);
        var current = CSharpSyntaxTree.ParseText(now, cancellationToken: cancel).GetRoot(cancel);
        var wanted = new Microsoft.CodeAnalysis.Text.TextSpan(Math.Min(span.Start, before.Length), Math.Min(span.Code.Length, Math.Max(0, before.Length - span.Start)));
        if (Member(old.FindNode(wanted, getInnermostNodeForTie: true)) is not { } home) return new Answer(null, "The code has changed too much to find that step. The graph will catch up once it compiles.");

        string name = Name(home), path = Path(home);
        var candidates = current.DescendantNodes().OfType<MemberDeclarationSyntax>().Where(m => m is not BaseNamespaceDeclarationSyntax && Path(m) == path).ToList();
        if (candidates.Count == 0) return new Answer(null, $"{name} is not in the code any more.");
        if (candidates.Count > 1) return new Answer(null, $"There is more than one {name} in the code right now, so it is not clear which was meant.");
        var there = candidates[0];

        // The member as a whole has only moved.
        if (there.ToString() == home.ToString()) return At(there.SpanStart + (wanted.Start - home.SpanStart));

        string said = Words(before.Substring(wanted.Start, wanted.Length));
        var kinds = old.DescendantNodes(wanted).Where(n => n.Span == wanted).Select(n => n.Kind()).ToHashSet();
        var (then, places) = (Same(home), Same(there));
        if (places.Count == 0) return new Answer(null, $"That step has changed in {name} since the graph was read.");
        if (then.Count == 1 && places.Count == 1) return At(places[0].SpanStart);

        // The same words more than once: a survivor may not be the one that was meant, unless it
        // still stands between the same two neighbours and no other does.
        var between = then.Where(n => n.SpanStart == wanted.Start).Select(Neighbours).FirstOrDefault();
        var still = places.Where(n => Neighbours(n) == between).ToList();
        if (then.Count(n => Neighbours(n) == between) == 1 && still.Count == 1) return At(still[0].SpanStart);
        return new Answer(null, places.Count > 1
            ? $"{name} has that line {places.Count} times now, so it is not clear which was meant."
            : $"{name} had that line {then.Count} times when the graph was read and has it once now, so it is not clear which was meant.");

        List<SyntaxNode> Same(SyntaxNode member) => member.DescendantNodesAndSelf().Where(n => kinds.Contains(n.Kind()) && Words(n.ToString()) == said).DistinctBy(n => n.SpanStart).ToList();

        Answer At(int offset) => new(now.AsSpan(0, offset).Count('\n') + 1, null);
    }

    private static MemberDeclarationSyntax? Member(SyntaxNode? node) => node?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().FirstOrDefault(m => m is not BaseNamespaceDeclarationSyntax);

    // The types a member is in, its name, and what tells overloads apart.
    private static string Path(MemberDeclarationSyntax member) => string.Join('.', member.AncestorsAndSelf().OfType<MemberDeclarationSyntax>().Reverse().Select(m => m switch
    {
        BaseNamespaceDeclarationSyntax n => n.Name.ToString(),
        BaseTypeDeclarationSyntax t => t.Identifier.Text + ((t as TypeDeclarationSyntax)?.TypeParameterList is { } g ? $"<{g.Parameters.Count}>" : ""),
        BaseMethodDeclarationSyntax b => $"{Name(b)}({string.Join(',', b.ParameterList.Parameters.Select(p => Words(p.Type?.ToString() ?? "")))})" + (b.Modifiers.Any(SyntaxKind.StaticKeyword) ? " static" : ""),
        IndexerDeclarationSyntax i => $"this[{string.Join(',', i.ParameterList.Parameters.Select(p => Words(p.Type?.ToString() ?? "")))}]",
        _ => Name(m)
    }));

    private static string Name(MemberDeclarationSyntax member) => member switch
    {
        MethodDeclarationSyntax m => m.Identifier.Text,
        ConstructorDeclarationSyntax c => c.Identifier.Text,
        OperatorDeclarationSyntax o => "operator " + o.OperatorToken.Text,
        ConversionOperatorDeclarationSyntax c => "conversion to " + c.Type,
        DestructorDeclarationSyntax d => "~" + d.Identifier.Text,
        PropertyDeclarationSyntax p => p.Identifier.Text,
        EventDeclarationSyntax e => e.Identifier.Text,
        IndexerDeclarationSyntax => "the indexer",
        BaseFieldDeclarationSyntax f => string.Join(", ", f.Declaration.Variables.Select(v => v.Identifier.Text)),
        BaseTypeDeclarationSyntax t => t.Identifier.Text,
        _ => "that code"
    };

    // What comes before and after, in the same block.
    private static (string? Before, string? After) Neighbours(SyntaxNode node)
    {
        while (node.Parent is { } parent && parent.Span == node.Span) node = parent;
        var around = node.Parent?.ChildNodes().ToList() ?? [];
        int at = around.IndexOf(node);
        return (at > 0 ? Words(around[at - 1].ToString()) : null, at >= 0 && at + 1 < around.Count ? Words(around[at + 1].ToString()) : null);
    }

    private static string Words(string code) => string.Join(' ', code.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
