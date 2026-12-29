using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

public sealed partial class SceneLogicExtractor
{
    private sealed record SpawnedEntity(string Tag, bool IsLabel);

    // Writes down everything evaluating an expression does, in order. Parts that only sometimes
    // run, such as the right side of `&&`, go under the condition that decides it. `whole` is the
    // statement the expression makes up, or null when it is part of something larger.
    private void Evaluate(ExpressionSyntax? expression, SyntaxNode? whole, Place place, Binding scope, StepList steps)
    {
        if (expression == null) return;
        expression = CodeModel.Strip(expression);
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
            case ConditionalAccessExpressionSyntax access: IfThere(access); return;
            case InvocationExpressionSyntax call: Invoke(call, whole, place, scope, steps); return;
            case BaseObjectCreationExpressionSyntax created: Create(created); break;
            case ThrowExpressionSyntax fail:
                Evaluate(fail.Expression, null, Place.Value, scope, steps);
                steps.Add(new StopStep("Fail with an error", Span(fail), -1));
                return;
            case IdentifierNameSyntax or MemberAccessExpressionSyntax:
                if (expression is MemberAccessExpressionSyntax { Expression: var owner }) Evaluate(owner, null, Place.Value, scope, steps);
                if (code.Symbol(expression) is IPropertySymbol { GetMethod: { } getter } property && code.IsOwn(property) && CodeModel.BodyOf(getter) != null && effects.HasEffects(getter))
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
            var node = whole ?? step;
            int site = sites.Get(node, whole == null ? Place.Value : place, scope);
            foreach (var part in Parts(target)) Evaluate(part, null, Place.Value, scope, steps);
            if (!effects.Changes(target)) { if (whole != null) Detail(node, site, steps); return; }
            string subject = text.Describe(target, scope);
            steps.Add(new ActionStep(StepKind.State, Words.Sentence($"{subject} {(sign == "++" ? "+1" : "-1")}"), Span(node), site, SetterNode(target), subject));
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
            if (text.Known(choice.Condition, scope) is { } known) { Evaluate(known ? choice.WhenTrue : choice.WhenFalse, null, Place.Value, scope, steps); return; }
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
            var constructor = code.Symbol(created) as IMethodSymbol;
            if (constructor == null || !code.IsOwn(constructor)) { if (effects.CreatingDoesMore(created)) AsCode(whole ?? created, sites.Get(whole ?? created, whole == null ? Place.Value : place, scope), steps); }
            else if (CodeModel.BodyOf(constructor) != null && effects.CreatingDoesMore(created)) steps.Add(new ActionStep(StepKind.Call, "Make a " + Words.Lower(constructor.ContainingType.Name), Span(created), sites.Get(created, Place.Value, scope), MethodNode(constructor, null)));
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

    private string? SetterNode(ExpressionSyntax target) => effects.Setter(target) is { } setter && !CodeModel.IsVirtual(setter) ? MethodNode(setter, null) : null;

    private void Assign(AssignmentExpressionSyntax a, SyntaxNode? whole, Place place, Binding scope, StepList steps)
    {
        var node = whole ?? a;
        int Site() => sites.Get(node, whole == null ? Place.Value : place, scope);
        var left = CodeModel.Strip(a.Left);
        if (left is TupleExpressionSyntax or DeclarationExpressionSyntax) { Deconstruct(); return; }

        var target = code.Symbol(left);
        bool adds = a.IsKind(SyntaxKind.AddAssignmentExpression);
        if (target is IEventSymbol signal)
        {
            string who = left is MemberAccessExpressionSyntax m ? text.Describe(m.Expression, scope) + " " : "";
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
            inner.Add(new ActionStep(KindOf(target, left), Words.Sentence(Words.Clip($"{name} = {text.Describe(value, scope)}", 160)), Span(node), -1, SetterNode(left), name));
            steps.Add(new DecisionStep(null, [new LogicBranch(text.Exists(left, scope, negated: true), false, inner.ToBlock(), Span(node), -1)], Span(node), Site()));
            return;
        }
        if (value is InvocationExpressionSyntax call && SpawnChain(call, scope) is { } chain)
        {
            AddSpawnChain(chain, node, whole == null ? Place.Value : place, target, scope, steps);
            return;
        }
        if (value is AnonymousFunctionExpressionSyntax kept)
        {
            if (effects.HasEffects(kept.Body)) Later(kept, $"code kept in {text.Describe(left, scope)}, to run when that is called", scope, steps);
            else Detail(node, Site(), steps);
            return;
        }
        int before = steps.Count;
        var targets = new List<ExpressionSyntax> { left };
        while (value is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } next && a.IsKind(SyntaxKind.SimpleAssignmentExpression)) { targets.Add(CodeModel.Strip(next.Left)); value = CodeModel.Strip(next.Right); }
        Evaluate(value, null, Place.Value, scope, steps);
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
        int winds = TimerIndex.Winds(a);
        if (winds != 0 && timers.IsTimer(target)) { steps.Add(new ActionStep(StepKind.Timer, (winds < 0 ? "Count down " : "Count up ") + subject, Span(node), Site(), null, subject)); return; }
        var kind = KindOf(target, left);
        string? words2 = kind == StepKind.State && IsMessage(a, value) ? null : AssignText(a, kind, subject, target, value, scope);
        if (kind == StepKind.State && IsMessage(a, value)) steps.Add(new ActionStep(StepKind.Say, text.Describe(value, scope), Span(node), Site(), SetterNode(left), subject));
        else if (words2 == null) AsCode(node, Site(), steps);
        else steps.Add(new ActionStep(kind, Words.Sentence(Words.Clip(words2, 160)), Span(node), Site(), SetterNode(left), subject));

        void Deconstruct()
        {
            if (left is TupleExpressionSyntax into && CodeModel.Strip(a.Right) is TupleExpressionSyntax from && into.Arguments.Count == from.Arguments.Count && into.Arguments.Any(x => effects.Changes(x.Expression)))
            {
                foreach (var part in from.Arguments) Evaluate(part.Expression, null, Place.Value, scope, steps);
                var pairs = into.Arguments.Zip(from.Arguments).Where(p => effects.Changes(p.First.Expression)).Select(p => $"{text.Describe(p.First.Expression, scope)} = {text.Describe(p.Second.Expression, scope)}");
                steps.Add(new ActionStep(StepKind.State, Words.Sentence(Words.Clip("At once: " + string.Join(", ", pairs), 160)), Span(node), Site()));
                return;
            }
            Evaluate(a.Right, null, Place.Value, scope, steps);
            if (effects.Changes(left)) AsCode(node, Site(), steps);
            else if (whole != null) Detail(node, Site(), steps);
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
        if (EffectIndex.IsNameOf(call)) return;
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
            if (Bind(call, method, scope)) { Detail(node, Site(), steps); return; }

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
                if (effects.IsBeingBuilt(changed)) { if (whole != null) Detail(node, Site(), steps); return; }
                Change(changed);
                HandedOver(call.ArgumentList, method, "", scope, steps);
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
            return value is InvocationExpressionSyntax made && Spawn(made, scope) is { } entity ? entity.Tag : Words.Clip(text.Describe(value, scope), 60);
        }

        static string Name(IMethodSymbol method) => (method.ContainingType == null ? "" : Words.Lower(method.ContainingType.Name) + " ") + Words.Lower(method.Name);
    }

