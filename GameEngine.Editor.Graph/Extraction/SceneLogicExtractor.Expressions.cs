using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

public sealed partial class SceneLogicExtractor
{
    private sealed record SpawnedEntity(string Tag, bool IsLabel);

    private const string OwnCode = ", through its own code";

    // Reads one whole expression, then writes down anything in it that runs and was not put into
    // words on the way. Being quiet about code that runs is the one thing the graph must not do.
    private void Whole(ExpressionSyntax expression, Binding scope, StepList steps, Action read)
    {
        if (reading) { read(); return; }
        Scoped(() =>
        {
            reading = true;
            read();
            foreach (var node in expression.DescendantNodesAndSelf(n => n is not AnonymousFunctionExpressionSyntax))
            {
                Unseen(node, scope, steps);
                if (node is AnonymousFunctionExpressionSyntax kept)
                {
                    if (said.Add(kept) && !handled.Contains(kept) && !onButtons.Contains(kept) && effects.HasEffects(kept.Body)) Later(kept, "code kept for later, to run when something calls it", scope, steps);
                    continue;
                }
                if (node is IdentifierNameSyntax { Parent: MemberAccessExpressionSyntax whole } && whole.Name == node) continue;
                if (said.Add(node) && effects.DoesItself(node)) steps.Add(new ActionStep(StepKind.Call, "This also runs code that is not shown in its place: " + Words.Clip(Flat(node), 100), Span(node), -1));
            }
        });
    }

    private void Skip(SyntaxNode part)
    {
        foreach (var node in part.DescendantNodesAndSelf()) { said.Add(node); foreach (var call in unseen.At(node)) said.Add(call); }
    }

    // Writes down what the compiler calls at this place without the author writing a call.
    private void Unseen(SyntaxNode node, Binding scope, StepList steps, Func<ImplicitCall, bool>? only = null)
    {
        foreach (var call in unseen.At(node))
        {
            if (only?.Invoke(call) == false || !said.Add(call) || !effects.Does(call)) continue;
            string What(SyntaxNode at) => Words.Clip(at is ExpressionSyntax e ? text.Describe(e, scope) : Flat(at), 80);
            int site = node is ExpressionSyntax ? sites.Get(node, Place.Value, scope) : -1;
            if (call.Kind is Runs.Piece or Runs.Pieces or Runs.Until or Runs.Perhaps or Runs.End)
            {
                string what = call.Method == null ? What(call.Written) : Words.Lower(call.Method.MethodKind == MethodKind.PropertyGet ? call.Method.AssociatedSymbol!.Name : call.Method.Name == "GetEnumerator" ? call.Method.ContainingType.Name : call.Method.Name);
                string by = code.Symbol(node) is IMethodSymbol { MethodKind: not MethodKind.Constructor } asker ? Words.Lower(asker.Name) : "it";
                string told = call.Kind == Runs.Piece ? "Run the next piece of " + what + (node is CommonForEachStatementSyntax ? " (before every round, and once more to find the end)" : "")
                    : call.Kind == Runs.End ? $"End {what}{(node is CommonForEachStatementSyntax ? " if the loop was left early" : "")}; if it was partway, what it does afterwards runs now"
                    : call.Kind == Runs.Perhaps ? $"Give {what} to {by}, which may run pieces of it"
                    : call.Limit != null ? $"Run pieces of {what}, as many as {call.Limit} lets through"
                    : call.Kind == Runs.Until ? $"Run {what} a piece at a time, only until {by} has its answer" : "Run every piece of " + what;
                steps.Add(new ActionStep(StepKind.Call, told + (call.Method == null ? ", code that is not shown here" : ""), Span(node), site, call.Method == null ? null : MethodNode(call.Method, scope.Self)));
                continue;
            }
            if (call.Method == null) { steps.Add(new ActionStep(StepKind.Call, "This runs code that is not shown, chosen while the game runs: " + Words.Clip(Flat(node), 80), Span(node), site)); continue; }
            if (call.Kind == Runs.First && CodeModel.BodyOf(call.Method) == null)
            {
                steps.Add(new ActionStep(StepKind.Call, $"The first use of {Words.ComponentName(call.Method.ContainingType.Name)} also runs code that is not shown here", Span(node), site));
                continue;
            }
            string words = call.Kind switch
            {
                Runs.First => $"The first use of {Words.ComponentName(call.Method.ContainingType.Name)} also runs this",
                Runs.Last => $"Some time after {Words.A(Words.ComponentName(call.Method.ContainingType.Name))} is no longer used",
                Runs.Operator => "Work out " + node switch
                {
                    AssignmentExpressionSyntax a => $"{What(a.Left)} {a.OperatorToken.Text.TrimEnd('=')} {What(a.Right)}",
                    PostfixUnaryExpressionSyntax p => $"{What(p.Operand)} {p.OperatorToken.Text[0]} 1",
                    PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p => $"{What(p.Operand)} {p.OperatorToken.Text[0]} 1",
                    _ => What(node)
                },
                Runs.Conversion => $"Turn {What(node)} into {Words.A(TypeWords(call.Method.ReturnType))}",
                Runs.Read => "Work out " + (node is ElementAccessExpressionSyntax ? What(node) : Words.Lower(call.Method.AssociatedSymbol?.Name ?? call.Method.Name)),
                Runs.Write => "Set " + Words.Lower(call.Method.AssociatedSymbol?.Name ?? call.Method.Name),
                Runs.Finish => "Finish with it",
                Runs.Next => (call.Method.Name == "Dispose" ? "Finish with " : "Get the next one from ") + (node is CommonForEachStatementSyntax loop ? What(loop.Expression) : "it"),
                Runs.Text => $"Put {What(call.Written)} into words",
                Runs.Fill => "Fill in the new " + Words.ComponentName(call.Method.ContainingType.Name),
                Runs.Listen => Words.Title(call.Method.Name),
                Runs.Split => $"Take {(node is AssignmentExpressionSyntax a ? What(a.Right) : What(node))} apart",
                _ => $"This may also run {Words.ComponentName(call.Method.ContainingType.Name)} {Words.Lower(call.Method.Name)}"
            };
            steps.Add(new ActionStep(StepKind.Call, Words.Sentence(words + (call.Kind is Runs.Library or Runs.First or Runs.Last ? "" : OwnCode)), Span(node), site, MethodNode(call.Method, null)));
        }
    }

    // A change to a property whose setter does more than keep the value leads to that setter.
    private void AddSet(ActionStep step, ExpressionSyntax target, Binding scope, StepList steps)
    {
        var setters = effects.Setters(target, scope.Self);
        if (setters.Count == 0) { steps.Add(step); return; }
        var kind = step.Kind is StepKind.Timer or StepKind.Visual or StepKind.Detail ? StepKind.State : step.Kind;
        string aside = setters.All(effects.HasEffects) ? OwnCode : "";
        if (setters.Count == 1) { steps.Add(step with { Kind = kind, Text = step.Text + aside, Target = MethodNode(setters[0], scope.Self) }); return; }
        steps.Add(step with { Kind = kind, Text = step.Text + aside });
        foreach (var setter in setters) steps.Add(new ActionStep(StepKind.Call, $"{Words.Sentence(Words.Lower(setter.AssociatedSymbol!.Name))} changes, if this is {Words.A(Words.ComponentName(setter.ContainingType.Name))}", step.Source, -1, MethodNode(setter, null)));
    }

