using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

public sealed partial class SceneLogicExtractor
{
    private sealed record Pending(string Key, LogicEvent Event, EventEntry Entry);

    private readonly List<Pending> triggers = [];
    // Callbacks are read after everything that binds keys, so each knows all of its keys.
    private readonly Queue<Action> waiting = new();
    private readonly Dictionary<string, List<string>> keysByAction = [];
    private readonly Dictionary<string, string> actionByKey = [];
    // Keys the engine itself maps to a direction, by the title of their event.
    private readonly Dictionary<string, string> directions = [];
    private readonly HashSet<SyntaxNode> bound = [];
    private readonly HashSet<SyntaxNode> handled = [];
    private readonly HashSet<SyntaxNode> onButtons = [];

    private IEnumerable<(LogicEvent Event, EventEntry Entry)> Finish()
    {
        var used = new Dictionary<string, int>();
        foreach (var item in triggers)
        {
            used[item.Key] = used.GetValueOrDefault(item.Key) + 1;
            yield return (item.Event with { Id = used[item.Key] == 1 ? item.Key : $"{item.Key}#{used[item.Key]}" }, item.Entry);
        }
    }

    // Reads a call that binds input or keeps a callback. True when the call is fully accounted for.
    private bool Bind(InvocationExpressionSyntax call, IMethodSymbol method, Binding scope)
    {
        if (CodeModel.InEngine(method)) { BindEngine(call, method, scope); return true; }
        if (CodeModel.BodyOf(method) is not { } body || CodeModel.IsVirtual(method)) return false;
        var callbacks = Binding.Match(method, call.ArgumentList)
            .Where(a => a.Parameter.Type is INamedTypeSymbol { DelegateInvokeMethod.ReturnsVoid: true } && !CodeModel.ChangesScene(a.Parameter.Type)).ToList();
        if (callbacks.Count == 0) return false;
        var binds = body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .Where(nested => code.Symbol(nested) is IMethodSymbol { ContainingType.Name: "InputManager" or "ActionMapper" } api && CodeModel.InEngine(api)).ToList();
        if (binds.Count > 0)
        {
            // Only a helper that does nothing but bind can be replaced by its bindings.
            if (body.DescendantNodesAndSelf(n => n is not AnonymousFunctionExpressionSyntax).Any(n => n is StatementSyntax and not (BlockSyntax or ExpressionStatementSyntax or LocalDeclarationStatementSyntax or LocalFunctionStatementSyntax) || n is AssignmentExpressionSyntax a && effects.Changes(a.Left))) return false;
            var inner = scope.Enter(code, method, call.ArgumentList).Reread();
            foreach (var nested in binds) BindEngine(nested, (IMethodSymbol)code.Symbol(nested)!, inner, call);
            return true;
        }
        bool runsNow = body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(i => code.Symbol(i.Expression) is IParameterSymbol || i.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Invoke", Expression: var e } && code.Symbol(e) is IParameterSymbol);
        if (runsNow || !method.Name.Contains("Button", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var (parameter, callback) in callbacks)
        {
            Button(call, method, parameter, callback, scope);
            onButtons.Add(CodeModel.Strip(callback));
        }
        // The helper also puts the button on screen, so the call itself is still a step.
        return false;
    }

    // A callback handed to a helper that keeps it for an on-screen button.
    private void Button(InvocationExpressionSyntax call, IMethodSymbol method, IParameterSymbol parameter, ExpressionSyntax callback, Binding scope)
    {
        string? caption = null, note = null, tag = null;
        foreach (var (other, value) in Binding.Match(method, call.ArgumentList))
        {
            var returned = (other.Type as INamedTypeSymbol)?.DelegateInvokeMethod?.ReturnType.SpecialType;
            var body = value is LambdaExpressionSyntax { ExpressionBody: { } e } ? e : null;
            if (returned == SpecialType.System_String) caption ??= body == null ? null : text.Describe(body, scope);
            else if (returned == SpecialType.System_Boolean && !ExpressionText.IsNull(value))
                note = $"{Words.Lower(other.Name)} when {(body == null ? text.Describe(value, scope) : text.Condition(body, scope))}";
            else if (other.Type.SpecialType == SpecialType.System_String) tag ??= TagText(value, scope);
        }
        if (caption is null or "\"\"" || !caption.StartsWith('"') || caption.Contains(" if ", StringComparison.Ordinal)) caption = tag ?? Words.Lower(parameter.Name);
        string title = Words.Sentence(Words.Clip(caption.Trim('"').Trim(), 60));
        waiting.Enqueue(() => Add(TriggerKind.Button, title, note, callback, scope, null, call));
    }

    private void Listen(ExpressionSyntax callback, Binding scope, string title, SyntaxNode origin) =>
        waiting.Enqueue(() => Add(TriggerKind.Signal, title, null, callback, scope, null, origin));

    private void BindEngine(InvocationExpressionSyntax call, IMethodSymbol method, Binding scope, SyntaxNode? origin = null)
    {
        if (origin == null && !bound.Add(call)) return;
        ExpressionSyntax? Given(string name) => Binding.Argument(method, call, name);
        switch (method.Name)
        {
            case "AddAction" when Given("key") is { } key && Given("actionName") is { } action: Key(key, ActionName(action, scope)); return;
            case "MapKeys" when Given("actionName") is { } action:
                foreach (var key in call.ArgumentList.Arguments.Skip(1)) Key(key.Expression, ActionName(action, scope));
                return;
            case "MapDirections" when Given("entity") is { } moved:
                string who = text.Describe(moved, scope);
                foreach (var (way, first2, second2) in new[] { ("Up", "W", "Up"), ("Down", "S", "Down"), ("Left", "A", "Left"), ("Right", "D", "Right") })
                {
                    Bound(first2, way);
                    Bound(second2, way);
                    waiting.Enqueue(() =>
                    {
                        string title = Title(Label(way), false, null), subject = $"{who} {way.ToLowerInvariant()}";
                        var step = new ActionStep(StepKind.State, Words.Sentence($"{subject} = whether {Label(way)} is down"), Span(origin ?? call), -1, Subject: subject);
                        directions[title] = way;
                        triggers.Add(new Pending("key:" + title, new LogicEvent("", TriggerKind.Key, title, null, new LogicBlock([step]), Span(origin ?? call)) { Action = way }, new EventEntry(call.Expression, scope)));
                    });
                }
                return;
            case "OnPressed" when Given("handler") is { } pressed:
                var first = Given("key") ?? Given("actionName");
                if (first == null) return;
                waiting.Enqueue(() => Add(TriggerKind.Key, (Given("key") != null ? KeyName(first, scope) : Label(ActionName(first, scope))) + " pressed", null, pressed, scope, null, origin ?? call, Given("key") == null ? ActionName(first, scope) : null));
                return;
            case "BindPointerAction" or "MapPointerActionToComponent" when Given("eventType") is { } type && (Given("onAction") ?? Given("updateAction")) is { } onPointer:
                var (kind, _) = code.Resolve(type, scope);
                string what = text.Describe(kind.Expression, kind.Scope).ToLowerInvariant();
                var named = Given("entity") is { } pointed ? NameComponent(onPointer, pointed, scope) : scope;
                waiting.Enqueue(() => Add(TriggerKind.Pointer, "Pointer " + what switch { "press" => "pressed", "move" => "moved", "release" => "released", "cancel" => "cancelled", _ => $"event, chosen by {what}" }, null, onPointer, named, null, origin ?? call));
                return;
            case "BindAction" or "MapActionToComponent" when Given("actionName") is { } bindTo && (Given("onAction") ?? Given("updateAction")) is { } handler:
                bool? oneShot = method.Name == "BindAction" || Given("oneShot") is not { } once ? false : code.Constant(code.Resolve(once, scope).Argument.Expression) as bool?;
                var inner = Given("entity") is { } entity ? NameComponent(handler, entity, scope) : scope;
                waiting.Enqueue(() => Add(TriggerKind.Key, "", null, handler, inner, (Label(ActionName(bindTo, scope)), oneShot), origin ?? call, ActionName(bindTo, scope)));
                return;
        }

        // The engine keeps a key's first action and ignores a second one.
        void Key(ExpressionSyntax key, string action) => Bound(KeyName(key, scope), action);

        void Bound(string label, string action)
        {
            if (!actionByKey.TryAdd(label, action) && actionByKey[label] != action) return;
            if (!keysByAction.TryGetValue(action, out var keys)) keysByAction[action] = keys = [];
            if (!keys.Contains(label)) keys.Add(label);
        }
    }

    private string KeyName(ExpressionSyntax key, Binding scope)
    {
        var (argument, symbol) = code.Resolve(key, scope);
        return symbol is IFieldSymbol field ? Words.Split(field.Name) : text.Describe(argument.Expression, argument.Scope);
    }

    private string Label(string action) => keysByAction.TryGetValue(action, out var keys) ? Words.List(keys) : $"the \"{action}\" action";

    // `(c, held) => c.Up = held` is about the entity it was mapped to, not about "c".
    private Binding NameComponent(ExpressionSyntax callback, ExpressionSyntax entity, Binding scope)
    {
        var (argument, _) = code.Resolve(callback, scope);
        var first = (argument.Expression as ParenthesizedLambdaExpressionSyntax)?.ParameterList.Parameters.FirstOrDefault();
        return first != null && code.Declared(first) is { } parameter ? scope.Name(parameter, text.Describe(entity, scope)) : scope;
    }

    private string ActionName(ExpressionSyntax value, Binding scope)
    {
        var (argument, symbol) = code.Resolve(value, scope);
        if (symbol is ILocalSymbol local && code.Initializer(local) is { } built) return ActionName(built, argument.Scope);
        return code.Constant(argument.Expression) as string ?? text.Describe(argument.Expression, argument.Scope);
    }

    private void Add(TriggerKind kind, string title, string? note, ExpressionSyntax callback, Binding scope, (string Label, bool? OneShot)? key, SyntaxNode origin, string? action = null)
    {
        var (argument, symbol) = code.Resolve(callback, scope);
        var expression = CodeModel.Strip(argument.Expression);
        handled.Add(expression);
        var inner = argument.Scope.With(scope) with { Self = scope.Self ?? argument.Scope.Self };
        if (expression is InvocationExpressionSyntax made && Returned(made, inner) is { } built) (expression, inner) = built;
        LogicBlock body;
        SyntaxNode source = expression;
        EventEntry entry;
        if (expression is AnonymousFunctionExpressionSyntax lambda)
        {
            if (key is { } bound)
            {
                bool? gate = null;
                if (FlagParameter(lambda) is { } flag)
                {
                    gate = bound.OneShot == null ? null : Gate(lambda.Body, flag);
                    inner = gate is { } known ? inner.Fact(flag, known)
                        : inner.Claim(flag, bound.OneShot == true ? $"{bound.Label} was pressed" : $"{bound.Label} is down", bound.OneShot == true ? $"{bound.Label} was let go" : $"{bound.Label} is up")
                            .Name(flag, bound.OneShot == true ? $"whether {bound.Label} was pressed" : $"whether {bound.Label} is down");
                }
                title = Title(bound.Label, bound.OneShot, gate);
            }
            body = Block(lambda.Body, inner);
            entry = new EventEntry(lambda.Body, inner);
        }
        else if (symbol is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } method && code.IsOwn(method) && code.Targets(method, (expression as MemberAccessExpressionSyntax)?.Expression, scope.Self) is [var target])
        {
            var steps = new StepList();
            RunCallback(expression, method, inner, steps);
            body = steps.ToBlock();
            entry = new EventEntry(CodeModel.BodyOf(target.Method)!, Binding.None.For(scope.Self));
            if (key is { } bound) title = Title(bound.Label, bound.OneShot, null);
        }
        else
        {
            body = new LogicBlock([new ActionStep(StepKind.Code, Words.Clip(Flat(expression), 160), Span(expression), -1)]);
            entry = new EventEntry(expression, inner);
            if (key is { } bound) title = Title(bound.Label, bound.OneShot, null);
        }
        // Inside a helper the caller's line is the one worth reading.
        string id = $"{kind.ToString().ToLowerInvariant()}:{title}";
        triggers.Add(new Pending(id, new LogicEvent(id, kind, title, note, body, Span(source.SpanStart >= origin.SpanStart && source.Span.End <= origin.Span.End && source.SyntaxTree == origin.SyntaxTree ? source : origin)) { Action = action }, entry));
    }

    // `Bind("Next", OnPress(() => ...))`: the helper makes the handler, so the handler is in there.
    private (ExpressionSyntax, Binding)? Returned(InvocationExpressionSyntax call, Binding scope)
    {
        if (code.Symbol(call) is not IMethodSymbol method || !code.IsOwn(method) || CodeModel.IsVirtual(method) || CodeModel.BodyOf(method) is not { } body) return null;
        var given = body is ExpressionSyntax arrow ? [arrow] : body.DescendantNodes(n => n is not AnonymousFunctionExpressionSyntax).OfType<ReturnStatementSyntax>().Select(r => r.Expression).OfType<ExpressionSyntax>().ToList();
        return given is [var only] && CodeModel.Strip(only) is AnonymousFunctionExpressionSyntax lambda ? (lambda, scope.Enter(code, method, call.ArgumentList).Reread()) : null;
    }

    // A plain binding runs every frame with the key's state; a one-shot runs on press and again
    // on release. The handler's own test on that state decides which of those matter.
    private static string Title(string label, bool? oneShot, bool? gate) => (oneShot, gate) switch
    {
        (true, true) => label + " pressed",
        (true, false) => label + " let go",
        (true, null) => label + " pressed or let go",
        (false, true) => $"While {label} is down",
        (false, false) => $"While {label} is up",
        (false, null) => label + ", checked every frame",
        _ => label + " (the code does not show whether each press or every frame)"
    };

    // Whether the whole handler runs only when the key is down (true) or only when it is up (false).
    private bool? Gate(SyntaxNode body, ISymbol flag)
    {
        if (body is not BlockSyntax { Statements: [IfStatementSyntax { Else: null } test, ..] } block) return null;
        if (block.Statements.Count == 1)
            foreach (var term in ExpressionText.Flatten(test.Condition, SyntaxKind.LogicalAndExpression))
                if (Asks(term) is { } wanted) return wanted;
        // `if (!held || ...) return;` lets nothing past unless the key is down.
        if (Exits.IsBare(test.Statement))
            foreach (var term in ExpressionText.Flatten(test.Condition, SyntaxKind.LogicalOrExpression))
                if (Asks(term) is { } refused) return !refused;
        return null;

        bool? Asks(ExpressionSyntax term) => term is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not ? !Asks(CodeModel.Strip(not.Operand))
            : SymbolEqualityComparer.Default.Equals(code.Symbol(term), flag) ? true : null;
    }

    private IParameterSymbol? FlagParameter(AnonymousFunctionExpressionSyntax lambda)
    {
        var last = lambda switch
        {
            ParenthesizedLambdaExpressionSyntax p => p.ParameterList.Parameters.LastOrDefault(),
            SimpleLambdaExpressionSyntax s => s.Parameter,
            AnonymousMethodExpressionSyntax a => a.ParameterList?.Parameters.LastOrDefault(),
            _ => null
        };
        return last != null && code.Declared(last) is IParameterSymbol { Type.SpecialType: SpecialType.System_Boolean } flag && code.IsSettled(flag) ? flag : null;
    }
}