    private void AddComponent(InvocationExpressionSyntax call, IMethodSymbol method, SyntaxNode node, int site, Binding scope, StepList steps)
    {
        var owner = CodeModel.Receiver(call);
        string component = ComponentGiven(call, method);
        string? tag = owner != null && code.Symbol(CodeModel.Strip(owner)) is { } handle ? spawnNames.GetValueOrDefault(handle)
            : owner != null && steps.FindLast(s => s is ActionStep { Kind: StepKind.Spawn }) is >= 0 and var latest && Chained(owner) ? ((ActionStep)steps[latest]).Subject : null;
        int index = steps.FindLast(s => s is ActionStep { Kind: StepKind.Spawn } spawn && spawn.Subject == tag);
        if (tag != null && index >= 0 && steps.IsCertainSince(index))
        {
            var spawn = (ActionStep)steps[index];
            steps[index] = spawn with { Extra = spawn.Extra == null ? "with " + component : spawn.Extra + ", " + component };
            return;
        }
        steps.Add(new ActionStep(StepKind.State, Words.Sentence($"Give {(owner == null ? "it" : text.Describe(owner, scope))} {component}"), Span(node), site));

        bool Chained(ExpressionSyntax receiver) => CodeModel.Strip(receiver) is InvocationExpressionSyntax inner && (Spawn(inner, scope) != null || CodeModel.Receiver(inner) is { } further && Chained(further));
    }

