using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

// Finds the variables a scene uses as its phases, then follows every event through the code
// keeping track of which phases are still possible. An assignment met on the way is a
// transition from each of those phases, labelled with the event and the last conditions passed.
internal sealed class StateMachineAnalyzer(CodeModel code, ExpressionText text, EffectIndex effects,
    INamedTypeSymbol scene, SiteMap sites, Func<SyntaxNode, SourceSpan> span, IReadOnlySet<SyntaxNode> triggers, ImplicitCalls unseen, DelegateSources delegates)
{
    private const int MaximumStates = 8;
    private const int MaximumDepth = 40;

    private sealed record Variable(ISymbol Symbol, IReadOnlyList<object> Values, IReadOnlyList<string> Names, int? Initial);
    private sealed record Found(int From, int To, bool Anywhere, string Trigger, string? Condition, IReadOnlyList<string> Rule, SyntaxNode Node);

    // The variable behind each machine that was found.
    public IReadOnlyDictionary<string, ISymbol> Symbols => symbols;
    private readonly Dictionary<string, ISymbol> symbols = [];

    private Variable variable = null!;
    private string trigger = "";
    private bool recording;
    private int assigned;
    private int breaks;
    private int asking;
    private int continues;
    private List<Found> found = [];
    private readonly List<SyntaxNode> notFollowed = [];
    // Every place met that writes the stage. One that is never met is a move the map does not have.
    private readonly HashSet<SyntaxNode> met = [];
    private readonly HashSet<SyntaxNode> running = [];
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
            met.Clear();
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
            notFollowed.AddRange(Reachable(events.Select(e => e.Entry.Body)).SelectMany(Writes).Where(w => !met.Contains(w) && !IsStart(w)).Select(w => w.FirstAncestorOrSelf<StatementSyntax>(n => n is not BlockSyntax) ?? w));
            // Set from anywhere to anything is a setting, not a sequence of stages.
            if (found.All(f => f.Anywhere)) continue;
            string? initial = System.Numerics.BitOperations.PopCount((uint)first) == 1 ? variable.Names[System.Numerics.BitOperations.TrailingZeroCount(first)] : null;
            var transitions = found
                .Select(f => new StateTransition(f.Anywhere ? null : variable.Names[f.From], variable.Names[f.To], f.Trigger, f.Condition, span(f.Node), Site(f.Node)) { Rule = f.Rule })
                .DistinctBy(t => (t.From, t.To, t.Trigger, t.Condition)).ToList();
            machines.Add(new StateMachine(Words.Title(variable.Symbol.Name), initial, variable.Names, transitions,
                variable.Symbol.ContainingType.ToDisplayString(), variable.Symbol.Name, variable.Values.Select(Convert.ToInt64).ToList(), notFollowed.Distinct().Select(span).ToList()) { Variable = text.NameOf(variable.Symbol, Binding.None) });
            symbols[machines[^1].Name] = variable.Symbol.OriginalDefinition;
        }
        return machines.OrderByDescending(m => m.Transitions.Count(t => t.From != null)).ThenBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    private int Site(SyntaxNode node) => new[] { Place.Before, Place.Value, Place.Body }.Select(p => sites.All.TryGetValue(new SiteKey(node, p), out int id) ? id : -1).FirstOrDefault(id => id >= 0, -1);

    private IEnumerable<Variable> Candidates()
    {
        var written = new Dictionary<ISymbol, List<ExpressionSyntax?>>(SymbolEqualityComparer.Default);
        var compared = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var asked = new Dictionary<ISymbol, HashSet<int>>(SymbolEqualityComparer.Default);
        foreach (var body in Reachable([]))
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

    // The code that can run once these bodies do; with none given, everything the scene has.
    private IEnumerable<SyntaxNode> Reachable(IEnumerable<SyntaxNode> starts)
    {
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var bodies = new Queue<SyntaxNode>(starts);
        var queue = new Queue<ISymbol>(bodies.Count > 0 ? [] : scene.GetMembers().OfType<IMethodSymbol>());
        while (bodies.Count > 0 || queue.Count > 0)
        {
            if (!bodies.TryDequeue(out var body))
            {
                if (queue.Dequeue() is not IMethodSymbol method || !seen.Add(method.OriginalDefinition)) continue;
                if (method.MethodKind == MethodKind.Constructor && code.IsOwn(method)) foreach (var value in code.HowMade(method).Fields) bodies.Enqueue(value);
                if (CodeModel.BodyOf(method) is not { } found) continue;
                body = found;
            }
            yield return body;
            foreach (var node in body.DescendantNodesAndSelf())
            {
                foreach (var call in unseen.At(node)) if (call.Method != null) queue.Enqueue(call.Method);
                if (node is SimpleNameSyntax or BaseObjectCreationExpressionSyntax or ElementAccessExpressionSyntax)
                    switch (code.Symbol(node))
                    {
                        case IMethodSymbol called when code.IsOwn(called) && !(CodeModel.Is(called.ContainingType, "Scene") && !SymbolEqualityComparer.Default.Equals(called.ContainingType, scene)):
                            if (CodeModel.IsVirtual(called)) foreach (var (target, _) in code.Targets(called, null, null)) queue.Enqueue(target);
                            else queue.Enqueue(called);
                            break;
                        case IPropertySymbol property when code.IsOwn(property):
                            if (property.GetMethod != null) queue.Enqueue(property.GetMethod);
                            if (property.SetMethod != null) queue.Enqueue(property.SetMethod);
                            break;
                    }
            }
        }
    }

    // An object made only to be asked something never becomes the game's own.
    private bool StaysHere(ExpressionSyntax made)
    {
        SyntaxNode at = made;
        while (at.Parent is ParenthesizedExpressionSyntax) at = at.Parent;
        if (at.Parent is MemberAccessExpressionSyntax asked && asked.Expression == at) return true;
        return at.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax held } && code.Declared(held) is ILocalSymbol local
            && held.FirstAncestorOrSelf<MemberDeclarationSyntax>()!.DescendantNodes().OfType<IdentifierNameSyntax>().Where(id => id.Identifier.Text == local.Name && SymbolEqualityComparer.Default.Equals(code.Symbol(id), local))
                .All(id => id.Parent is MemberAccessExpressionSyntax m && m.Expression == id);
    }

    // Everywhere in a body that puts something in the stage variable, or lets other code do so.
    private IEnumerable<SyntaxNode> Writes(SyntaxNode body) => body.DescendantNodesAndSelf().Where(node => node switch
    {
        AssignmentExpressionSyntax { Left: TupleExpressionSyntax into } => into.Arguments.Any(x => IsTarget(x.Expression)),
        AssignmentExpressionSyntax a => IsTarget(a.Left),
        PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p => IsTarget(p.Operand),
        PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" or "&" } p => IsTarget(p.Operand),
        ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword } a => IsTarget(a.Expression),
        RefExpressionSyntax r => IsTarget(r.Expression),
        _ => false
    });

    // The object that keeps the stage gives it its first value while it is being made.
    private bool IsStart(SyntaxNode write) => write.FirstAncestorOrSelf<ConstructorDeclarationSyntax>() is { } made && SymbolEqualityComparer.Default.Equals((code.Declared(made) as IMethodSymbol)?.ContainingType.OriginalDefinition, variable.Symbol.ContainingType.OriginalDefinition);

    // A property that only passes the stage variable through is the variable under another name.
    private bool IsAlias(ISymbol? symbol) => symbol is IPropertySymbol { GetMethod: { } getter } property && code.IsOwn(property) && !CodeModel.IsVirtual(getter) && CodeModel.BodyOf(getter) is { } body
        && (body is BlockSyntax { Statements: [ReturnStatementSyntax { Expression: { } given }] } ? given : body) is ExpressionSyntax read && code.Symbol(CodeModel.Strip(read)) is IFieldSymbol field && SymbolEqualityComparer.Default.Equals(field.OriginalDefinition, variable.Symbol);

    private bool IsTarget(ExpressionSyntax e) => code.Symbol(CodeModel.Strip(e)) is { } symbol
        && (SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, variable.Symbol) || IsAlias(symbol) && ((IPropertySymbol)symbol).SetMethod is { } setter && code.OnlyStores(setter));

    private bool Touches(IMethodSymbol method)
    {
        method = method.OriginalDefinition;
        if (relevant.TryGetValue(method, out bool known)) return known;
        relevant[method] = false;
        return CodeModel.BodyOf(method) is { } body && (relevant[method] = Touches(body));
    }

    private bool Touches(SyntaxNode body) => body.DescendantNodesAndSelf().Any(node => unseen.At(node).Any(c => c.Method != null && Touches(c.Method)) || node switch
    {
        RefExpressionSyntax r => IsVariable(r.Expression),
        BaseObjectCreationExpressionSyntax made => code.Symbol(made) is IMethodSymbol built && code.IsOwn(built) && Touches(built),
        InvocationExpressionSyntax call when code.Symbol(call) is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke } => delegates.Of(DelegateSources.Called(call)).Held.Any(TouchesHeld),
        AssignmentExpressionSyntax a => a.Left.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Any(IsVariable),
        PostfixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => IsVariable(p.Operand),
        PrefixUnaryExpressionSyntax p when p.OperatorToken.Text is "++" or "--" => IsVariable(p.Operand),
        ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword } a => IsVariable(a.Expression),
        SimpleNameSyntax name => code.Symbol(name) switch
        {
            IMethodSymbol called when code.IsOwn(called) => Reached(called).Any(Touches),
            IPropertySymbol property when code.IsOwn(property) && !SymbolEqualityComparer.Default.Equals(property.OriginalDefinition, variable.Symbol) => new[] { property.GetMethod, property.SetMethod }.Any(m => m != null && Reached(m).Any(Touches)),
            _ => false
        },
        _ => false
    });

    private bool TouchesHeld(HeldCode held)
    {
        if (held.Lambda == null) return code.IsOwn(held.Method) && Reached(held.Method!).Any(Touches);
        if (!running.Add(held.Lambda)) return false;
        bool touches = Touches(held.Lambda.Body);
        running.Remove(held.Lambda);
        return touches;
    }

    private IEnumerable<IMethodSymbol> Reached(IMethodSymbol method) => CodeModel.IsVirtual(method) ? code.Targets(method, null, Inherits(method.ContainingType) ? scene : null).Select(t => t.Method) : [method];

    private bool Inherits(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = scene; current != null; current = current.BaseType) if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, type.OriginalDefinition)) return true;
        return false;
    }

    private bool IsVariable(ExpressionSyntax e) => code.Symbol(CodeModel.Strip(e)) is { } symbol
        && (SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition, variable.Symbol) || IsAlias(symbol));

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
        // Nothing can get here in this stage, so what is in here cannot be a missing move.
        if (states == 0) { met.UnionWith(Writes(statement)); return 0; }
        int after = Through(statement, states, scope, ref left);
        foreach (var call in unseen.At(statement))
        {
            if (call.Method == null || !Touches(call.Method) || call.Kind == Runs.Piece) continue;
            // What a `using` finishes with runs on the way out too.
            if (call.Kind == Runs.Finish && left != 0) left |= Enter(call.Method, left, Binding.None);
            after |= Enter(call.Method, after == 0 ? states : after, Binding.None);
        }
        return after;
    }

    private int Through(StatementSyntax statement, int states, Binding scope, ref int left)
    {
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
            case CommonForEachStatementSyntax loop:
                var pieces = unseen.At(loop).Where(c => c.Kind == Runs.Piece && c.Method != null && Touches(c.Method)).Select(c => c.Method!).ToList();
                return Loop(loop.Statement, Effects(loop.Expression, states, scope), scope, ref left, round => pieces.Aggregate(round, (all, p) => all | Enter(p, round, Binding.None.For(scope.Self))));
            // What asks for the next piece gets control here, and whatever stage it is by then is the one the rest goes on in.
            case YieldStatementSyntax give:
                if (give.Expression == null) { left |= states; return 0; }
                left |= Effects(give.Expression, states, scope);
                return asking;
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
            case UsingStatementSyntax { Declaration: { } held } use:
                foreach (var v in held.Variables) if (v.Initializer != null) states = Effects(v.Initializer.Value, states, scope);
                return Statement(use.Statement, states, scope, ref left);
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

    private int Loop(StatementSyntax body, int states, Binding scope, ref int left, Func<int, int>? before = null)
    {
        int outerBreaks = breaks, outerContinues = continues;
        for (int seen = 0; seen != states;)
        {
            seen = states;
            if (before != null) states |= before(states);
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
        var inner = CodeModel.Strip(expression);
        states = Within(inner, states, scope);
        for (SyntaxNode at = inner; ; at = at.Parent!)
        {
            foreach (var call in unseen.At(at)) if (call.Method != null && Touches(call.Method)) states |= Enter(call.Method, states, Binding.None);
            if (at == expression) return states;
        }
    }

    private int Within(ExpressionSyntax expression, int states, Binding scope)
    {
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
            // Braces after `new` fill in the new object, not the one the game is using.
            case AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } a when IsTarget(a.Left): met.Add(a); return Effects(a.Right, states, scope);
            case AssignmentExpressionSyntax a when IsTarget(a.Left): return Set(a, states, scope);
            case RefExpressionSyntax taken when IsTarget(taken.Expression): return Lost(taken);
            case PrefixUnaryExpressionSyntax { OperatorToken.Text: "&" } taken when IsTarget(taken.Operand): return Lost(taken);
            case AssignmentExpressionSyntax a when a.Left is TupleExpressionSyntax into && into.Arguments.Any(x => IsTarget(x.Expression)):
                if (CodeModel.Strip(a.Right) is TupleExpressionSyntax from && from.Arguments.Count == into.Arguments.Count)
                    return Assign(from.Arguments[into.Arguments.ToList().FindIndex(x => IsTarget(x.Expression))].Expression, a, states, scope);
                return Lost(a);
            case PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } step when IsTarget(step.Operand): return Step(step, states, step.OperatorToken.Text == "++" ? 1 : -1);
            case PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } step when IsTarget(step.Operand): return Step(step, states, step.OperatorToken.Text == "++" ? 1 : -1);
            case InvocationExpressionSyntax call: return Call(call, states, scope);
        }
        foreach (var part in SceneLogicExtractor.Parts(expression)) states = Effects(part, states, scope);
        if (expression is BaseObjectCreationExpressionSyntax { Initializer: { } braces }) met.UnionWith(Writes(braces).Where(w => w.Parent == braces));
        if (expression is AssignmentExpressionSyntax { Left: var target } set)
            states = Any(effects.Setters(target, scope.Self), states, setter => set.IsKind(SyntaxKind.SimpleAssignmentExpression) && target is not TupleExpressionSyntax && code.IsSettled(setter.Parameters[^1])
                ? Binding.None.For(scope.Self) with { Arguments = Binding.None.Arguments.SetItem(setter.Parameters[^1], new BoundArgument(set.Right, scope)) } : Binding.None.For(scope.Self));
        if (expression is PostfixUnaryExpressionSyntax { Operand: var counted }) states = Any(effects.Setters(counted, scope.Self), states, _ => Binding.None.For(scope.Self));
        if (expression is IdentifierNameSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax && code.Symbol(expression) is IPropertySymbol { GetMethod: { } getter } property && code.IsOwn(property))
            states = Any(code.Targets(getter, (expression as MemberAccessExpressionSyntax)?.Expression, scope.Self).Select(t => t.Method).ToList(), states, _ => Binding.None.For(scope.Self));
        if (expression is BaseObjectCreationExpressionSyntax made && code.Symbol(made) is IMethodSymbol built && code.IsOwn(built))
        {
            if (Touches(built)) { states = Enter(built, states, Binding.None); }
            // A new keeper of the stage starts it over, whatever it was before. A new scene does too,
            // but that is a restart, which the graph shows as one.
            if (recording && !CodeModel.Is(built.ContainingType, "Scene") && !StaysHere(made) && SymbolEqualityComparer.Default.Equals(built.ContainingType.OriginalDefinition, variable.Symbol.ContainingType.OriginalDefinition)) return Lost(made);
        }
        return states;

        int Any(IReadOnlyList<IMethodSymbol> targets, int before, Func<IMethodSymbol, Binding> with)
        {
            var touching = targets.Where(Touches).ToList();
            if (touching.Count == 0) return before;
            return touching.Aggregate(touching.Count < targets.Count ? before : 0, (all, t) => all | Enter(t, before, with(t)));
        }
    }

    private int Lost(SyntaxNode node)
    {
        met.Add(node);
        notFollowed.Add(node.FirstAncestorOrSelf<StatementSyntax>() ?? node);
        assigned |= All;
        return All;
    }

    private int Set(AssignmentExpressionSyntax a, int states, Binding scope)
    {
        met.Add(a);
        if (a.IsKind(SyntaxKind.SimpleAssignmentExpression)) return Assign(a.Right, a, Effects(a.Right, states, scope), scope);
        if (a.OperatorToken.Text is "+=" or "-=" && code.Constant(code.Resolve(a.Right, scope).Argument.Expression) is { } by && variable.Values.All(v => v is int))
            return Step(a, states, Convert.ToInt32(by) * (a.OperatorToken.Text == "+=" ? 1 : -1));
        return Lost(a);
    }

    private int Step(SyntaxNode node, int states, int by)
    {
        met.Add(node);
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
        met.Add(node);
        if (states == 0) return 0;
        if (value is ConditionalExpressionSyntax decided && text.Known(decided.Condition, scope) is { } known)
            return Assign(known ? decided.WhenTrue : decided.WhenFalse, node, states, scope);
        if (value is ConditionalExpressionSyntax choice)
        {
            int mark = passed.Count;
            var (when, unless) = Split(choice.Condition, states, scope);
            Pass(choice.Condition, scope, negated: false);
            int yes = Assign(choice.WhenTrue, node, when, scope);
            Restore(mark);
            Pass(choice.Condition, scope, negated: true);
            int no = Assign(choice.WhenFalse, node, unless, scope);
            Restore(mark);
            return yes | no;
        }
        if (value is SwitchExpressionSyntax table)
        {
            int result = 0, remaining = states;
            foreach (var arm in table.Arms)
            {
                int entering = remaining;
                if (IsVariable(table.GoverningExpression) && Constants(arm.Pattern) is { } wanted)
                {
                    entering = Partition(remaining, wanted.Contains).Item1;
                    if (arm.WhenClause == null) remaining &= ~entering;
                }
                result |= Assign(arm.Expression, node, entering, scope);
            }
            return result;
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
        found.Add(new Found(Math.Max(0, from), to, anywhere, trigger, condition ?? Label(), passed.Distinct().ToList(), statement != null && Site(statement) >= 0 ? statement : node));
    }

    private int Call(InvocationExpressionSyntax call, int states, Binding scope)
    {
        foreach (var part in SceneLogicExtractor.Parts(call)) states = Effects(part, states, scope);
        foreach (var argument in call.ArgumentList.Arguments)
            if (argument.RefKindKeyword.RawKind is (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword && IsTarget(argument.Expression)) { met.Add(argument); states = Lost(call); }
        if (code.Symbol(call) is not IMethodSymbol method) return states;
        if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            var target = DelegateSources.Called(call);
            var (argument, symbol) = code.Resolve(target, scope);
            if (argument.Expression is AnonymousFunctionExpressionSyntax lambda) return Walk(lambda.Body, states, argument.Scope.With(scope));
            if (symbol is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } named) return code.IsOwn(named) ? Enter(named, states, scope) : states;
            int result2 = states;
            foreach (var held in delegates.Of(target).Held.Where(TouchesHeld))
                if (held.Lambda == null) foreach (var one in Reached(held.Method!)) result2 |= Enter(one, states, Binding.None.For(scope.Self));
                else if (running.Add(held.Lambda)) { result2 |= Walk(held.Lambda.Body, states, Binding.None.For(scope.Self)); running.Remove(held.Lambda); }
            return result2;
        }
        bool runsHere = code.IsOwn(method) && CodeModel.BodyOf(method) is { } body && body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(i => code.Symbol(i.Expression) is IParameterSymbol);
        if (!runsHere) foreach (var argument in call.ArgumentList.Arguments) Later(argument.Expression, scope);
        if (!code.IsOwn(method)) return states;
        var targets = code.Targets(method, CodeModel.Receiver(call), scope.Self).Where(t => Touches(t.Method) && !code.IsIterator(t.Method)).ToList();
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
        if (states == 0) { met.UnionWith(Writes(body)); return 0; }
        if (stack.Count > MaximumDepth || !stack.Add(method)) { notFollowed.Add(body.FirstAncestorOrSelf<MemberDeclarationSyntax>() ?? body); return All; }
        int asked = asking;
        if (code.IsIterator(method)) asking = states;
        int result = Walk(body, states, scope);
        asking = asked;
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