    // Writes down everything evaluating an expression does, in order. Parts that only sometimes
    // run, such as the right side of `&&`, go under the condition that decides it. `whole` is the
    // statement the expression makes up, or null when it is part of something larger.
    private void Evaluate(ExpressionSyntax? expression, SyntaxNode? whole, Place place, Binding scope, StepList steps)
    {
        if (expression == null) return;
        var outer = expression;
        Whole(outer, scope, steps, () =>
        {
            var inner = CodeModel.Strip(outer);
            Read(inner, whole, place, scope, steps);
            for (SyntaxNode at = inner; ; at = at.Parent!) { Unseen(at, scope, steps); if (at == outer) break; }
        });
    }

    private void Read(ExpressionSyntax expression, SyntaxNode? whole, Place place, Binding scope, StepList steps)
    {
        switch (expression)
        {
            case LiteralExpressionSyntax or ThisExpressionSyntax or BaseExpressionSyntax or TypeSyntax and not NameSyntax or DefaultExpressionSyntax or TypeOfExpressionSyntax or SizeOfExpressionSyntax:
                break;
            case AnonymousFunctionExpressionSyntax: break;
            case AssignmentExpressionSyntax assignment: Assign(assignment, whole, place, scope, steps); return;
            case PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } step: Count(step, step.Operand, step.OperatorToken.Text); return;
            case PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } step: Count(step, step.Operand, step.OperatorToken.Text); return;
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } both: Shortcut(both.Left, both.Right, false); break;
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalOrExpression } either: Shortcut(either.Left, either.Right, true); break;
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } fallback:
                Evaluate(fallback.Left, null, Place.Value, scope, steps);
                Under(text.Exists(fallback.Left, scope, negated: true), fallback.Right, fallback);
                break;
            case ConditionalExpressionSyntax choice: Choose(choice); break;
            case SwitchExpressionSyntax choice: ChooseArm(choice); break;
            case RefExpressionSyntax taken: Evaluate(taken.Expression, null, Place.Value, scope, steps); break;
            case ConditionalAccessExpressionSyntax access: IfThere(access); return;
            case InvocationExpressionSyntax call: Invoke(call, whole, place, scope, steps); return;
            case BaseObjectCreationExpressionSyntax created: Create(created); break;
            case ThrowExpressionSyntax fail:
                Evaluate(fail.Expression, null, Place.Value, scope, steps);
                steps.Add(new StopStep("Fail with an error", Span(fail), -1));
                return;
            case IdentifierNameSyntax or MemberAccessExpressionSyntax:
                if (expression is MemberAccessExpressionSyntax { Expression: var owner }) Evaluate(owner, null, Place.Value, scope, steps);
                said.Add(expression);
                if (code.Symbol(expression) is IPropertySymbol { GetMethod: { } getter } property && code.IsOwn(property) && effects.DoesItself(expression))
                    Run(null, getter, expression, expression, Place.Value, scope, steps);
                break;
            case QueryExpressionSyntax query:
                if (effects.HasEffects(query)) { AsCode(query, sites.Get(query, Place.Value, scope), steps); return; }
                break;
            default:
                foreach (var part in Parts(expression)) Evaluate(part, null, Place.Value, scope, steps);
                break;
        }
        if (whole != null) Detail(whole, sites.Get(whole, place, scope), steps);

        void Count(ExpressionSyntax step, ExpressionSyntax target, string sign)
        {
            said.Add(step);
            var node = whole ?? step;
            int site = sites.Get(node, whole == null ? Place.Value : place, scope);
            foreach (var part in Parts(target)) Evaluate(part, null, Place.Value, scope, steps);
            Unseen(step, scope, steps);
            Unseen(target, scope, steps);
            if (!effects.Changes(target)) { if (whole != null) Detail(node, site, steps); return; }
            string subject = text.Describe(target, scope);
            AddSet(new ActionStep(StepKind.State, Words.Sentence($"{subject} {(sign == "++" ? "+1" : "-1")}"), Span(node), site, null, subject), target, scope, steps);
        }

        void Shortcut(ExpressionSyntax left, ExpressionSyntax right, bool negated)
        {
            Evaluate(left, null, Place.Value, scope, steps);
            Under(text.Condition(left, scope, negated), right, expression!);
        }

        void Under(string condition, ExpressionSyntax part, ExpressionSyntax owner)
        {
            var inner = Nested(part);
            if (inner.Steps.Count > 0) steps.Add(new DecisionStep(null, [new LogicBranch(Words.Clip(condition, 200), false, inner, Span(owner), -1)], Span(owner), -1));
        }

        LogicBlock Nested(ExpressionSyntax part)
        {
            var inner = new StepList();
            Evaluate(part, null, Place.Value, scope, inner);
            return inner.ToBlock();
        }

        void Choose(ConditionalExpressionSyntax choice)
        {
            if (text.Known(choice.Condition, scope) is { } known) { Skip(choice.Condition); Skip(known ? choice.WhenFalse : choice.WhenTrue); Evaluate(known ? choice.WhenTrue : choice.WhenFalse, null, Place.Value, scope, steps); return; }
            Evaluate(choice.Condition, null, Place.Value, scope, steps);
            var yes = Nested(choice.WhenTrue);
            var no = Nested(choice.WhenFalse);
            if (yes.Steps.Count + no.Steps.Count == 0) return;
            var branches = new List<LogicBranch>();
            if (yes.Steps.Count > 0) branches.Add(new LogicBranch(Words.Clip(text.Condition(choice.Condition, scope), 200), false, yes, Span(choice.WhenTrue), -1));
            if (no.Steps.Count > 0) branches.Add(branches.Count > 0 ? new LogicBranch("otherwise", true, no, Span(choice.WhenFalse), -1, Meaning: text.Condition(choice.Condition, scope, negated: true))
                : new LogicBranch(Words.Clip(text.Condition(choice.Condition, scope, negated: true), 200), false, no, Span(choice.WhenFalse), -1));
            steps.Add(new DecisionStep(null, branches, Span(choice), -1));
        }

        void ChooseArm(SwitchExpressionSyntax choice)
        {
            Evaluate(choice.GoverningExpression, null, Place.Value, scope, steps);
            Unseen(choice, scope, steps);
            string subject = text.Describe(choice.GoverningExpression, scope);
            var branches = choice.Arms.Select(arm => new LogicBranch(Words.Clip($"{subject} is {(arm.Pattern is DiscardPatternSyntax ? "anything else" : text.PatternWords(arm.Pattern, scope))}"
                + (arm.WhenClause == null ? "" : " when " + text.Condition(arm.WhenClause.Condition, scope)), 200), arm.Pattern is DiscardPatternSyntax, Nested(arm.Expression), Span(arm), -1)).Where(b => b.Body.Steps.Count > 0).ToList();
            if (branches.Count > 0) steps.Add(new DecisionStep(subject, branches, Span(choice), -1));
        }

        void IfThere(ConditionalAccessExpressionSyntax access)
        {
            Evaluate(access.Expression, null, Place.Value, scope, steps);
            var inner = new StepList();
            Evaluate(access.WhenNotNull, null, Place.Value, scope, inner);
            var block = inner.ToBlock();
            var type = code.Type(access.Expression);
            if (block.Steps.Count == 0 || block.Steps.All(s => s is ActionStep { Kind: StepKind.Detail }) && whole != null) { if (whole != null) Detail(whole, sites.Get(whole, place, scope), steps); return; }
            // A missing sound system or listener is the ordinary quiet case, so it is said in passing.
            string? aside = CodeModel.Is(type, "AudioSystem") ? " (if sound is on)" : type?.TypeKind == TypeKind.Delegate ? " (if one is set)" : null;
            if (aside != null && block.Steps is [ActionStep only]) { steps.Add(only with { Text = only.Text + aside }); return; }
            steps.Add(new DecisionStep(null, [new LogicBranch(text.Exists(access.Expression, scope, false), false, block, Span(access), -1, true)], Span(whole ?? access), whole == null ? -1 : sites.Get(whole, place, scope)));
        }

        void Create(BaseObjectCreationExpressionSyntax created)
        {
            foreach (var argument in created.ArgumentList?.Arguments ?? []) Evaluate(argument.Expression, null, Place.Value, scope, steps);
            foreach (var value in created.Initializer?.Expressions ?? [])
                Evaluate(value is AssignmentExpressionSyntax set ? set.Right : value, null, Place.Value, scope, steps);
            said.Add(created);
            var constructor = code.Symbol(created) as IMethodSymbol;
            if (constructor == null || !code.IsOwn(constructor)) { if (effects.CreatingDoesMore(created)) AsCode(whole ?? created, sites.Get(whole ?? created, whole == null ? Place.Value : place, scope), steps); }
            else if (effects.CreatingDoesMore(created)) steps.Add(new ActionStep(StepKind.Call, "Make " + Words.A(Words.ComponentName(constructor.ContainingType.Name)), Span(created), sites.Get(created, Place.Value, scope), MethodNode(constructor, null)));
            HandedOver(created.ArgumentList, constructor, Words.Lower(created is ObjectCreationExpressionSyntax o ? o.Type.ToString() : "it"), scope, steps);
        }
    }

    internal static IEnumerable<ExpressionSyntax> Parts(SyntaxNode node)
    {
        foreach (var child in node.ChildNodes())
            // `{ Hull = 3 }` fills in a new value; only what it is given needs evaluating.
            if (child is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } filled) yield return filled.Right;
            else if (child is ExpressionSyntax expression) yield return expression;
            else if (child is not StatementSyntax) foreach (var inner in Parts(child)) yield return inner;
    }

    private void Assign(AssignmentExpressionSyntax a, SyntaxNode? whole, Place place, Binding scope, StepList steps)
    {
        said.Add(a);
        var node = whole ?? a;
        int Site() => sites.Get(node, whole == null ? Place.Value : place, scope);
        var left = CodeModel.Strip(a.Left);
        if (left is TupleExpressionSyntax or DeclarationExpressionSyntax) { Deconstruct(); return; }

        var target = code.Symbol(left);
        bool adds = a.IsKind(SyntaxKind.AddAssignmentExpression);
        if (target is IEventSymbol signal)
        {
            string who = left is MemberAccessExpressionSyntax m ? text.Describe(m.Expression, scope) + " " : "";
            Skip(a.Right);
            if (adds) Listen(a.Right, scope, $"When {who}{Words.Lower(signal.Name)}", a);
            if (adds) Detail(node, Site(), steps); else AsCode(node, Site(), steps);
            return;
        }
        foreach (var part in Parts(left)) Evaluate(part, null, Place.Value, scope, steps);

        var value = CodeModel.Strip(a.Right);
        if (a.IsKind(SyntaxKind.CoalesceAssignmentExpression))
        {
            var inner = new StepList();
            Evaluate(value, null, Place.Value, scope, inner);
            if (!effects.Changes(left)) { steps.AddRange(inner.ToBlock().Steps); if (whole != null) Detail(node, Site(), steps); return; }
            if (IsWiring(left, value)) { steps.AddRange(inner.ToBlock().Steps); Detail(node, Site(), steps); return; }
            string name = text.Describe(left, scope);
            AddSet(new ActionStep(KindOf(target, left), Words.Sentence(Words.Clip($"{name} = {text.Describe(value, scope)}", 160)), Span(node), -1, null, name), left, scope, inner);
            steps.Add(new DecisionStep(null, [new LogicBranch(text.Exists(left, scope, negated: true), false, inner.ToBlock(), Span(node), -1)], Span(node), Site()));
            return;
        }
        if (value is InvocationExpressionSyntax call && SpawnChain(call, scope) is { } chain)
        {
            AddSpawnChain(chain, node, whole == null ? Place.Value : place, target, scope, steps);
            return;
        }
        said.Add(value);
        if (value is AnonymousFunctionExpressionSyntax kept && effects.Setters(left, scope.Self).Count == 0)
        {
            if (effects.HasEffects(kept.Body)) Later(kept, $"code kept in {text.Describe(left, scope)}, to run when that is called", scope, steps);
            else Detail(node, Site(), steps);
            return;
        }
        int before = steps.Count;
        var targets = new List<ExpressionSyntax> { left };
        while (value is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } next && a.IsKind(SyntaxKind.SimpleAssignmentExpression)) { said.Add(next); targets.Add(CodeModel.Strip(next.Left)); value = CodeModel.Strip(next.Right); }
        Evaluate(value, null, Place.Value, scope, steps);
        Unseen(a, scope, steps);
        Unseen(left, scope, steps);
        if (!targets.Any(effects.Changes)) { if (steps.Count == before && whole != null) Detail(node, Site(), steps); return; }
        if (targets.Count == 1 && IsWiring(left, value)) { Detail(node, Site(), steps); return; }

        if (left is MemberAccessExpressionSyntax { Name.Identifier.Text: "Active" } active && CodeModel.Is(code.Type(active.Expression), "Entity"))
        {
            string who = text.Describe(active.Expression, scope);
            string words = code.Constant(value) switch { false => "Remove " + who, true => $"Keep {who} active", _ => $"Remove {who} unless {text.Condition(value, scope)}" };
            steps.Add(new ActionStep(code.Constant(value) is true ? StepKind.State : StepKind.Remove, Words.Sentence(Words.Clip(words, 160)), Span(node), Site(), null, who));
            return;
        }
        string subject = string.Join(", ", targets.Where(effects.Changes).Select(t => text.Describe(t, scope)));
        var last = targets.FirstOrDefault(t => effects.Setters(t, scope.Self).Count > 0) ?? left;
        int winds = TimerIndex.Winds(a);
        if (winds != 0 && timers.IsTimer(target)) { AddSet(new ActionStep(StepKind.Timer, (winds < 0 ? "Count down " : "Count up ") + subject, Span(node), Site(), null, subject), last, scope, steps); return; }
        var kind = KindOf(target, left);
        string? words2 = kind == StepKind.State && IsMessage(a, value) ? null : AssignText(a, kind, subject, target, value, scope);
        if (kind == StepKind.State && IsMessage(a, value)) AddSet(new ActionStep(StepKind.Say, text.Describe(value, scope), Span(node), Site(), null, subject) { Shows = shown.Of(value, scope) }, last, scope, steps);
        else if (words2 == null) AsCode(node, Site(), steps);
        else AddSet(new ActionStep(kind, Words.Sentence(Words.Clip(words2, 160)), Span(node), Site(), null, subject)
            { Shows = target?.Name == "Text" && code.Type(left)?.SpecialType == SpecialType.System_String && a.IsKind(SyntaxKind.SimpleAssignmentExpression) ? shown.Of(value, scope) : [] }, last, scope, steps);
        foreach (var other in targets.Where(t => t != last)) foreach (var setter in effects.Setters(other, scope.Self)) steps.Add(new ActionStep(StepKind.Call, Words.Sentence(text.Describe(other, scope)) + OwnCode, Span(node), -1, MethodNode(setter, scope.Self)));

        void Deconstruct()
        {
            if (left is TupleExpressionSyntax into && CodeModel.Strip(a.Right) is TupleExpressionSyntax from && into.Arguments.Count == from.Arguments.Count && into.Arguments.Any(x => effects.Changes(x.Expression)))
            {
                foreach (var part in from.Arguments) Evaluate(part.Expression, null, Place.Value, scope, steps);
                var pairs = into.Arguments.Zip(from.Arguments).Where(p => effects.Changes(p.First.Expression)).Select(p => $"{text.Describe(p.First.Expression, scope)} = {text.Describe(p.Second.Expression, scope)}");
                steps.Add(new ActionStep(StepKind.State, Words.Sentence(Words.Clip("At once: " + string.Join(", ", pairs), 160)), Span(node), Site()));
                Own();
                return;
            }
            Evaluate(a.Right, null, Place.Value, scope, steps);
            Unseen(a, scope, steps);
            if (effects.Changes(left)) AsCode(node, Site(), steps);
            else if (whole != null) Detail(node, Site(), steps);
            Own();

            void Own() { foreach (var setter in effects.Setters(left, scope.Self)) steps.Add(new ActionStep(StepKind.Call, Words.Sentence(Words.Lower(setter.AssociatedSymbol!.Name)) + " changes" + OwnCode, Span(node), -1, MethodNode(setter, scope.Self))); }
        }
    }

    // Keeping hold of what the engine handed over, or loading assets, is setup and not play.
    private bool IsWiring(ExpressionSyntax target, ExpressionSyntax value)
    {
        var type = code.Type(target);
        if (type == null) return false;
        if (type.Name is "Assets" or "EntityManager" or "InputManager" or "AudioSystem" or "SystemContainer" && CodeModel.InEngine(type) || CodeModel.ChangesScene(type)) return true;
        return code.Symbol(target) is { ContainingType: { } owner } && (CodeModel.Is(owner, "InputManager") || CodeModel.Is(owner, "RenderOptions"))
            || code.Symbol(value) is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } } && code.Symbol(target) is IFieldSymbol { IsReadOnly: true };
    }

    // Text with a space in it, given to a string member, is written for the player to read.
    private bool IsMessage(AssignmentExpressionSyntax a, ExpressionSyntax value) =>
        a.IsKind(SyntaxKind.SimpleAssignmentExpression) && code.Type(a.Left)?.SpecialType == SpecialType.System_String
        && value.DescendantNodesAndSelf().Any(n => n is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } s && s.Token.ValueText.Contains(' ')
            || n is InterpolatedStringTextSyntax t && t.TextToken.ValueText.Contains(' '));

    private string? AssignText(AssignmentExpressionSyntax a, StepKind kind, string subject, ISymbol? symbol, ExpressionSyntax value, Binding scope)
    {
        string amount = text.Describe(value, scope);
        if (!a.IsKind(SyntaxKind.SimpleAssignmentExpression))
        {
            bool plain = value is LiteralExpressionSyntax, moves = kind == StepKind.Motion && symbol?.Name == "Position" && subject.EndsWith(" position", StringComparison.Ordinal);
            bool number = code.Type(a.Left)?.SpecialType is not (SpecialType.System_String or SpecialType.System_Boolean) && code.Type(a.Left)?.TypeKind is not (TypeKind.Enum or TypeKind.Delegate);
            return a.OperatorToken.Text switch
            {
                "+=" when code.Type(a.Left)?.SpecialType == SpecialType.System_String => $"Add {amount} to the end of {subject}",
                "+=" when number && moves => $"Move {subject[..^" position".Length]} by {amount}",
                "+=" or "-=" when number && plain => $"{subject} {a.OperatorToken.Text[0]}{amount}",
                "+=" when number => amount.Contains(" if ", StringComparison.Ordinal) ? $"{subject}: add {amount}" : $"Add {amount} to {subject}",
                "-=" when number => $"Take {amount} from {subject}",
                "*=" when number => $"{subject} × {amount}",
                "/=" when number => $"{subject} ÷ {amount}",
                "|=" when code.Type(a.Left)?.SpecialType == SpecialType.System_Boolean => $"{subject} = yes if {text.Condition(value, scope)}",
                "&=" when code.Type(a.Left)?.SpecialType == SpecialType.System_Boolean => $"{subject} = no unless {text.Condition(value, scope)}",
                _ => null
            };
        }
        if (symbol?.Name == "ShouldDraw") return code.Constant(value) switch
        {
            true => "Show " + Owner(),
            false => "Hide " + Owner(),
            _ => $"Show {Owner()} while {text.Condition(value, scope)}"
        };
        if (symbol?.Name == "Tag" && CodeModel.Is(symbol.ContainingType, "Entity")) return $"{Owner()} becomes a {(code.Constant(value) is string tag ? text.Tag(tag) : amount)}";
        if (symbol?.Name == "Position" && kind == StepKind.Motion) return $"Move {Owner()} to {amount}";
        if (value is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Min" or "Max" } } clamp
            && code.Symbol(clamp)?.ContainingType?.Name == "Math" && clamp.ArgumentList.Arguments is [var first, var second])
        {
            bool atMost = code.Symbol(clamp)!.Name == "Min";
            foreach (var (own, limit) in new[] { (first, second), (second, first) })
            {
                var inner = CodeModel.Strip(own.Expression);
                string bound = $"{(atMost ? "at most" : "at least")} {text.Describe(limit.Expression, scope)}";
                if (inner is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression or (int)SyntaxKind.SubtractExpression } step && step.Left.ToString() == a.Left.ToString())
                    return CodeModel.Strip(step.Right) is LiteralExpressionSyntax ? $"{subject} {step.OperatorToken.Text}{text.Describe(step.Right, scope)} ({bound})"
                        : $"{subject}: {(step.IsKind(SyntaxKind.AddExpression) ? "add" : "take away")} {text.Describe(step.Right, scope)} ({bound})";
                if (inner.ToString() == a.Left.ToString()) return $"Keep {subject} {bound}";
            }
        }
        if (amount == subject) amount = "the one it is given";
        return code.Type(a.Left)?.TypeKind == TypeKind.Enum ? $"{subject} becomes {amount}" : $"{subject} = {amount}";

        string Owner() => a.Left is MemberAccessExpressionSyntax m ? text.Describe(m.Expression, scope) : subject;
    }

    private static StepKind KindOf(ISymbol? symbol, ExpressionSyntax target)
    {
        var owner = symbol?.ContainingType;
        if (symbol == null || owner == null) return StepKind.State;
        if (CodeModel.Is(owner, "CText") && CodeModel.InEngine(symbol) || CodeModel.Is(owner, "CAnimation") || owner.Name is "SKPaint" or "SKFont") return StepKind.Visual;
        if (symbol.Name == "Text" && symbol is IPropertySymbol { Type.SpecialType: SpecialType.System_String }) return StepKind.Visual;
        if (CodeModel.Is(owner, "CTransform")) return symbol.Name is "Scale" or "Rotation" or "Layer" ? StepKind.Visual : StepKind.Motion;
        return symbol.Name is "X" or "Y" && target is MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Position" or "Velocity" } } ? StepKind.Motion : StepKind.State;
    }

    private void Invoke(InvocationExpressionSyntax call, SyntaxNode? whole, Place place, Binding scope, StepList steps)
    {
        if (EffectIndex.IsNameOf(call)) { Skip(call); return; }
        said.Add(call);
        Call(call, whole, place, scope, steps);
        // `TryParse(text, out lives)` sets `lives` as surely as an assignment does.
        foreach (var given in call.ArgumentList.Arguments.Where(a => a.RefKindKeyword.RawKind != 0 && effects.Changes(a.Expression)))
        {
            if (!said.Add(given) || given.RefKindKeyword.IsKind(SyntaxKind.InKeyword)) continue;
            string subject = text.Describe(given.Expression, scope), by = code.Symbol(call) is IMethodSymbol method ? (code.IsOwn(method) ? "" : TypeWords(method.ContainingType) + " ") + Words.Lower(method.Name) : "it";
            var node = whole ?? call;
            AddSet(new ActionStep(StepKind.State, Words.Sentence($"{subject} {(given.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) ? "is set" : "may be changed")} by {by}"), Span(node), sites.Get(node, whole == null ? Place.Value : place, scope), null, subject), given.Expression, scope, steps);
        }
    }

    private void Call(InvocationExpressionSyntax call, SyntaxNode? whole, Place place, Binding scope, StepList steps)
    {
        var node = whole ?? call;
        int Site() => sites.Get(node, whole == null ? Place.Value : place, scope);
        if (SpawnChain(call, scope) is { } chain) { AddSpawnChain(chain, node, whole == null ? Place.Value : place, null, scope, steps); return; }
        if (code.Symbol(call) is not IMethodSymbol method)
        {
            foreach (var argument in call.ArgumentList.Arguments) Evaluate(argument.Expression, null, Place.Value, scope, steps);
            AsCode(node, Site(), steps);
            return;
        }
        if (method.MethodKind == MethodKind.DelegateInvoke) { InvokeDelegate(call, node, Site, scope, steps); return; }
        var kind = KnownCalls.Kind(method);
        if (kind == KnownCall.Wiring || kind == null && code.IsOwn(method))
            if (Bind(call, method, scope))
            {
                // Each callback is a trigger of its own.
                foreach (var callback in call.DescendantNodes().OfType<AnonymousFunctionExpressionSyntax>()) said.Add(callback);
                Detail(node, Site(), steps);
                return;
            }

        Evaluate(CodeModel.Receiver(call) is { } on && call.Expression is MemberAccessExpressionSyntax ? on : null, null, Place.Value, scope, steps);
        foreach (var argument in call.ArgumentList.Arguments)
            if (argument.RefKindKeyword.RawKind == 0) Evaluate(argument.Expression, null, Place.Value, scope, steps);

        string Argument(int index) => Binding.Argument(call, index) is { } value ? text.Describe(value, scope) : "something";
        void Add(StepKind step, string words, string? subject = null) => steps.Add(new ActionStep(step, Words.Sentence(Words.Clip(words, 160)), Span(node), Site(), null, subject));
        string receiver = CodeModel.Receiver(call) is { } owner ? text.Describe(owner, scope) : "it";
        switch (kind)
        {
            case KnownCall.Sound: Add(StepKind.Sound, "Play " + Argument(0)); return;
            case KnownCall.StopSounds: Add(StepKind.Sound, "Stop every sound"); return;
            case KnownCall.ClearWorld: Add(StepKind.Remove, "Remove every entity"); return;
            case KnownCall.Destroy: Add(StepKind.Remove, "Remove " + receiver, receiver); return;
            case KnownCall.AddComponent: AddComponent(call, method, node, Site(), scope, steps); return;
            case KnownCall.RemoveComponent:
                Add(StepKind.State, $"Take {(method.TypeArguments.Length > 0 ? Words.ComponentName(method.TypeArguments[0].Name) : Argument(0))} off {receiver}", receiver);
                return;
            case KnownCall.ChangeScene: GoToScene(call, node, Site(), steps); return;
            case KnownCall.Mutation when EffectIndex.Mutated(call, method) is { } changed:
                if (effects.IsBeingBuilt(changed)) { HandedOver(call.ArgumentList, method, "", scope, steps, "code put in " + text.Describe(changed, scope) + ", to run when that is called"); if (whole != null) Detail(node, Site(), steps); return; }
                Change(changed);
                HandedOver(call.ArgumentList, method, "", scope, steps, "code put in " + text.Describe(changed, scope) + ", to run when that is called");
                return;
            case KnownCall.Pure or KnownCall.Wiring:
                int before = steps.Count;
                HandedOver(call.ArgumentList, method, method.Name == "ForEach" ? "" : Name(method), scope, steps);
                if (whole != null && steps.Count == before) Detail(node, Site(), steps);
                return;
        }
        if (code.IsOwn(method)) Run(call, method, node, call, whole == null ? Place.Value : place, scope, steps);
        else
        {
            AsCode(node, Site(), steps);
            HandedOver(call.ArgumentList, method, Name(method), scope, steps);
        }

        void Change(ExpressionSyntax list)
        {
            string name = text.Describe(list, scope), item = Item();
            string? words = method.Name switch
            {
                "Add" or "Enqueue" or "Push" or "AddLast" or "TryAdd" when call.ArgumentList.Arguments.Count == 1 => $"Add {item} to {name}",
                "Remove" when call.ArgumentList.Arguments.Count == 1 => $"Take {item} out of {name}",
                "Clear" => "Empty " + name,
                "RemoveAll" when Binding.Argument(call, 0) is SimpleLambdaExpressionSyntax { ExpressionBody: { } match } test && code.Declared(test.Parameter) is { } each => $"Take out of {name} every one where {text.Condition(match, scope.Name(each, "it"))}",
                "RemoveAt" when Binding.Argument(call, 0) is { } at && code.Constant(at) is 0 => "Take the first one out of " + name,
                "RemoveAt" when Binding.Argument(call, 0) is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.SubtractExpression, Left: MemberAccessExpressionSyntax { Name.Identifier.Text: "Count" } counted, Right: var one } && code.Constant(one) is 1 && counted.Expression.ToString() == list.ToString() => "Take the last one out of " + name,
                "Dequeue" or "Pop" or "TryDequeue" or "TryPop" => "Take the next one out of " + name,
                _ => null
            };
            if (words == null) AsCode(node, Site(), steps); else Add(StepKind.State, words, name);
        }

        string Item()
        {
            if (Binding.Argument(call, 0) is not { } value) return "an item";
            value = CodeModel.Strip(value);
            if (value is AnonymousFunctionExpressionSyntax) return "code";
            return value is InvocationExpressionSyntax made && Spawn(made, scope) is { } entity ? entity.Tag : Words.Clip(text.Describe(value, scope), 60);
        }

        static string Name(IMethodSymbol method) => (method.ContainingType == null ? "" : Words.ComponentName(method.ContainingType.Name) + " ") + Words.Lower(method.Name);
    }

    private void AddComponent(InvocationExpressionSyntax call, IMethodSymbol method, SyntaxNode node, int site, Binding scope, StepList steps)
    {
        var owner = CodeModel.Receiver(call);
        // `player.With(...).With(...)` hands the same player along.
        while (owner != null && CodeModel.Strip(owner) is InvocationExpressionSyntax passed && code.Symbol(passed) is IMethodSymbol { Name: "With" } with && KnownCalls.Kind(with) == KnownCall.AddComponent) owner = CodeModel.Receiver(passed);
        string component = ComponentGiven(call, method);
        var made = owner != null && code.Symbol(CodeModel.Strip(owner)) is { } handle && code.HoldsOneValue(handle) ? spawnedAt.GetValueOrDefault(handle) : null;
        int index = made == null ? -1 : steps.FindLast(s => s is ActionStep { Kind: StepKind.Spawn } spawn && spawn.Source == made);
        if (index >= 0 && steps.IsCertainSince(index))
        {
            var spawn = (ActionStep)steps[index];
            var text = call.ArgumentList.Arguments.Select(a => CodeModel.Strip(a.Expression)).OfType<BaseObjectCreationExpressionSyntax>().FirstOrDefault(c => CodeModel.Is(code.Type(c), "CText"))?.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
            steps[index] = spawn with { Extra = spawn.Extra == null ? "with " + component : spawn.Extra + ", " + component, Shows = text == null ? spawn.Shows : [.. spawn.Shows, .. shown.Of(text, scope)] };
            return;
        }
        steps.Add(new ActionStep(StepKind.State, Words.Sentence($"Give {(owner == null ? "it" : text.Describe(owner, scope))} {component}"), Span(node), site));
    }

    private void AddSpawn(InvocationExpressionSyntax call, SpawnedEntity spawned, SyntaxNode node, Place place, ISymbol? handle, Binding scope, StepList steps)
    {
        said.Add(call);
        foreach (var argument in call.ArgumentList.Arguments) Evaluate(argument.Expression, null, Place.Value, scope, steps);
        if (handle != null) spawnedAt[handle] = Span(node);
        steps.Add(new ActionStep(spawned.IsLabel ? StepKind.Visual : StepKind.Spawn, (spawned.IsLabel ? "Put up text: " : "Spawn ") + spawned.Tag, Span(node), sites.Get(node, place, scope),
            code.Symbol(call) is IMethodSymbol helper && code.IsOwn(helper) && effects.KeepsWhatItSpawns(helper) ? MethodNode(helper, scope.Self) : null, spawned.Tag) { Shows = spawned.IsLabel && code.Symbol(call) is IMethodSymbol label ? LabelTexts(call, label, scope) : [] });
    }

    // `Label("title", "EMBERBROOK", ...)` makes a text out of what it is given.
    private IReadOnlyList<ShownText> LabelTexts(InvocationExpressionSyntax call, IMethodSymbol helper, Binding scope)
    {
        for (int hops = 0; hops < 4 && CodeModel.BodyOf(helper) is { } body; hops++)
        {
            scope = scope.Enter(code, helper, call.ArgumentList);
            if (body.DescendantNodesAndSelf().OfType<BaseObjectCreationExpressionSyntax>().FirstOrDefault(c => CodeModel.Is(code.Type(c), "CText"))?.ArgumentList?.Arguments.FirstOrDefault()?.Expression is { } made) return shown.Of(made, scope);
            if (body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault(c => code.Symbol(c) is IMethodSymbol m && code.IsOwn(m) && effects.TagParameter(m) != null) is not { } inner) break;
            (call, helper) = (inner, (IMethodSymbol)code.Symbol(inner)!);
        }
        return [];
    }

    private sealed record Chain(InvocationExpressionSyntax Root, SpawnedEntity Entity, IReadOnlyList<InvocationExpressionSyntax> Parts);

    // `CreateEntity("coin").With(...).With(...)` makes one entity, however long it gets.
    private Chain? SpawnChain(InvocationExpressionSyntax call, Binding scope)
    {
        var parts = new List<InvocationExpressionSyntax>();
        while (Spawn(call, scope) is null)
        {
            if (code.Symbol(call) is not IMethodSymbol { Name: "With" } method || KnownCalls.Kind(method) != KnownCall.AddComponent) return null;
            if (CodeModel.Receiver(call) is not { } owner || CodeModel.Strip(owner) is not InvocationExpressionSyntax inner) return null;
            parts.Insert(0, call);
            call = inner;
        }
        return new Chain(call, Spawn(call, scope)!, parts);
    }

    private void AddSpawnChain(Chain chain, SyntaxNode node, Place place, ISymbol? handle, Binding scope, StepList steps)
    {
        AddSpawn(chain.Root, chain.Entity, node, place, handle, scope, steps);
        int at = steps.Count - 1;
        foreach (var part in chain.Parts)
        {
            said.Add(part);
            foreach (var argument in part.ArgumentList.Arguments) Evaluate(argument.Expression, null, Place.Value, scope, steps);
            string component = ComponentGiven(part, (IMethodSymbol)code.Symbol(part)!);
            var spawn = (ActionStep)steps[at];
            steps[at] = spawn with { Extra = spawn.Extra == null ? "with " + component : spawn.Extra + ", " + component };
        }
    }

    private string ComponentGiven(InvocationExpressionSyntax call, IMethodSymbol method) =>
        Words.ComponentName(method.TypeArguments.Length > 0 && call.ArgumentList.Arguments.Count == 0 ? method.TypeArguments[0].Name
            : Binding.Argument(call, 0) is { } added ? code.Type(added)?.Name ?? "component" : "component");

    private SpawnedEntity? Spawn(InvocationExpressionSyntax call, Binding scope)
    {
        if (code.Symbol(call) is not IMethodSymbol method) return null;
        if (EffectIndex.IsCreateEntity(method)) return Binding.Argument(call, 0) is { } given ? new(TagText(given, scope), false) : null;
        if (!code.IsOwn(method) || effects.TagParameter(method) is not { } parameter) return null;
        foreach (var (candidate, value) in Binding.Match(method, call.ArgumentList))
            if (SymbolEqualityComparer.Default.Equals(candidate, parameter)) return new(TagText(value, scope), effects.BuildsText(method));
        return null;
    }

    private string TagText(ExpressionSyntax value, Binding scope)
    {
        var (argument, symbol) = code.Resolve(value, scope);
        if (code.Constant(argument.Expression) is string tag) return text.Tag(tag);
        if (symbol is IParameterSymbol) return Words.Lower(symbol.Name);
        return argument.Expression switch
        {
            BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression, Left: var left } when code.Constant(left) is string prefix => text.Tag(prefix.TrimEnd(':', '-', '_', ' ')) + " …",
            InterpolatedStringExpressionSyntax s => string.Concat(s.Contents.Select(c => c is InterpolatedStringTextSyntax ? text.Tag(c.ToString()) : "…")),
            _ => text.Describe(argument.Expression, argument.Scope)
        };
    }

    // Shows a call to the project's own code as the method, or methods, it can reach.
    private void Run(InvocationExpressionSyntax? call, IMethodSymbol method, SyntaxNode node, ExpressionSyntax expression, Place place, Binding scope, StepList steps)
    {
        var receiver = call == null ? (expression as MemberAccessExpressionSyntax)?.Expression : CodeModel.Receiver(call);
        var targets = code.Targets(method, receiver, scope.Self);
        int site = sites.Get(node, place, scope);
        string words = CallText(call, method, scope);
        if (targets.Count > 0 && targets.All(t => code.IsIterator(t.Method)))
        {
            // Nothing of it runs here. Where it does run, that place says so.
            if (targets.Any(t => effects.HasEffects(t.Method)))
                steps.Add(new ActionStep(StepKind.Call, $"Start {char.ToLowerInvariant(words[0])}{words[1..]}; {(sequences.IsEverAsked(expression) ? "it runs a piece each time it is asked" : "nothing ever asks it, so none of it runs")}", Span(node), site));
            else if (node is StatementSyntax) Detail(node, site, steps);
            HandedOver(call?.ArgumentList, method, Words.Lower(method.Name), scope, steps);
            return;
        }
        if (call != null && targets is [var alone] && alone.Method.IsAsync && !IsAwaited(call) && effects.HasEffects(alone.Method)) words = $"Start {char.ToLowerInvariant(words[0])}{words[1..]}; the rest of it runs after its first wait";
        if (targets.Count == 0) steps.Add(new ActionStep(StepKind.Call, words + ", code that is not shown here", Span(node), site));
        else if (targets.Count == 1)
        {
            if (!effects.HasEffects(targets[0].Method)) { if (node is StatementSyntax || place != Place.Value) Detail(node, site, steps); }
            else steps.Add(Step(targets[0].Method, site));
        }
        else if (targets.Any(t => effects.HasEffects(t.Method)))
        {
            string who = receiver == null ? "this" : text.Describe(receiver, scope);
            steps.Add(new DecisionStep(who, targets.Select(t => new LogicBranch($"{who} is {Words.List(t.Types.Select(x => "a " + Words.Lower(x.Name)).ToList())}", false, new LogicBlock([Step(t.Method, -1)]), Span(node), -1)).ToList(), Span(node), site));
        }
        else if (node is StatementSyntax) Detail(node, site, steps);
        HandedOver(call?.ArgumentList, method, Words.Lower(method.Name), scope, steps);

        ActionStep Step(IMethodSymbol target, int at)
        {
            string id = MethodNode(target, scope.Self);
            return new ActionStep(methods[id].IsCosmetic ? StepKind.Visual : StepKind.Call, words, Span(node), at, id);
        }
    }

    private static bool IsAwaited(InvocationExpressionSyntax call)
    {
        SyntaxNode at = call;
        while (at.Parent is ParenthesizedExpressionSyntax or MemberAccessExpressionSyntax { Name.Identifier.Text: "ConfigureAwait" } or InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ConfigureAwait" } }) at = at.Parent;
        return at.Parent is AwaitExpressionSyntax;
    }

    private string CallText(InvocationExpressionSyntax? call, IMethodSymbol method, Binding scope)
    {
        string name = method.MethodKind == MethodKind.PropertyGet ? "Work out " + Words.Lower(method.AssociatedSymbol!.Name) : Words.Title(method.Name);
        if (call == null) return name;
        var given = Binding.Match(method, call.ArgumentList)
            .Where(a => !IsPlumbing(a.Parameter.Type) && a.Parameter.Type.TypeKind != TypeKind.Delegate
                && a.Expression is not (DeclarationExpressionSyntax or AnonymousFunctionExpressionSyntax) && !TimerIndex.IsDelta(a.Expression))
            .Select(a => a.Expression.IsKind(SyntaxKind.TrueLiteralExpression) ? Words.Lower(a.Parameter.Name) + ": yes"
                : a.Expression.IsKind(SyntaxKind.FalseLiteralExpression) ? Words.Lower(a.Parameter.Name) + ": no"
                : a.Parameter.Type.SpecialType == SpecialType.System_String && text.Describe(a.Expression, scope).Trim('"') is { Length: > 28 } sentence ? $"\"{Words.Clip(sentence, 28)}\""
                : text.Describe(a.Expression, scope))
            .Where(t => t.Length > 0).ToList();
        var shown = given.Where(t => t.Length <= 34).Take(3).ToList();
        if (shown.Count < given.Count) shown.Add("…");
        return shown.Count == 0 ? name : $"{name} ({string.Join(", ", shown)})";
    }

    private static bool IsPlumbing(ITypeSymbol type) =>
        type.Name is "EntityManager" or "InputManager" or "SystemContainer" or "AudioSystem" or "Assets" or "CollisionEvent" or "PhysicsSystem" && CodeModel.InEngine(type);

    private void InvokeDelegate(InvocationExpressionSyntax call, SyntaxNode node, Func<int> site, Binding scope, StepList steps)
    {
        foreach (var argument in call.ArgumentList.Arguments) Evaluate(argument.Expression, null, Place.Value, scope, steps);
        var target = DelegateSources.Called(call);
        if (CodeModel.Strip(target) is InvocationExpressionSyntax or ElementAccessExpressionSyntax) Evaluate(target, null, Place.Value, scope, steps);
        if (CodeModel.ChangesScene(code.Type(target))) { GoToScene(call, node, site(), steps); return; }
        var (argument2, symbol) = code.Resolve(target, scope);
        if (argument2.Expression is AnonymousFunctionExpressionSyntax lambda) steps.AddRange(Block(lambda.Body, argument2.Scope.With(scope)).Steps);
        else if (symbol is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } method && code.IsOwn(method)) RunCallback(argument2.Expression, method, argument2.Scope, steps);
        else RunHeld(target, node, site(), scope, steps);
    }

    // Runs whatever a variable holds: everything the game ever puts there, and a plain word when
    // that may not be all of it.
    private void RunHeld(ExpressionSyntax target, SyntaxNode node, int site, Binding scope, StepList steps)
    {
        string name = text.Describe(target, scope), run = "Run " + name;
        var (held, open) = delegates.Of(target);
        var doing = held.Where(h => h.Lambda != null ? effects.HasEffects(h.Lambda.Body) : code.IsOwn(h.Method) ? effects.HasEffects(h.Method!) : KnownCalls.Kind(h.Method!) != KnownCall.Pure).ToList();
        if (doing.Count == 0 && !open) { if (node is StatementSyntax) Detail(node, site, steps); return; }
        if (doing is [var only] && held.Count == 1 && !open) { steps.Add(Lead(only, run, site)); return; }
        if (doing.Count == 0) { steps.Add(new ActionStep(StepKind.Call, run + ", code that is not shown here", Span(node), site)); return; }
        var branches = doing.Take(8).Select(h => new LogicBranch($"{name} holds {Named(h)}", false, new LogicBlock([Lead(h, h.Method == null ? "Run it" : Words.Title(h.Method.Name), -1)]), Span(h.Written), -1)).ToList();
        if (open || doing.Count > 8) branches.Add(new LogicBranch($"{name} holds something else", false, new LogicBlock([new ActionStep(StepKind.Call, "Run code that is not shown here", Span(node), -1)]), Span(node), -1));
        steps.Add(new DecisionStep(null, branches, Span(node), site));

        ActionStep Lead(HeldCode one, string words, int at)
        {
            if (one.Lambda != null) return new ActionStep(StepKind.Call, words, Span(node), at, KeptNode(one.Lambda, name));
            var targets = code.IsOwn(one.Method) ? code.Targets(one.Method!, (one.Written as MemberAccessExpressionSyntax)?.Expression, null) : [];
            if (targets.Count == 1 && code.IsIterator(targets[0].Method)) return new ActionStep(StepKind.Call, $"Start {Words.Lower(one.Method!.Name)}; it runs a piece each time it is asked", Span(node), at);
            return targets.Count == 1 ? new ActionStep(StepKind.Call, words, Span(node), at, MethodNode(targets[0].Method, scope.Self)) : new ActionStep(StepKind.Call, words + ", code that is not shown here", Span(node), at);
        }

        string Named(HeldCode one) => one.Method != null ? Words.Lower(one.Method.Name) : "the code at line " + Span(one.Written).StartLine;
    }

    // A method named as a callback: counted where the name is given, since that belongs to one caller.
    private void RunCallback(ExpressionSyntax name, IMethodSymbol method, Binding scope, StepList steps)
    {
        var targets = code.Targets(method, (name as MemberAccessExpressionSyntax)?.Expression, scope.Self);
        // The tracer never touches the name itself: a delegate made some other way is another
        // delegate, and `-=` would miss it. The method's own count serves when this is its only use.
        int site = targets is [var counted] && delegates.OnlyUse(method, name) && CodeModel.BodyOf(counted.Method) is { } entered ? sites.Get(entered, Place.Body, scope) : -1;
        string words = Words.Title(method.Name);
        if (targets.Count != 1) { steps.Add(new ActionStep(StepKind.Call, words, Span(name), site)); return; }
        if (code.IsIterator(targets[0].Method)) { steps.Add(new ActionStep(StepKind.Call, $"Start {Words.Lower(method.Name)}; it runs a piece each time it is asked", Span(name), -1)); return; }
        if (!effects.HasEffects(targets[0].Method)) { Detail(name, site, steps); return; }
        string id = MethodNode(targets[0].Method, scope.Self);
        steps.Add(new ActionStep(methods[id].IsCosmetic ? StepKind.Visual : StepKind.Call, words, Span(name), site, id));
    }

    // Lambdas and method names passed along run at a time this code does not decide.
    private void HandedOver(ArgumentListSyntax? arguments, IMethodSymbol? method, string who, Binding scope, StepList steps, string? aside = null)
    {
        string words = aside ?? $"code given to {who}, which decides when it runs";
        if (aside == null && arguments?.Parent is InvocationExpressionSyntax wrap && sequences.IsWrapper(wrap))
            words = $"code given to {Words.Lower(method!.Name)}, which runs it only for values that are asked for" + (sequences.IsEverAsked(wrap) ? "" : "; nothing ever asks, so none of it runs");
        foreach (var argument in arguments?.Arguments ?? [])
        {
            var value = CodeModel.Strip(argument.Expression);
            // A callback given a name first is still the same callback.
            if (value is IdentifierNameSyntax && code.Symbol(value) is ILocalSymbol && CodeModel.Strip(code.Resolve(value, scope).Argument.Expression) is AnonymousFunctionExpressionSyntax named2) value = named2;
            if (onButtons.Contains(value)) continue;
            said.Add(value);
            if (value is AnonymousFunctionExpressionSyntax lambda)
            {
                if (!effects.HasEffects(lambda.Body)) continue;
                if (method is { Name: "ForEach" } && !code.IsOwn(method)) steps.Add(new LoopStep("For each of them", Block(lambda.Body, scope), false, Span(lambda), sites.Get(lambda, Place.Body, scope)));
                else Later(lambda, words, scope, steps);
            }
            else if (code.ConvertedType(value)?.TypeKind == TypeKind.Delegate && code.Symbol(value) is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } named && value is not InvocationExpressionSyntax && code.IsOwn(named) && effects.HasEffects(named))
            {
                var inner = new StepList();
                RunCallback(value, named, scope, inner);
                steps.Add(new CallbackStep(words, inner.ToBlock(), Span(value), -1));
            }
        }
    }

    private void Later(AnonymousFunctionExpressionSyntax lambda, string words, Binding scope, StepList steps) =>
        steps.Add(new CallbackStep(words, Block(lambda.Body, scope), Span(lambda), sites.Get(lambda, Place.Body, scope)));

    private void GoToScene(InvocationExpressionSyntax call, SyntaxNode node, int site, StepList steps)
    {
        var next = Binding.Argument(call, 0);
        var type = next == null ? null : code.Type(next);
        string words = next == null || ExpressionText.IsNull(next) || next is ThisExpressionSyntax ? "Restart this scene"
            : next is not BaseObjectCreationExpressionSyntax ? "Go to " + (type?.TypeKind == TypeKind.Class && type.Name != "Scene" ? Words.Lower(type.Name) : "the scene in " + text.Describe(next, Binding.None))
            : SymbolEqualityComparer.Default.Equals(type, scene) ? "Restart this scene" : "Go to " + Words.Lower(type?.Name ?? "another scene");
        // The scene's own helper refuses once the scene is on its way out.
        string aside = code.Symbol(call) is IMethodSymbol { ContainingType.Name: "Scene" } ? " (unless this scene is already being left)" : "";
        steps.Add(new ActionStep(StepKind.Scene, words + aside, Span(node), site));
    }
}