    private void AddSpawn(InvocationExpressionSyntax call, SpawnedEntity spawned, SyntaxNode node, Place place, ISymbol? handle, Binding scope, StepList steps)
    {
        foreach (var argument in call.ArgumentList.Arguments) Evaluate(argument.Expression, null, Place.Value, scope, steps);
        if (handle != null) spawnNames[handle] = spawned.Tag;
        steps.Add(new ActionStep(spawned.IsLabel ? StepKind.Visual : StepKind.Spawn, (spawned.IsLabel ? "Put up text: " : "Spawn ") + spawned.Tag, Span(node), sites.Get(node, place, scope),
            code.Symbol(call) is IMethodSymbol helper && code.IsOwn(helper) && effects.KeepsWhatItSpawns(helper) ? MethodNode(helper, scope.Self) : null, spawned.Tag));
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
        if (targets.Count == 0) steps.Add(new ActionStep(StepKind.Call, words, Span(node), site));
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
        var target = call.Expression switch
        {
            MemberBindingExpressionSyntax => CodeModel.Receiver(call),
            MemberAccessExpressionSyntax { Name.Identifier.Text: "Invoke" } invoke => invoke.Expression,
            _ => call.Expression
        } ?? call.Expression;
        if (CodeModel.ChangesScene(code.Type(target))) { GoToScene(call, node, site(), steps); return; }
        var (argument2, symbol) = code.Resolve(target, scope);
        if (argument2.Expression is AnonymousFunctionExpressionSyntax lambda) steps.AddRange(Block(lambda.Body, argument2.Scope.With(scope)).Steps);
        else if (symbol is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } method && code.IsOwn(method)) RunCallback(argument2.Expression, method, argument2.Scope, steps);
        else if (code.Symbol(call) is IMethodSymbol { ReturnsVoid: true } || node is StatementSyntax) steps.Add(new ActionStep(StepKind.Call, "Run " + text.Describe(target, scope), Span(node), site()));
    }

    // A method named as a callback: counted where the name is given, since that belongs to one caller.
    private void RunCallback(ExpressionSyntax name, IMethodSymbol method, Binding scope, StepList steps)
    {
        var targets = code.Targets(method, (name as MemberAccessExpressionSyntax)?.Expression, scope.Self);
        int site = sites.Get(name, Place.Callback, scope);
        string words = Words.Title(method.Name);
        if (targets.Count != 1) { steps.Add(new ActionStep(StepKind.Call, words, Span(name), site)); return; }
        if (!effects.HasEffects(targets[0].Method)) { Detail(name, site, steps); return; }
        string id = MethodNode(targets[0].Method, scope.Self);
        steps.Add(new ActionStep(methods[id].IsCosmetic ? StepKind.Visual : StepKind.Call, words, Span(name), site, id));
    }

    // Lambdas and method names passed along run at a time this code does not decide.
    private void HandedOver(ArgumentListSyntax? arguments, IMethodSymbol? method, string who, Binding scope, StepList steps)
    {
        foreach (var argument in arguments?.Arguments ?? [])
        {
            var value = CodeModel.Strip(argument.Expression);
            if (onButtons.Contains(value)) continue;
            if (value is AnonymousFunctionExpressionSyntax lambda)
            {
                if (!effects.HasEffects(lambda.Body)) continue;
                if (method is { Name: "ForEach" } && !code.IsOwn(method)) steps.Add(new LoopStep("For each of them", Block(lambda.Body, scope), false, Span(lambda), sites.Get(lambda, Place.Body, scope)));
                else Later(lambda, $"code given to {who}, which decides when it runs", scope, steps);
            }
            else if (code.ConvertedType(value)?.TypeKind == TypeKind.Delegate && code.Symbol(value) is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } named && value is not InvocationExpressionSyntax && code.IsOwn(named) && effects.HasEffects(named))
            {
                var inner = new StepList();
                RunCallback(value, named, scope, inner);
                steps.Add(new CallbackStep($"code given to {who}, which decides when it runs", inner.ToBlock(), Span(value), -1));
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
