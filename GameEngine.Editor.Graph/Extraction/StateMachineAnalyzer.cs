using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// Finds the variables a scene uses as its phases, then follows every event through the code
// keeping track of which phases are still possible. An assignment met on the way is a
// transition from each of those phases, labelled with the event and the last conditions passed.
internal sealed class StateMachineAnalyzer(CodeModel code, ExpressionText text, EffectIndex effects,
    INamedTypeSymbol scene, Dictionary<SyntaxNode, int> sites, Func<SyntaxNode, SourceSpan> span)
{
    private const int MaximumStates = 8;
    private const int MaximumDepth = 12;

    private sealed record Variable(ISymbol Symbol, IReadOnlyList<object> Values, IReadOnlyList<string> Names, int? Initial);
    private sealed record Found(int From, int To, bool Anywhere, string Trigger, string? Condition, SyntaxNode Node);

    private Variable variable = null!;
    private string trigger = "";
    private List<Found> found = [];
    private readonly List<string> passed = [];
    private readonly HashSet<ISymbol> stack = new(SymbolEqualityComparer.Default);
    private Dictionary<ISymbol, bool> relevant = new(SymbolEqualityComparer.Default);

    private int All => (1 << variable.Values.Count) - 1;

    public IReadOnlyList<StateMachine> Find(IReadOnlyList<(LogicEvent Event, EventEntry Entry)> events)
    {
        var machines = new List<StateMachine>();
        foreach (var candidate in Candidates())
        {
            variable = candidate;
            found = [];
            relevant = new(SymbolEqualityComparer.Default);
            foreach (var (item, entry) in events)
            {
                trigger = item.Title;
                passed.Clear();
                stack.Clear();
                if (item.Kind == TriggerKind.Start) continue;
                Walk(entry.Body, All, entry.Scope);
            }
            // Set from anywhere to anything is a setting, not a sequence of stages.
            if (found.All(f => f.Anywhere)) continue;
            var transitions = found
                .Select(f => new StateTransition(f.Anywhere ? null : variable.Names[f.From], variable.Names[f.To], f.Trigger, f.Condition, span(f.Node), sites.GetValueOrDefault(f.Node, -1)))
                .DistinctBy(t => (t.From, t.To, t.Trigger, t.Condition)).ToList();
            machines.Add(new StateMachine(Words.Title(variable.Symbol.Name), variable.Initial is { } i ? variable.Names[i] : null, variable.Names, transitions,
                variable.Symbol.ContainingType.ToDisplayString(), variable.Symbol.Name, variable.Values.Select(Convert.ToInt64).ToList()));
        }
        return machines.OrderByDescending(m => m.Transitions.Count(t => t.From != null)).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    private IEnumerable<Variable> Candidates()
    {
        var written = new Dictionary<ISymbol, List<ExpressionSyntax?>>(SymbolEqualityComparer.Default);
        var compared = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var body in Reachable())
            foreach (var node in body.DescendantNodesAndSelf())
                switch (node)
                {
                    case AssignmentExpressionSyntax a when Held(a.Left) is { } target:
                        Values(target).Add(a.IsKind(SyntaxKind.SimpleAssignmentExpression) ? a.Right : null);
                        break;
                    case PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p when Held(p.Operand) is { } target: Values(target).Add(null); break;
                    case PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p when Held(p.Operand) is { } target: Values(target).Add(null); break;
                    case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.IsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression) || b.IsKind(SyntaxKind.LessThanExpression) || b.IsKind(SyntaxKind.GreaterThanOrEqualExpression):
                        if (Held(b.Left) is { } left && code.Constant(b.Right) != null) compared.Add(left);
                        break;
                    case IsPatternExpressionSyntax p when Held(p.Expression) is { } matched: compared.Add(matched); break;
                    case SwitchStatementSyntax s when Held(s.Expression) is { } switched: compared.Add(switched); break;
                    case SwitchExpressionSyntax s when Held(s.GoverningExpression) is { } governing: compared.Add(governing); break;
                }
        foreach (var (symbol, values) in written)
        {
            if (!compared.Contains(symbol)) continue;
            var type = (symbol as IFieldSymbol)?.Type ?? (symbol as IPropertySymbol)?.Type;
            if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum } states)
            {
                var members = states.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).ToList();
                if (members.Count is < 2 or > MaximumStates) continue;
                var constants = members.Select(m => m.ConstantValue!).ToList();
                yield return new Variable(symbol, constants, members.Select(m => Words.Split(m.Name)).ToList(), Math.Max(0, constants.FindIndex(c => c.Equals(StartValue(symbol)))));
            }
            else if (type?.SpecialType == SpecialType.System_Int32 && values.All(v => v == null || code.Constant(v) is int || code.Constant(v) == null) && Stages(symbol, values) is { } stages)
                yield return new Variable(symbol, stages.Cast<object>().ToList(), stages.Select(s => "Stage " + s).ToList(), Math.Max(0, stages.IndexOf(StartValue(symbol) as int? ?? 0)));
        }

        List<ExpressionSyntax?> Values(ISymbol symbol)
        {
            if (!written.TryGetValue(symbol, out var list)) written[symbol] = list = [];
            return list;
        }
    }

    // An integer counts as a set of stages when the game only ever sets it to a few constants.
    private List<int>? Stages(ISymbol symbol, List<ExpressionSyntax?> values)
    {
        if (!symbol.Name.Contains("Stage", StringComparison.Ordinal) && values.Any(v => v == null || code.Constant(v) is not int)) return null;
        var stages = values.Select(v => v == null ? null : code.Constant(v)).OfType<int>().Append(StartValue(symbol) as int? ?? 0).Distinct().Order().ToList();
        return stages.Count is >= 3 and <= MaximumStates ? stages : null;
    }

    private object? StartValue(ISymbol symbol)
    {
        var initializer = symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
        {
            VariableDeclaratorSyntax v => v.Initializer?.Value,
            PropertyDeclarationSyntax p => p.Initializer?.Value,
            _ => null
        };
        return initializer == null ? null : code.Constant(initializer);
    }

    private ISymbol? Held(ExpressionSyntax e) =>
        code.Symbol(CodeModel.Strip(e)) is { Kind: SymbolKind.Field or SymbolKind.Property, IsStatic: false } symbol && code.IsOwn(symbol)
        && symbol.ContainingType is { IsRecord: false, IsValueType: false } owner && !CodeModel.Is(owner, "Component") ? symbol.OriginalDefinition : null;

    private IEnumerable<SyntaxNode> Reachable()
    {
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var queue = new Queue<ISymbol>(scene.GetMembers().OfType<IMethodSymbol>());
        while (queue.TryDequeue(out var next))
        {
            if (next is not IMethodSymbol method || !seen.Add(method.OriginalDefinition) || CodeModel.BodyOf(method) is not { } body) continue;
            yield return body;
            foreach (var name in body.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
                if (code.Symbol(name) is IMethodSymbol called && code.IsOwn(called) && called.ContainingType.TypeKind != TypeKind.Interface
                    && !(CodeModel.Is(called.ContainingType, "Scene") && !SymbolEqualityComparer.Default.Equals(called.ContainingType, scene)))
                    queue.Enqueue(called);
        }
    }

    private bool Touches(IMethodSymbol method)
    {
        method = method.OriginalDefinition;
        if (relevant.TryGetValue(method, out bool known)) return known;
        relevant[method] = false;
        if (CodeModel.BodyOf(method) is not { } body || !effects.HasEffects(method)) return false;
        bool touches = body.DescendantNodesAndSelf().Any(node => node switch
        {
            AssignmentExpressionSyntax a => IsVariable(a.Left),
            PostfixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => IsVariable(p.Operand),
            SimpleNameSyntax name => code.Symbol(name) is IMethodSymbol called && code.IsOwn(called) && Touches(called),
            _ => false
        });
        return relevant[method] = touches;
    }

    private bool IsVariable(ExpressionSyntax e) =>
        SymbolEqualityComparer.Default.Equals(code.Symbol(CodeModel.Strip(e))?.OriginalDefinition, variable.Symbol);

    // Returns the states that can still hold when control leaves the node.
    private int Walk(SyntaxNode node, int states, Binding scope)
    {
        int left = 0;
        int through = node switch
        {
            StatementSyntax statement => Statement(statement, states, scope, ref left),
            ExpressionSyntax expression => Effects(expression, states, scope),
            _ => states
        };
        return through | left;
    }

    private int Statement(StatementSyntax statement, int states, Binding scope, ref int left)
    {
        if (states == 0) return 0;
        switch (statement)
        {
            case BlockSyntax block: return Sequence(block.Statements, states, scope, ref left);
            case IfStatementSyntax choice:
            {
                states = Effects(choice.Condition, states, scope);
                var (yes, no) = Split(choice.Condition, states, scope);
                int mark = passed.Count;
                Pass(choice.Condition, scope, negated: false);
                int after = Statement(choice.Statement, yes, scope, ref left);
                Restore(mark);
                int otherwise = no;
                if (choice.Else != null)
                {
                    Pass(choice.Condition, scope, negated: true);
                    otherwise = Statement(choice.Else.Statement, no, scope, ref left);
                    Restore(mark);
                }
                return after | otherwise;
            }
            case SwitchStatementSyntax choice:
            {
                states = Effects(choice.Expression, states, scope);
                int result = 0, unmatched = states;
                bool onVariable = IsVariable(choice.Expression);
                foreach (var section in choice.Sections)
                {
                    int entering = states;
                    if (onVariable)
                    {
                        entering = section.Labels.Aggregate(0, (sum, label) => sum | (label is CaseSwitchLabelSyntax c ? Bit(c.Value, scope) : unmatched)) & states;
                        unmatched &= ~entering;
                    }
                    int mark = passed.Count;
                    if (!onVariable) passed.Add(text.Describe(choice.Expression, scope) + " is " + Words.List(section.Labels.Select(l => l is CaseSwitchLabelSyntax c ? text.Describe(c.Value, scope) : "anything else").ToList()));
                    result |= Sequence(section.Statements, entering, scope, ref left);
                    Restore(mark);
                }
                return result | (onVariable ? unmatched : states);
            }
            case ForEachStatementSyntax loop: return Loop(loop.Statement, Effects(loop.Expression, states, scope), scope, ref left);
            case ForEachVariableStatementSyntax loop: return Loop(loop.Statement, Effects(loop.Expression, states, scope), scope, ref left);
            case ForStatementSyntax loop: return Loop(loop.Statement, states, scope, ref left);
            case WhileStatementSyntax loop: return Loop(loop.Statement, Effects(loop.Condition, states, scope), scope, ref left);
            case DoStatementSyntax loop: return Loop(loop.Statement, states, scope, ref left);
            case TryStatementSyntax attempt:
            {
                int after = Statement(attempt.Block, states, scope, ref left);
                foreach (var handler in attempt.Catches) after |= Statement(handler.Block, states | after, scope, ref left);
                return after;
            }
            case ReturnStatementSyntax result:
                left |= result.Expression == null ? states : Effects(result.Expression, states, scope);
                return 0;
            case ThrowStatementSyntax: return 0;
            case ExpressionStatementSyntax expression: return Effects(expression.Expression, states, scope);
            case LocalDeclarationStatementSyntax local:
                foreach (var v in local.Declaration.Variables) if (v.Initializer != null) states = Effects(v.Initializer.Value, states, scope);
                return states;
            default: return states;
        }
    }

    private int Sequence(IEnumerable<StatementSyntax> statements, int states, Binding scope, ref int left)
    {
        int mark = passed.Count;
        foreach (var statement in statements)
        {
            bool exits = statement is IfStatementSyntax { Else: null } guard && Leaves(guard.Statement);
            states = Statement(statement, states, scope, ref left);
            if (exits) Pass(((IfStatementSyntax)statement).Condition, scope, negated: true);
        }
        Restore(mark);
        return states;
    }

    private static bool Leaves(StatementSyntax statement) => statement switch
    {
        ReturnStatementSyntax or ContinueStatementSyntax or BreakStatementSyntax or ThrowStatementSyntax => true,
        BlockSyntax block => block.Statements.Count > 0 && Leaves(block.Statements[^1]),
        _ => false
    };

    private int Loop(StatementSyntax body, int states, Binding scope, ref int left)
    {
        states |= Statement(body, states, scope, ref left);
        return states | Statement(body, states, scope, ref left);
    }

    private void Restore(int mark) => passed.RemoveRange(mark, passed.Count - mark);

    private void Pass(ExpressionSyntax condition, Binding scope, bool negated)
    {
        var parts = ExpressionText.Flatten(condition, negated ? SyntaxKind.LogicalOrExpression : SyntaxKind.LogicalAndExpression)
            .Where(e => !Mentions(e) && !IsNoise(e, scope)).Select(e => text.Condition(e, scope, negated)).ToList();
        passed.AddRange(parts);
    }

    private bool Mentions(ExpressionSyntax e) => e.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(IsVariable);

    private bool IsNoise(ExpressionSyntax e, Binding scope)
    {
        e = CodeModel.Strip(e);
        if (e is PrefixUnaryExpressionSyntax not) e = CodeModel.Strip(not.Operand);
        return text.Known(e, scope) != null || code.Symbol(e) is { } symbol && scope.Names.ContainsKey(symbol)
            || e is BinaryExpressionSyntax b && ExpressionText.IsNull(b.Right)
            || e is MemberAccessExpressionSyntax { Name.Identifier.Text: "Active" };
    }

    private int Effects(ExpressionSyntax expression, int states, Binding scope)
    {
        foreach (var node in expression.DescendantNodesAndSelf(n => n is not AnonymousFunctionExpressionSyntax))
            switch (node)
            {
                case AssignmentExpressionSyntax a when IsVariable(a.Left): states = Assign(a.Right, a, states, scope); break;
                case PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } step when IsVariable(step.Operand):
                    states = Step(step, states, step.OperatorToken.Text == "++" ? 1 : -1); break;
                case InvocationExpressionSyntax call: states = Call(call, states, scope); break;
            }
        return states;
    }

    private int Step(SyntaxNode node, int states, int by)
    {
        int result = 0;
        for (int i = 0; i < variable.Values.Count; i++)
        {
            int to = i + by;
            if ((states & 1 << i) == 0 || to < 0 || to >= variable.Values.Count) continue;
            Record(i, to, false, null, node);
            result |= 1 << to;
        }
        return result;
    }

    private int Assign(ExpressionSyntax value, SyntaxNode node, int states, Binding scope)
    {
        value = CodeModel.Strip(value);
        if (value is ConditionalExpressionSyntax decided && text.Known(decided.Condition, scope) is { } known)
            return Assign(known ? decided.WhenTrue : decided.WhenFalse, node, states, scope);
        if (value is ConditionalExpressionSyntax choice)
        {
            int mark = passed.Count;
            Pass(choice.Condition, scope, negated: false);
            int yes = Assign(choice.WhenTrue, node, states, scope);
            Restore(mark);
            Pass(choice.Condition, scope, negated: true);
            int no = Assign(choice.WhenFalse, node, states, scope);
            Restore(mark);
            return yes | no;
        }
        var (argument, _) = code.Resolve(value, scope);
        if (CodeModel.Strip(argument.Expression) is ConditionalExpressionSyntax) return Assign(argument.Expression, node, states, argument.Scope);
        int bit = Bit(value, scope);
        if (bit == 0) return All;
        int to = System.Numerics.BitOperations.TrailingZeroCount(bit);
        if (states == All && variable.Values.Count > 2) Record(-1, to, true, Label(), node);
        else for (int i = 0; i < variable.Values.Count; i++) if ((states & 1 << i) != 0) Record(i, to, false, Label(), node);
        return bit;
    }

    private string? Label()
    {
        var last = passed.Distinct().TakeLast(2).ToList();
        if (last.Count == 0) return null;
        string both = Words.All(last);
        return both.Length <= 90 ? both : last[^1];
    }

    private void Record(int from, int to, bool anywhere, string? condition, SyntaxNode node)
    {
        if (from == to) return;
        var statement = node.FirstAncestorOrSelf<StatementSyntax>();
        found.Add(new Found(Math.Max(0, from), to, anywhere, trigger, condition ?? Label(), statement != null && sites.ContainsKey(statement) ? statement : node));
    }

    private int Call(InvocationExpressionSyntax call, int states, Binding scope)
    {
        if (code.Symbol(call) is not IMethodSymbol method || stack.Count > MaximumDepth) return states;
        if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            var (argument, symbol) = code.Resolve(call.Expression, scope);
            if (argument.Expression is LambdaExpressionSyntax lambda) return Walk(lambda.Body, states, argument.Scope);
            if (symbol is not IMethodSymbol target) return states;
            method = target;
        }
        if (!code.IsOwn(method) || !Touches(method) || CodeModel.BodyOf(method) is not { } body || !stack.Add(method.OriginalDefinition)) return states;
        int result = Walk(body, states, scope.Enter(method, call.ArgumentList));
        stack.Remove(method.OriginalDefinition);
        return result == 0 ? states : result;
    }

    private int Bit(ExpressionSyntax value, Binding scope)
    {
        var (argument, _) = code.Resolve(value, scope);
        int index = code.Constant(argument.Expression) is { } constant ? variable.Values.ToList().IndexOf(constant) : -1;
        return index < 0 ? 0 : 1 << index;
    }

    private (int Yes, int No) Split(ExpressionSyntax condition, int states, Binding scope)
    {
        condition = CodeModel.Strip(condition);
        if (text.Known(condition, scope) is { } known) return known ? (states, 0) : (0, states);
        switch (condition)
        {
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not:
                var (a, b) = Split(not.Operand, states, scope);
                return (b, a);
            case BinaryExpressionSyntax both when both.IsKind(SyntaxKind.LogicalAndExpression):
            {
                var (yes, no) = Split(both.Left, states, scope);
                var (second, failed) = Split(both.Right, yes, scope);
                return (second, no | failed);
            }
            case BinaryExpressionSyntax either when either.IsKind(SyntaxKind.LogicalOrExpression):
            {
                var (yes, no) = Split(either.Left, states, scope);
                var (second, neither) = Split(either.Right, no, scope);
                return (yes | second, neither);
            }
            case BinaryExpressionSyntax test when IsVariable(test.Left) && code.Constant(code.Resolve(test.Right, scope).Argument.Expression) is { } value:
                return Partition(states, state => Holds(test.IsKind(SyntaxKind.IsExpression) ? SyntaxKind.EqualsExpression : test.Kind(), state, value));
            case IsPatternExpressionSyntax pattern when IsVariable(pattern.Expression) && Constants(pattern.Pattern) is { } any:
                return Partition(states, any.Contains);
            default: return (states, states);
        }
    }

    private (int, int) Partition(int states, Func<object, bool?> test)
    {
        int yes = 0, no = 0;
        for (int i = 0; i < variable.Values.Count; i++)
        {
            if ((states & 1 << i) == 0) continue;
            var holds = test(variable.Values[i]);
            if (holds != false) yes |= 1 << i;
            if (holds != true) no |= 1 << i;
        }
        return (yes, no);
    }

    private (int, int) Partition(int states, Func<object, bool> test) => Partition(states, state => (bool?)test(state));

    private static bool? Holds(SyntaxKind kind, object state, object value)
    {
        int order = Convert.ToInt64(state).CompareTo(Convert.ToInt64(value));
        return kind switch
        {
            SyntaxKind.EqualsExpression => order == 0,
            SyntaxKind.NotEqualsExpression => order != 0,
            SyntaxKind.LessThanExpression => order < 0,
            SyntaxKind.LessThanOrEqualExpression => order <= 0,
            SyntaxKind.GreaterThanExpression => order > 0,
            SyntaxKind.GreaterThanOrEqualExpression => order >= 0,
            _ => null
        };
    }

    private HashSet<object>? Constants(PatternSyntax pattern) => pattern switch
    {
        ConstantPatternSyntax c when code.Constant(c.Expression) is { } value => [value],
        BinaryPatternSyntax either when either.IsKind(SyntaxKind.OrPattern) => Constants(either.Left) is { } a && Constants(either.Right) is { } b ? [.. a, .. b] : null,
        _ => null
    };
}
