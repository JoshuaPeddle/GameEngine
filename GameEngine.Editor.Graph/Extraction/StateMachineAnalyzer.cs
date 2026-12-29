using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// Finds the variables a scene uses as its phases, then follows every event through the code
// keeping track of which phases are still possible. An assignment met on the way is a
// transition from each of those phases, labelled with the event and the last conditions passed.
internal sealed class StateMachineAnalyzer(CodeModel code, ExpressionText text, EffectIndex effects,
    INamedTypeSymbol scene, SiteMap sites, Func<SyntaxNode, SourceSpan> span, IReadOnlySet<SyntaxNode> triggers)
{
    private const int MaximumStates = 8;
    private const int MaximumDepth = 40;

    private sealed record Variable(ISymbol Symbol, IReadOnlyList<object> Values, IReadOnlyList<string> Names, int? Initial);
    private sealed record Found(int From, int To, bool Anywhere, string Trigger, string? Condition, SyntaxNode Node);

    private Variable variable = null!;
    private string trigger = "";
    private bool recording;
    private int assigned;
    private int breaks;
    private int continues;
    private List<Found> found = [];
    private readonly List<SyntaxNode> notFollowed = [];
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
            notFollowed.Clear();
            relevant = new(SymbolEqualityComparer.Default);
            // What runs before play decides the first stage; it is not a move between stages.
            int first = 1 << (candidate.Initial ?? 0);
            foreach (var (item, entry) in events)
            {
                trigger = item.Title;
                passed.Clear();
                stack.Clear();
                recording = item.Kind != TriggerKind.Start;
                if (recording) Walk(entry.Body, All, entry.Scope);
                else first = Walk(entry.Body, first, entry.Scope) is > 0 and var left ? left : first;
            }
            // Set from anywhere to anything is a setting, not a sequence of stages.
            if (found.All(f => f.Anywhere)) continue;
            string? initial = System.Numerics.BitOperations.PopCount((uint)first) == 1 ? variable.Names[System.Numerics.BitOperations.TrailingZeroCount(first)] : null;
            var transitions = found
                .Select(f => new StateTransition(f.Anywhere ? null : variable.Names[f.From], variable.Names[f.To], f.Trigger, f.Condition, span(f.Node), Site(f.Node)))
                .DistinctBy(t => (t.From, t.To, t.Trigger, t.Condition)).ToList();
            machines.Add(new StateMachine(Words.Title(variable.Symbol.Name), initial, variable.Names, transitions,
                variable.Symbol.ContainingType.ToDisplayString(), variable.Symbol.Name, variable.Values.Select(Convert.ToInt64).ToList(), notFollowed.Distinct().Select(span).ToList()));
        }
        return machines.OrderByDescending(m => m.Transitions.Count(t => t.From != null)).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    private int Site(SyntaxNode node) => new[] { Place.Before, Place.Value, Place.Body }.Select(p => sites.All.TryGetValue(new SiteKey(node, p), out int id) ? id : -1).FirstOrDefault(id => id >= 0, -1);

    private IEnumerable<Variable> Candidates()
    {
        var written = new Dictionary<ISymbol, List<ExpressionSyntax?>>(SymbolEqualityComparer.Default);
        var compared = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var asked = new Dictionary<ISymbol, HashSet<int>>(SymbolEqualityComparer.Default);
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
                        if (Held(b.Left) is { } left && code.Constant(b.Right) is { } against)
                        {
                            compared.Add(left);
                            if (against is int stage) (asked.TryGetValue(left, out var known) ? known : asked[left] = []).Add(stage);
                        }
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
            else if (type?.SpecialType == SpecialType.System_Int32 && values.All(v => v == null || code.Constant(v) is int || code.Constant(v) == null) && Stages(symbol, values, asked.GetValueOrDefault(symbol, [])) is { } stages)
                yield return new Variable(symbol, stages.Cast<object>().ToList(), stages.Select(s => "Stage " + s).ToList(), Math.Max(0, stages.IndexOf(StartValue(symbol) as int? ?? 0)));
        }

        List<ExpressionSyntax?> Values(ISymbol symbol)
        {
            if (!written.TryGetValue(symbol, out var list)) written[symbol] = list = [];
            return list;
        }
    }

    // An integer counts as a set of stages when the game only ever sets it to a few constants.
    private List<int>? Stages(ISymbol symbol, List<ExpressionSyntax?> values, IReadOnlySet<int> asked)
    {
        if (!symbol.Name.Contains("Stage", StringComparison.Ordinal) && values.Any(v => v == null || code.Constant(v) is not int)) return null;
        var stages = values.Select(v => v == null ? null : code.Constant(v)).OfType<int>().Concat(asked).Append(StartValue(symbol) as int? ?? 0).Distinct().Order().ToList();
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
        && symbol.ContainingType is { IsValueType: false } owner && !CodeModel.Is(owner, "Component") ? symbol.OriginalDefinition : null;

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
        return CodeModel.BodyOf(method) is { } body && (relevant[method] = Touches(body));
    }

    private bool Touches(SyntaxNode body) => body.DescendantNodesAndSelf().Any(node => node switch
    {
        AssignmentExpressionSyntax a => a.Left.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Any(IsVariable),
        PostfixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => IsVariable(p.Operand),
        PrefixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => IsVariable(p.Operand),
        ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword } a => IsVariable(a.Expression),
        SimpleNameSyntax name => code.Symbol(name) switch
        {
            IMethodSymbol called when code.IsOwn(called) => Reached(called).Any(Touches),
            IPropertySymbol { SetMethod: { } setter } property when code.IsOwn(property) && !SymbolEqualityComparer.Default.Equals(property.OriginalDefinition, variable.Symbol) => Touches(setter),
            _ => false
        },
        _ => false
    });

    private IEnumerable<IMethodSymbol> Reached(IMethodSymbol method) => CodeModel.IsVirtual(method) ? code.Targets(method, null, Inherits(method.ContainingType) ? scene : null).Select(t => t.Method) : [method];

    private bool Inherits(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = scene; current != null; current = current.BaseType) if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, type.OriginalDefinition)) return true;
        return false;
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
                if (text.Known(choice.Condition, scope) is { } known) return known ? Statement(choice.Statement, states, scope, ref left) : choice.Else != null ? Statement(choice.Else.Statement, states, scope, ref left) : states;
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
                int result = 0, unmatched = states, outer = breaks;
                breaks = 0;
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
                result |= breaks;
                breaks = outer;
                return result | (onVariable ? unmatched : states);
            }
            case ForEachStatementSyntax loop: return Loop(loop.Statement, Effects(loop.Expression, states, scope), scope, ref left);
            case ForEachVariableStatementSyntax loop: return Loop(loop.Statement, Effects(loop.Expression, states, scope), scope, ref left);
            case ForStatementSyntax loop: return Loop(loop.Statement, states, scope, ref left);
            case WhileStatementSyntax loop: return Loop(loop.Statement, Effects(loop.Condition, states, scope), scope, ref left);
            case DoStatementSyntax loop: return Loop(loop.Statement, states, scope, ref left);
            case TryStatementSyntax attempt:
            {
                // The failure can come after any change the body makes, not only before or after all of them.
                int earlier = assigned;
                assigned = 0;
                int after = Statement(attempt.Block, states, scope, ref left), entering = states | after | assigned;
                foreach (var handler in attempt.Catches) after |= Statement(handler.Block, entering, scope, ref left);
                assigned |= earlier;
                if (attempt.Finally == null) return after;
                int stopped = left == 0 ? 0 : Statement(attempt.Finally.Block, left, scope, ref left);
                int ended = Statement(attempt.Finally.Block, after | (after == 0 ? entering : 0), scope, ref left);
                left |= stopped;
                return after == 0 ? 0 : ended;
            }
            case ReturnStatementSyntax result:
                left |= result.Expression == null ? states : Effects(result.Expression, states, scope);
                return 0;
            case ThrowStatementSyntax: return 0;
            case BreakStatementSyntax: breaks |= states; return 0;
            case ContinueStatementSyntax: continues |= states; return 0;
            case UsingStatementSyntax use: return Statement(use.Statement, use.Expression == null ? states : Effects(use.Expression, states, scope), scope, ref left);
            case LockStatementSyntax held: return Statement(held.Statement, states, scope, ref left);
            case CheckedStatementSyntax held: return Statement(held.Block, states, scope, ref left);
            case UnsafeStatementSyntax held: return Statement(held.Block, states, scope, ref left);
            case LabeledStatementSyntax held: return Statement(held.Statement, states, scope, ref left);
            case GotoStatementSyntax: if (Touches(statement.FirstAncestorOrSelf<MemberDeclarationSyntax>() ?? (SyntaxNode)statement)) notFollowed.Add(statement); return states;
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
        int outerBreaks = breaks, outerContinues = continues;
        for (int seen = 0; seen != states;)
        {
            seen = states;
            breaks = continues = 0;
            states |= Statement(body, states, scope, ref left);
            states |= breaks | continues;
        }
        breaks = outerBreaks;
        continues = outerContinues;
        return states;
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

    // Follows an expression in the order it runs. A part that only sometimes runs adds its result
    // to the stages that were possible without it.
    private int Effects(ExpressionSyntax expression, int states, Binding scope)
    {
        expression = CodeModel.Strip(expression);
        switch (expression)
        {
            case AnonymousFunctionExpressionSyntax: return states;
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression or (int)SyntaxKind.LogicalOrExpression } b:
            {
                states = Effects(b.Left, states, scope);
                var (yes, no) = Split(b.Left, states, scope);
                bool and = b.IsKind(SyntaxKind.LogicalAndExpression);
                int mark = passed.Count;
                Pass(b.Left, scope, negated: !and);
                int right = Effects(b.Right, and ? yes : no, scope);
                Restore(mark);
                return right | (and ? no : yes);
            }
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } b:
                states = Effects(b.Left, states, scope);
                return states | Effects(b.Right, states, scope);
            case ConditionalExpressionSyntax c:
            {
                states = Effects(c.Condition, states, scope);
                var (yes, no) = Split(c.Condition, states, scope);
                int mark = passed.Count;
                Pass(c.Condition, scope, negated: false);
                int first = Effects(c.WhenTrue, yes, scope);
                Restore(mark);
                Pass(c.Condition, scope, negated: true);
                int second = Effects(c.WhenFalse, no, scope);
                Restore(mark);
                return first | second;
            }
            case SwitchExpressionSyntax c:
                states = Effects(c.GoverningExpression, states, scope);
                return c.Arms.Aggregate(states, (all, arm) => all | Effects(arm.Expression, states, scope));
            case ConditionalAccessExpressionSyntax c:
                states = Effects(c.Expression, states, scope);
                return states | Effects(c.WhenNotNull, states, scope);
            case AssignmentExpressionSyntax a when IsVariable(a.Left): return Set(a, states, scope);
            case AssignmentExpressionSyntax a when a.Left is TupleExpressionSyntax into && into.Arguments.Any(x => IsVariable(x.Expression)):
                if (CodeModel.Strip(a.Right) is TupleExpressionSyntax from && from.Arguments.Count == into.Arguments.Count)
                    return Assign(from.Arguments[into.Arguments.ToList().FindIndex(x => IsVariable(x.Expression))].Expression, a, states, scope);
                return Lost(a);
            case PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } step when IsVariable(step.Operand): return Step(step, states, step.OperatorToken.Text == "++" ? 1 : -1);
            case PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } step when IsVariable(step.Operand): return Step(step, states, step.OperatorToken.Text == "++" ? 1 : -1);
            case InvocationExpressionSyntax call: return Call(call, states, scope);
        }
        foreach (var part in SceneLogicExtractor.Parts(expression)) states = Effects(part, states, scope);
        if (expression is AssignmentExpressionSyntax { Left: var target } && effects.Setter(target) is { } setter && Touches(setter)) states = Enter(setter, states, Binding.None.For(scope.Self));
        return states;
    }

    private int Lost(SyntaxNode node)
    {
        notFollowed.Add(node.FirstAncestorOrSelf<StatementSyntax>() ?? node);
        assigned |= All;
        return All;
    }

    private int Set(AssignmentExpressionSyntax a, int states, Binding scope)
    {
        if (a.IsKind(SyntaxKind.SimpleAssignmentExpression)) return Assign(a.Right, a, Effects(a.Right, states, scope), scope);
        if (a.OperatorToken.Text is "+=" or "-=" && code.Constant(code.Resolve(a.Right, scope).Argument.Expression) is { } by && variable.Values.All(v => v is int))
            return Step(a, states, Convert.ToInt32(by) * (a.OperatorToken.Text == "+=" ? 1 : -1));
        return Lost(a);
    }

    private int Step(SyntaxNode node, int states, int by)
    {
        int result = 0;
        for (int i = 0; i < variable.Values.Count; i++)
        {
            if ((states & 1 << i) == 0) continue;
            int to = variable.Values.ToList().FindIndex(v => Convert.ToInt64(v) == Convert.ToInt64(variable.Values[i]) + by);
            if (to < 0) { if (System.Numerics.BitOperations.PopCount((uint)states) == 1) return Lost(node); continue; }
            Record(i, to, false, null, node);
            result |= 1 << to;
        }
        assigned |= result;
        return result == 0 ? Lost(node) : result;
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
        if (bit == 0) return IsVariable(value) ? states : Lost(node);
        assigned |= bit;
        int to = System.Numerics.BitOperations.TrailingZeroCount(bit);
        if (states == All && variable.Values.Count > 2) Record(-1, to, true, Label(), node);
        else for (int i = 0; i < variable.Values.Count; i++) if ((states & 1 << i) != 0) Record(i, to, false, Label(), node);
        return bit;
    }

    private string? Label()
    {
        var all = passed.Distinct().ToList();
        if (all.Count == 0) return null;
        // An ellipsis stands for conditions left out, so a label never claims to be the whole rule.
        string both = Words.All(all.TakeLast(2));
        return both.Length <= 90 ? (all.Count > 2 ? "… " : "") + both : (all.Count > 1 ? "… " : "") + Words.Clip(all[^1], 110);
    }

    private void Record(int from, int to, bool anywhere, string? condition, SyntaxNode node)
    {
        if (from == to || !recording) return;
        var statement = node.FirstAncestorOrSelf<StatementSyntax>(n => n is not BlockSyntax);
        found.Add(new Found(Math.Max(0, from), to, anywhere, trigger, condition ?? Label(), statement != null && Site(statement) >= 0 ? statement : node));
    }

    private int Call(InvocationExpressionSyntax call, int states, Binding scope)
    {
        foreach (var part in SceneLogicExtractor.Parts(call)) states = Effects(part, states, scope);
        foreach (var argument in call.ArgumentList.Arguments)
            if (argument.RefKindKeyword.RawKind is (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword && IsVariable(argument.Expression)) states = Lost(call);
        if (code.Symbol(call) is not IMethodSymbol method) return states;
        if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            var target = CodeModel.Receiver(call) is { } owner && call.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Invoke" } or MemberBindingExpressionSyntax ? owner : call.Expression;
            var (argument, symbol) = code.Resolve(target, scope);
            if (argument.Expression is AnonymousFunctionExpressionSyntax lambda) return Walk(lambda.Body, states, argument.Scope.With(scope));
            return symbol is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } named && code.IsOwn(named) ? Enter(named, states, scope) : states;
        }
        bool runsHere = code.IsOwn(method) && CodeModel.BodyOf(method) is { } body && body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(i => code.Symbol(i.Expression) is IParameterSymbol);
        if (!runsHere) foreach (var argument in call.ArgumentList.Arguments) Later(argument.Expression, scope);
        if (!code.IsOwn(method)) return states;
        var targets = code.Targets(method, CodeModel.Receiver(call), scope.Self).Where(t => Touches(t.Method)).ToList();
        if (targets.Count == 0) return states;
        var inner = scope.Enter(code, method, call.ArgumentList);
        int result = targets.Count < code.Targets(method, CodeModel.Receiver(call), scope.Self).Count ? states : 0;
        foreach (var (target, _) in targets) result |= Enter(target, states, inner);
        return result;
    }

    private int Enter(IMethodSymbol method, int states, Binding scope)
    {
        method = method.OriginalDefinition;
        if (!Touches(method) || CodeModel.BodyOf(method) is not { } body) return states;
        if (stack.Count > MaximumDepth || !stack.Add(method)) { notFollowed.Add(body.FirstAncestorOrSelf<MemberDeclarationSyntax>() ?? body); return All; }
        int result = Walk(body, states, scope);
        stack.Remove(method);
        return result == 0 ? states : result;
    }

    // Code handed over runs at some later moment, when any stage may hold.
    private void Later(ExpressionSyntax argument, Binding scope)
    {
        var value = CodeModel.Strip(argument);
        // A callback that is a trigger of its own is followed there.
        if (triggers.Contains(value)) return;
        SyntaxNode? body = value is AnonymousFunctionExpressionSyntax lambda ? lambda.Body
            : code.ConvertedType(value)?.TypeKind == TypeKind.Delegate && code.Symbol(value) is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } named && code.IsOwn(named) ? CodeModel.BodyOf(named) : null;
        if (body == null || !Touches(body)) return;
        string before = trigger;
        bool recorded = recording;
        var conditions = passed.ToList();
        trigger = "Later, after: " + before;
        recording = true;
        passed.Clear();
        Walk(body, All, scope);
        passed.Clear();
        passed.AddRange(conditions);
        trigger = before;
        recording = recorded;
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
