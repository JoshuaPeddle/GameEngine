using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

[Flags]
internal enum Leaves { None = 0, Behaviour = 1, Loop = 2, Iteration = 4, Choice = 8 }

// Where control can go other than to the next statement. Code after a statement that may leave
// runs only sometimes, however deep inside it the `return` is.
internal static class Exits
{
    public static Leaves Of(SyntaxNode? node) => node switch
    {
        null or LocalFunctionStatementSyntax => Leaves.None,
        ReturnStatementSyntax or ThrowStatementSyntax or GotoStatementSyntax => Leaves.Behaviour,
        YieldStatementSyntax y => y.IsKind(SyntaxKind.YieldBreakStatement) ? Leaves.Behaviour : Leaves.None,
        BreakStatementSyntax => Leaves.Loop,
        ContinueStatementSyntax => Leaves.Iteration,
        BlockSyntax b => b.Statements.Aggregate(Leaves.None, (all, s) => all | Of(s)),
        IfStatementSyntax i => Throws(i.Condition) | Of(i.Statement) | Of(i.Else?.Statement),
        SwitchStatementSyntax s => Throws(s.Expression) | s.Sections.SelectMany(x => x.Statements).Aggregate(Leaves.None, (all, x) => all | Of(x)) & ~Leaves.Loop,
        ForEachStatementSyntax or ForEachVariableStatementSyntax => Of(((CommonForEachStatementSyntax)node).Statement) & Leaves.Behaviour,
        ForStatementSyntax f => Of(f.Statement) & Leaves.Behaviour,
        WhileStatementSyntax w => Of(w.Statement) & Leaves.Behaviour,
        DoStatementSyntax d => Of(d.Statement) & Leaves.Behaviour,
        TryStatementSyntax t => t.Catches.Aggregate(Of(t.Block), (all, c) => all | Of(c.Block)),
        UsingStatementSyntax u => Of(u.Statement),
        LockStatementSyntax l => Of(l.Statement),
        FixedStatementSyntax f => Of(f.Statement),
        UnsafeStatementSyntax u => Of(u.Block),
        CheckedStatementSyntax c => Of(c.Block),
        LabeledStatementSyntax l => Of(l.Statement),
        StatementSyntax or ExpressionSyntax => Throws(node),
        _ => Leaves.None
    };

    private static Leaves Throws(SyntaxNode node) =>
        node.DescendantNodesAndSelf(n => n is not AnonymousFunctionExpressionSyntax).Any(n => n is ThrowExpressionSyntax) ? Leaves.Behaviour : Leaves.None;

    public static bool Always(StatementSyntax? statement) => statement switch
    {
        ReturnStatementSyntax or ThrowStatementSyntax or GotoStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax => true,
        YieldStatementSyntax y => y.IsKind(SyntaxKind.YieldBreakStatement),
        BlockSyntax b => b.Statements.Any(Always),
        IfStatementSyntax i => i.Else != null && Always(i.Statement) && Always(i.Else.Statement),
        TryStatementSyntax t => Always(t.Finally?.Block) || Always(t.Block) && t.Catches.All(c => Always(c.Block)),
        UsingStatementSyntax u => Always(u.Statement),
        LockStatementSyntax l => Always(l.Statement),
        LabeledStatementSyntax l => Always(l.Statement),
        _ => false
    };

    public static bool IsBare(StatementSyntax statement) => statement switch
    {
        ReturnStatementSyntax { Expression: null } or ContinueStatementSyntax or BreakStatementSyntax or ThrowStatementSyntax => true,
        BlockSyntax { Statements: [var only] } => IsBare(only),
        _ => false
    };

    public static StatementSyntax Only(StatementSyntax statement) => statement is BlockSyntax { Statements: [var only] } ? Only(only) : statement;

    // What a `break` here gets out of.
    public static Leaves Breaks(SyntaxNode node)
    {
        foreach (var outer in node.Ancestors())
            switch (outer)
            {
                case SwitchStatementSyntax: return Leaves.Choice;
                case CommonForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax: return Leaves.Loop;
            }
        return Leaves.Loop;
    }

    public static bool IsInLoop(SyntaxNode node) => node.Ancestors()
        .TakeWhile(a => a is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax))
        .Any(a => a is CommonForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax);
}
