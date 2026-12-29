using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

public sealed record ExtractedScene(SceneLogic Logic, IReadOnlyDictionary<SyntaxNode, int> Sites);

// Reads a scene's C# into events, conditions and effects. C# is the only input, so the result
// cannot drift from the game; whatever is not recognised is kept as a Setup step and counted.
public sealed class SceneLogicExtractor
{
    private readonly CodeModel code;
    private readonly INamedTypeSymbol scene;
    private readonly ExpressionText text;
    private readonly TimerIndex timers;
    private readonly EffectIndex effects;
    private readonly Dictionary<SyntaxNode, int> sites = [];
    private readonly Dictionary<string, LogicMethod> methods = [];
    private readonly Dictionary<string, List<string>> keysByAction = [];
    private readonly List<PendingEvent> events = [];

    private sealed record PendingEvent(TriggerKind Kind, string Title, string? Action, string? Note, LogicBlock Body, SourceSpan Source, string Key);

    private SceneLogicExtractor(Compilation compilation, INamedTypeSymbol scene)
    {
        code = new CodeModel(compilation);
        timers = new TimerIndex(code);
        text = new ExpressionText(code, timers);
        effects = new EffectIndex(code);
        this.scene = scene;
    }

    public static IReadOnlyList<INamedTypeSymbol> FindScenes(Compilation compilation)
    {
        var found = new List<INamedTypeSymbol>();
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
                if (declaration.BaseList != null && model.GetDeclaredSymbol(declaration) is INamedTypeSymbol { IsAbstract: false } type
                    && CodeModel.Is(type.BaseType, "Scene") && seen.Add(type)) found.Add(type);
        }
        return found.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    public static ExtractedScene Extract(Compilation compilation, INamedTypeSymbol scene) =>
        new SceneLogicExtractor(compilation, scene).Run();

    private ExtractedScene Run()
    {
        var initialize = SceneMethod("Initialize");
        var update = SceneMethod("Update");
        LogicEvent? start = initialize == null ? null
            : new("start", TriggerKind.Start, "Scene starts", null, Body(initialize, Binding.None), Span(Declaration(initialize)));
        LogicEvent? frame = update == null ? null
            : new("frame", TriggerKind.Frame, "Every frame", null, Body(update, Binding.None), Span(Declaration(update)));

        var all = new List<LogicEvent>();
        if (start != null) all.Add(start);
        all.AddRange(Finish(events));
        if (frame != null) all.Add(frame);
        var machines = new StateMachineAnalyzer(code, text, effects, scene, sites, Span).Find(all.Zip(Entries(initialize, update)).ToList());
        var declaration = scene.DeclaringSyntaxReferences[0].GetSyntax();
        var logic = new SceneLogic(scene.Name, scene.ToDisplayString(), Span(declaration), all, methods, machines, sites.Count);
        return new ExtractedScene(logic, sites);
    }

    private readonly List<EventEntry> entries = [];

    private IEnumerable<EventEntry> Entries(IMethodSymbol? initialize, IMethodSymbol? update)
    {
        if (initialize != null && CodeModel.BodyOf(initialize) is { } i) yield return new EventEntry(i, Binding.None);
        foreach (var entry in entries) yield return entry;
        if (update != null && CodeModel.BodyOf(update) is { } u) yield return new EventEntry(u, Binding.None);
    }

    private IMethodSymbol? SceneMethod(string name)
    {
        for (var type = scene; type != null && code.IsOwn(type); type = type.BaseType)
            if (type.GetMembers(name).OfType<IMethodSymbol>().FirstOrDefault(m => m.IsOverride && CodeModel.BodyOf(m) != null) is { } method) return method;
        return null;
    }

    private static SyntaxNode Declaration(IMethodSymbol method) => method.DeclaringSyntaxReferences[0].GetSyntax();

    private IEnumerable<LogicEvent> Finish(List<PendingEvent> pending)
    {
        var used = new Dictionary<string, int>();
        foreach (var item in pending)
        {
            var keys = item.Action != null && keysByAction.TryGetValue(item.Action, out var bound) ? bound : null;
            string title = item.Kind != TriggerKind.Key ? item.Title
                : keys != null ? string.Join(" / ", keys) + " " + item.Title : $"\"{item.Action}\" {item.Title}";
            string id = item.Key + ":" + (item.Action ?? item.Title);
            used[id] = used.GetValueOrDefault(id) + 1;
            if (used[id] > 1) id += "#" + used[id];
            yield return new LogicEvent(id, item.Kind, title, item.Note, item.Body, item.Source);
        }
    }

    private int Site(SyntaxNode node)
    {
        if (!sites.TryGetValue(node, out int id)) sites[node] = id = sites.Count;
        return id;
    }

    internal static SourceSpan Span(SyntaxNode node)
    {
        var lines = node.GetLocation().GetLineSpan();
        return new SourceSpan(node.SyntaxTree.FilePath, lines.StartLinePosition.Line + 1, lines.EndLinePosition.Line + 1, node.ToString());
    }

    private LogicBlock Body(IMethodSymbol method, Binding scope) =>
        CodeModel.BodyOf(method) is { } body ? Block(body, scope, method.ReturnsVoid) : LogicBlock.Empty;

    private LogicBlock Block(SyntaxNode body, Binding scope, bool statementOnly = true)
    {
        var steps = new List<LogicStep>();
        switch (body)
        {
            case BlockSyntax block:
                foreach (var statement in block.Statements) Statement(statement, scope, steps);
                break;
            case StatementSyntax single: Statement(single, scope, steps); break;
            case ExpressionSyntax expression:
                if (statementOnly || expression is AssignmentExpressionSyntax) Expression(expression, expression, scope, steps);
                else Calls(expression, expression, scope, steps);
                break;
        }
        return new LogicBlock(steps);
    }

    private LogicBlock Block(IEnumerable<StatementSyntax> statements, Binding scope)
    {
        var steps = new List<LogicStep>();
        foreach (var statement in statements) Statement(statement, scope, steps);
        return new LogicBlock(steps);
    }

    private void Setup(SyntaxNode node, List<LogicStep> steps, string? words = null) =>
        steps.Add(new ActionStep(StepKind.Setup, words ?? Words.Clip(Flat(node), 90), Span(node), Site(node)));

    private static string Flat(SyntaxNode node) => string.Join(' ', node.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private void Statement(StatementSyntax statement, Binding scope, List<LogicStep> steps)
    {
        switch (statement)
        {
            case BlockSyntax block:
                foreach (var inner in block.Statements) Statement(inner, scope, steps);
                break;
            case ExpressionStatementSyntax expression: Expression(expression.Expression, statement, scope, steps); break;
            case LocalDeclarationStatementSyntax local: Local(local, scope, steps); break;
            case IfStatementSyntax choice: If(choice, scope, steps); break;
            case SwitchStatementSyntax choice: Switch(choice, scope, steps); break;
            case ForEachStatementSyntax loop: ForEach(loop, loop.Expression, loop.Statement, code.Declared(loop), scope, steps); break;
            case ForEachVariableStatementSyntax loop: ForEach(loop, loop.Expression, loop.Statement, null, scope, steps); break;
            case ForStatementSyntax loop:
                Calls(loop.Condition, loop, scope, steps);
                steps.Add(new LoopStep(ForText(loop, scope), Block(loop.Statement, scope), false, Span(loop), Site(loop)));
                break;
            case WhileStatementSyntax loop:
                Calls(loop.Condition, loop, scope, steps);
                steps.Add(new LoopStep("Repeat while " + text.Condition(loop.Condition, scope), Block(loop.Statement, scope), false, Span(loop), Site(loop)));
                break;
            case DoStatementSyntax loop:
                steps.Add(new LoopStep("Repeat until " + text.Condition(loop.Condition, scope, negated: true), Block(loop.Statement, scope), false, Span(loop), Site(loop)));
                break;
            case ReturnStatementSyntax result:
                if (result.Expression == null) steps.Add(new StopStep("Stop here", Span(result), Site(result)));
                else
                {
                    Calls(result.Expression, result, scope, steps);
                    steps.Add(new StopStep("Answer: " + Words.Clip(text.Describe(result.Expression, scope), 60), Span(result), Site(result)));
                }
                break;
            case ContinueStatementSyntax: steps.Add(new StopStep("Next one", Span(statement), Site(statement))); break;
            case BreakStatementSyntax: steps.Add(new StopStep("Leave the loop", Span(statement), Site(statement))); break;
            case ThrowStatementSyntax: steps.Add(new StopStep("Fail with an error", Span(statement), Site(statement))); break;
            case TryStatementSyntax attempt:
                foreach (var inner in attempt.Block.Statements) Statement(inner, scope, steps);
                if (attempt.Catches.Count > 0)
                    steps.Add(new DecisionStep(null, attempt.Catches.Select(c => new LogicBranch("that failed", false, Block(c.Block, scope), Span(c), Site(c.Block))).ToList(),
                        Span(attempt.Catches[0]), Site(attempt)));
                if (attempt.Finally != null) foreach (var inner in attempt.Finally.Block.Statements) Statement(inner, scope, steps);
                break;
            case UsingStatementSyntax use: Statement(use.Statement, scope, steps); break;
            case LockStatementSyntax use: Statement(use.Statement, scope, steps); break;
            case EmptyStatementSyntax or LocalFunctionStatementSyntax: break;
            default: Setup(statement, steps); break;
        }
    }

    private void Local(LocalDeclarationStatementSyntax local, Binding scope, List<LogicStep> steps)
    {
        int before = steps.Count;
        foreach (var variable in local.Declaration.Variables)
        {
            if (variable.Initializer == null) continue;
            if (CodeModel.Strip(variable.Initializer.Value) is InvocationExpressionSyntax call && Spawn(call, scope) is { } spawned)
            {
                AddSpawn(spawned, local, code.Declared(variable), steps);
                continue;
            }
            Calls(variable.Initializer.Value, local, scope, steps);
        }
        if (steps.Count == before) Setup(local, steps);
    }

    private void AddSpawn(SpawnedEntity spawned, SyntaxNode node, ISymbol? handle, List<LogicStep> steps)
    {
        if (handle != null) spawnNames[handle] = spawned.Tag;
        steps.Add(new ActionStep(spawned.IsLabel ? StepKind.Visual : StepKind.Spawn,
            spawned.IsLabel ? "Show label " + spawned.Tag : "Spawn " + spawned.Tag, Span(node), Site(node), Subject: spawned.Tag));
    }

    private readonly Dictionary<ISymbol, string> spawnNames = new(SymbolEqualityComparer.Default);

    private sealed record SpawnedEntity(string Tag, bool IsLabel);

    private SpawnedEntity? Spawn(InvocationExpressionSyntax call, Binding scope)
    {
        if (code.Symbol(call) is not IMethodSymbol method) return null;
        if (EffectIndex.IsCreateEntity(method)) return new(TagText(call.ArgumentList.Arguments[0].Expression, scope), false);
        if (!code.IsOwn(method) || effects.TagParameter(method) is not { } parameter) return null;
        foreach (var (candidate, value) in Binding.Match(method, call.ArgumentList))
            if (SymbolEqualityComparer.Default.Equals(candidate, parameter)) return new(TagText(value, scope), effects.BuildsText(method));
        return null;
    }

    private string TagText(ExpressionSyntax value, Binding scope)
    {
        var (argument, symbol) = code.Resolve(value, scope);
        if (code.Constant(argument.Expression) is string tag) return tag;
        if (symbol is IParameterSymbol) return Words.Lower(symbol.Name);
        return argument.Expression switch
        {
            BinaryExpressionSyntax { Left: var left } when code.Constant(left) is string prefix => prefix + "…",
            InterpolatedStringExpressionSyntax s => string.Concat(s.Contents.Select(c => c is InterpolatedStringTextSyntax ? c.ToString() : "…")),
            _ => text.Describe(argument.Expression, argument.Scope)
        };
    }

    private void If(IfStatementSyntax choice, Binding scope, List<LogicStep> steps)
    {
        Calls(choice.Condition, choice, scope, steps);
        var condition = Meaningful(choice.Condition, scope);
        if (condition == null)
        {
            if (IsBareExit(choice.Statement)) { Setup(choice, steps); return; }
            Statement(choice.Statement, scope, steps);
            if (choice.Else != null && !IsHandlerFlag(choice.Condition, scope)) Statement(choice.Else.Statement, scope, steps);
            return;
        }
        if (choice.Else == null && IsBareExit(choice.Statement))
        {
            steps.Add(new GuardStep(Conjunction(condition, scope, negated: true), Span(choice), Site(choice)));
            return;
        }
        var branches = new List<LogicBranch>();
        var current = choice;
        while (true)
        {
            var terms = Meaningful(current.Condition, scope);
            branches.Add(new LogicBranch(terms == null ? text.Condition(current.Condition, scope) : Conjunction(terms, scope, false), false,
                Block(current.Statement, scope), Span(current), Site(current.Statement)));
            if (current.Else?.Statement is IfStatementSyntax next) { current = next; continue; }
            if (current.Else != null)
                branches.Add(new LogicBranch("otherwise", true, Block(current.Else.Statement, scope), Span(current.Else), Site(current.Else.Statement),
                    branches.Count == 1 ? Conjunction(condition, scope, negated: true) : null));
            break;
        }
        bool leaves = branches.Count == 1 && branches[0].Body.Steps.LastOrDefault() is StopStep;
        steps.Add(new DecisionStep(null, branches, Span(choice), Site(choice), leaves ? Conjunction(condition, scope, negated: true) : null));
    }

    private static bool IsBareExit(StatementSyntax statement) => statement switch
    {
        ReturnStatementSyntax { Expression: null } or ContinueStatementSyntax or BreakStatementSyntax => true,
        BlockSyntax { Statements: [var only] } => IsBareExit(only),
        _ => false
    };

    // Null checks on locals and "is it still there" checks keep C# safe; they are not rules of
    // the game. They are dropped here and the statement itself stays reachable as a Setup step.
    private List<ExpressionSyntax>? Meaningful(ExpressionSyntax condition, Binding scope)
    {
        bool either = CodeModel.Strip(condition).IsKind(SyntaxKind.LogicalOrExpression);
        var kept = ExpressionText.Flatten(condition, either ? SyntaxKind.LogicalOrExpression : SyntaxKind.LogicalAndExpression)
            .Where(term => !IsSafetyCheck(term) && !IsHandlerFlag(term, scope) && text.Known(term, scope) != true).ToList();
        if (kept.Count == 0 || text.Known(condition, scope) == true) return null;
        return either ? kept.Count == ExpressionText.Flatten(condition, SyntaxKind.LogicalOrExpression).Count() ? [condition] : [Or(kept)] : kept;

        static ExpressionSyntax Or(List<ExpressionSyntax> terms) => terms[0].Parent is BinaryExpressionSyntax && terms.Count > 1
            ? (ExpressionSyntax)terms[0].Parent! : terms[0];
    }

    private string Conjunction(List<ExpressionSyntax> terms, Binding scope, bool negated) =>
        terms.Count == 1 ? text.Condition(terms[0], scope, negated)
        : string.Join(negated ? " or " : " and ", terms.Select(t =>
        {
            string words = text.Condition(t, scope, negated);
            return !negated && CodeModel.Strip(t).IsKind(SyntaxKind.LogicalOrExpression) && words.Contains(" or ", StringComparison.Ordinal) ? $"({words})" : words;
        }));

    private bool IsSafetyCheck(ExpressionSyntax term)
    {
        term = CodeModel.Strip(term);
        if (term is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not) term = CodeModel.Strip(not.Operand);
        if (term is MemberAccessExpressionSyntax { Name.Identifier.Text: "Active" } active) return CodeModel.Is(code.Type(active.Expression), "Entity");
        var (left, isNullTest) = term switch
        {
            BinaryExpressionSyntax b when ExpressionText.IsNull(b.Right) => (b.Left, true),
            IsPatternExpressionSyntax p when p.Pattern is ConstantPatternSyntax c && ExpressionText.IsNull(c.Expression)
                || p.Pattern is UnaryPatternSyntax { Pattern: ConstantPatternSyntax n } && ExpressionText.IsNull(n.Expression) => (p.Expression, true),
            _ => (term, false)
        };
        return isNullTest && code.Symbol(CodeModel.Strip(left)) is ILocalSymbol or IParameterSymbol;
    }

    private bool IsHandlerFlag(ExpressionSyntax term, Binding scope) =>
        code.Symbol(CodeModel.Strip(term)) is { } symbol && scope.Names.TryGetValue(symbol, out var name) && name == HeldName;

    private const string HeldName = "held";

    private void Switch(SwitchStatementSyntax choice, Binding scope, List<LogicStep> steps)
    {
        Calls(choice.Expression, choice, scope, steps);
        var branches = choice.Sections.Select(section =>
        {
            var labels = section.Labels.Select(label => label switch
            {
                CaseSwitchLabelSyntax c => text.Describe(c.Value, scope).Trim('"'),
                CasePatternSwitchLabelSyntax p => Flat(p.Pattern),
                _ => "anything else"
            }).ToList();
            var body = section.Statements.LastOrDefault() is BreakStatementSyntax ? section.Statements.Take(section.Statements.Count - 1) : section.Statements;
            return new LogicBranch(Words.List(labels), section.Labels.Any(l => l is DefaultSwitchLabelSyntax), Block(body, scope), Span(section), Site(section));
        }).ToList();
        steps.Add(new DecisionStep("Which " + text.Describe(choice.Expression, scope) + "?", branches, Span(choice), Site(choice)));
    }

    private void ForEach(CommonForEachStatementSyntax loop, ExpressionSyntax source, StatementSyntax body, ISymbol? item, Binding scope, List<LogicStep> steps)
    {
        Calls(source, loop, scope, steps);
        bool collisions = ElementType(code.Type(source))?.Name == "CollisionEvent";
        string each = collisions ? "For each collision" : "For each " + Each(source, item, scope);
        steps.Add(new LoopStep(each, Block(body, scope), collisions, Span(loop), Site(loop)));
    }

    private static ITypeSymbol? ElementType(ITypeSymbol? type) => type is INamedTypeSymbol { TypeArguments.Length: 1 } generic ? generic.TypeArguments[0]
        : (type as IArrayTypeSymbol)?.ElementType;

    private string Each(ExpressionSyntax source, ISymbol? item, Binding scope)
    {
        source = CodeModel.Strip(source);
        if (source is InvocationExpressionSyntax call && code.Symbol(call) is IMethodSymbol method)
        {
            if (method.Name == "GetEntitiesWithTag") return text.Describe(source, scope);
            if (method.Name.StartsWith("GetEntitiesWith", StringComparison.Ordinal) && method.TypeArguments.Length > 0)
                return "entity with " + Words.List(method.TypeArguments.Select(t => Words.ComponentName(t.Name)).ToList(), "and");
        }
        return item == null ? "item in " + text.Describe(source, scope) : $"{Words.Lower(item.Name)} in {text.Describe(source, scope)}";
    }

    private string ForText(ForStatementSyntax loop, Binding scope)
    {
        if (loop.Condition is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LessThanExpression } limit
            && loop.Declaration?.Variables is [{ Initializer.Value: var start }] && code.Constant(start) is 0)
            return CodeModel.Strip(limit.Right) is MemberAccessExpressionSyntax { Name.Identifier.Text: "Count" or "Length" } sized
                ? "For each of " + text.Describe(sized.Expression, scope) : $"Repeat {text.Describe(limit.Right, scope)} times";
        return loop.Condition == null ? "Repeat" : "Repeat while " + text.Condition(loop.Condition, scope);
    }

    private void Expression(ExpressionSyntax expression, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        expression = CodeModel.Strip(expression);
        switch (expression)
        {
            case AssignmentExpressionSyntax assignment: Assign(assignment, node, scope, steps); break;
            case PostfixUnaryExpressionSyntax or PrefixUnaryExpressionSyntax when Operand(expression) is { } operand:
                if (IsLocal(operand)) Setup(node, steps);
                else Add(StepKind.State, $"{text.Describe(operand, scope)} {(expression.ToString().Contains("++", StringComparison.Ordinal) ? "+1" : "-1")}", node, steps, subject: text.Describe(operand, scope));
                break;
            case InvocationExpressionSyntax call: Invoke(call, node, scope, steps); break;
            case ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax call }: Invoke(call, node, scope, steps); break;
            default: Setup(node, steps); break;
        }

        static ExpressionSyntax? Operand(ExpressionSyntax e) => e switch
        {
            PostfixUnaryExpressionSyntax p => p.Operand,
            PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } p => p.Operand,
            _ => null
        };
    }

    private void Add(StepKind kind, string words, SyntaxNode node, List<LogicStep> steps, string? target = null, string? subject = null) =>
        steps.Add(new ActionStep(kind, Words.Sentence(Words.Clip(words, 96)), Span(node), Site(node), target, subject));

    private bool IsLocal(ExpressionSyntax target)
    {
        target = CodeModel.Strip(target);
        return target switch
        {
            ElementAccessExpressionSyntax e => IsLocal(e.Expression),
            TupleExpressionSyntax or DeclarationExpressionSyntax => true,
            _ => code.Symbol(target) is ILocalSymbol or IParameterSymbol or null or IDiscardSymbol
        };
    }

    private void Assign(AssignmentExpressionSyntax a, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        if (a.IsKind(SyntaxKind.AddAssignmentExpression) && code.Symbol(a.Left) is IEventSymbol signal) { Subscribe(a, signal, node, scope, steps); return; }
        if (a.IsKind(SyntaxKind.AddAssignmentExpression) && a.Left is MemberAccessExpressionSyntax { Name.Identifier.Text: var name } && code.ConvertedType(a.Right)?.TypeKind == TypeKind.Delegate)
        { Handler(a.Right, scope, TriggerKind.Signal, "When " + Words.Lower(name), null, null, a); Setup(node, steps); return; }

        int before = steps.Count;
        Calls(a.Left, node, scope, steps, separateSite: true);
        if (CodeModel.Strip(a.Right) is InvocationExpressionSyntax call && Spawn(call, scope) is { } spawned)
        {
            AddSpawn(spawned, node, code.Symbol(a.Left), steps);
            return;
        }
        Calls(a.Right, node, scope, steps, separateSite: true);
        var targets = new List<ExpressionSyntax> { a.Left };
        var value = a.Right;
        while (CodeModel.Strip(value) is AssignmentExpressionSyntax inner && a.IsKind(SyntaxKind.SimpleAssignmentExpression)) { targets.Add(inner.Left); value = inner.Right; }
        if (IsLocal(a.Left)) { if (steps.Count == before) Setup(node, steps); return; }

        if (a.Left is MemberAccessExpressionSyntax { Name.Identifier.Text: "Active" } active && CodeModel.Is(code.Type(active.Expression), "Entity"))
        {
            bool gone = code.Constant(value) is not true;
            Add(gone ? StepKind.Remove : StepKind.State, (gone ? "Remove " : "Bring back ") + text.Describe(active.Expression, scope)
                + (code.Constant(value) is null ? " unless " + text.Condition(value, scope) : ""), node, steps);
            return;
        }
        string subject = string.Join(", ", targets.Select(t => text.Describe(t, scope)));
        var symbol = code.Symbol(a.Left);
        int winds = TimerIndex.Winds(a);
        if (winds != 0 && timers.IsTimer(symbol)) { steps.Add(new ActionStep(StepKind.Timer, (winds < 0 ? "Count down " : "Count up ") + subject, Span(node), Site(node), Subject: subject)); return; }
        var kind = KindOf(symbol, a.Left);
        if (kind == StepKind.State && !IsGameValue(code.Type(a.Left)) && !(code.IsOwn(code.Type(a.Left)) && code.Symbol(CodeModel.Strip(value)) is not IParameterSymbol { ContainingSymbol.Name: "Initialize" }))
        { Setup(node, steps); return; }
        if (kind == StepKind.State && IsMessage(a, value)) Add(StepKind.Say, text.Describe(value, scope), node, steps);
        else Add(kind, AssignText(a, kind, subject, symbol, value, scope), node, steps, subject: subject);
    }

    // Text with a space in it, given to a string member, is written for the player to read.
    private bool IsMessage(AssignmentExpressionSyntax a, ExpressionSyntax value) =>
        a.IsKind(SyntaxKind.SimpleAssignmentExpression) && code.Type(a.Left)?.SpecialType == SpecialType.System_String
        && value.DescendantNodesAndSelf().Any(n => n is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } s && s.Token.ValueText.Contains(' ')
            || n is InterpolatedStringTextSyntax t && t.TextToken.ValueText.Contains(' '));

    private string AssignText(AssignmentExpressionSyntax a, StepKind kind, string subject, ISymbol? symbol, ExpressionSyntax value, Binding scope)
    {
        if (!a.IsKind(SyntaxKind.SimpleAssignmentExpression))
            return Change(subject, a.OperatorToken.Text[..^1], text.Describe(value, scope), CodeModel.Strip(value) is LiteralExpressionSyntax, kind == StepKind.Motion && symbol?.Name == "Position");
        if (symbol?.Name == "ShouldDraw") return code.Constant(value) switch
        {
            true => "Show " + Owner(),
            false => "Hide " + Owner(),
            _ => $"Show {Owner()} while {text.Condition(value, scope)}"
        };
        if (symbol?.Name == "Tag" && CodeModel.Is(symbol.ContainingType, "Entity")) return $"{Owner()} becomes a {text.Describe(value, scope).Trim('"')}";
        if (symbol?.Name == "Position" && kind == StepKind.Motion) return $"Move {Owner()} to {text.Describe(value, scope)}";
        if (CodeModel.Strip(value) is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Min" or "Max" } } clamp
            && code.Symbol(clamp)?.ContainingType?.Name == "Math" && clamp.ArgumentList.Arguments is [var first, var second])
        {
            bool atMost = code.Symbol(clamp)!.Name == "Min";
            foreach (var (own, limit) in new[] { (first, second), (second, first) })
            {
                var inner = CodeModel.Strip(own.Expression);
                if (inner is BinaryExpressionSyntax step && step.Left.ToString() == a.Left.ToString())
                    return $"{subject} {step.OperatorToken.Text}{text.Describe(step.Right, scope)} ({(atMost ? "at most" : "at least")} {text.Describe(limit.Expression, scope)})";
                if (inner.ToString() == a.Left.ToString())
                    return $"Keep {subject} {(atMost ? "at most" : "at least")} {text.Describe(limit.Expression, scope)}";
            }
        }
        if (code.Type(a.Left)?.TypeKind == TypeKind.Enum) return $"{subject} becomes {Given(text.Describe(value, scope))}";
        return $"{subject} = {Given(text.Describe(value, scope))}";

        string Given(string words) => words == subject ? "the one it is given" : words;

        string Owner() => a.Left is MemberAccessExpressionSyntax m ? text.Describe(m.Expression, scope) : subject;
    }

    private static string Change(string subject, string sign, string amount, bool plain, bool moves) => sign switch
    {
        "+" when moves && subject.EndsWith(" position", StringComparison.Ordinal) => $"Move {subject[..^" position".Length]} by {amount}",
        "+" or "-" when plain => $"{subject} {sign}{amount}",
        "+" when amount.Contains(" if ", StringComparison.Ordinal) => $"{subject}: add {amount}",
        "+" => $"Add {amount} to {subject}",
        "-" => $"Take {amount} from {subject}",
        "*" => $"{subject} × {amount}",
        "|" => $"{subject} = yes if {amount}",
        _ => $"{subject} {sign} {amount}"
    };

    private static StepKind KindOf(ISymbol? symbol, ExpressionSyntax target)
    {
        var owner = symbol?.ContainingType;
        if (symbol == null || owner == null) return StepKind.State;
        if (CodeModel.Is(owner, "CText") && CodeModel.InEngine(symbol) || CodeModel.Is(owner, "CAnimation") || owner.Name is "SKPaint" or "SKFont") return StepKind.Visual;
        if (symbol.Name == "Text" && symbol is IPropertySymbol { Type.SpecialType: SpecialType.System_String }) return StepKind.Visual;
        if (CodeModel.Is(owner, "CTransform")) return symbol.Name is "Scale" or "Rotation" or "Layer" ? StepKind.Visual : StepKind.Motion;
        if (symbol.Name is "X" or "Y" && target is MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Position" or "Velocity" } }) return StepKind.Motion;
        return CodeModel.Is(owner, "InputManager") || CodeModel.Is(owner, "Engine") ? StepKind.Setup : StepKind.State;
    }

    private static bool IsGameValue(ITypeSymbol? type) =>
        type != null && (type.TypeKind == TypeKind.Enum || type.IsValueType || type.SpecialType == SpecialType.System_String);

    private void Invoke(InvocationExpressionSyntax call, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        var method = code.Symbol(call) as IMethodSymbol;
        if (Spawn(call, scope) is { } spawned) { AddSpawn(spawned, node, null, steps); return; }
        if (method == null) { Setup(node, steps); return; }
        if (method.MethodKind == MethodKind.DelegateInvoke) { InvokeDelegate(call, node, scope, steps); return; }
        if (Bind(call, method, node, scope, steps)) return;

        string owner = method.ContainingType?.Name ?? "";
        if (CodeModel.Is(method.ContainingType, "AudioSystem") && method.Name == "Play")
        { Add(StepKind.Sound, "Play " + text.Describe(call.ArgumentList.Arguments[0].Expression, scope), node, steps); return; }
        if (owner == "Engine" && method.Name is "ChangeScene" or "ResetScene") { GoToScene(call, node, scope, steps); return; }
        if (method.Name is "AddComponent" && CodeModel.Is(method.ContainingType, "Entity")) { AddComponent(call, method, node, scope, steps); return; }

        foreach (var argument in call.ArgumentList.Arguments) Calls(argument.Expression, node, scope, steps, separateSite: true);
        if (code.IsOwn(method)) { CallMethod(call, method, node, scope, steps); return; }

        var receiver = call.Expression switch
        {
            MemberAccessExpressionSyntax m => m.Expression,
            MemberBindingExpressionSyntax => call.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>()?.Expression,
            _ => null
        };
        if (receiver != null && !CodeModel.InEngine(method) && code.Symbol(CodeModel.Strip(receiver)) is { Kind: SymbolKind.Field or SymbolKind.Property })
        {
            string name = text.Describe(receiver, scope);
            string? change = method.Name switch
            {
                "Add" or "Enqueue" or "Push" or "Insert" => $"Add {Argument()} to {name}",
                "Remove" or "RemoveAt" => $"Take {Argument()} out of {name}",
                "Clear" => $"Empty {name}",
                "Dequeue" or "Pop" or "TryDequeue" => $"Take the next {name}",
                _ => null
            };
            if (change != null) { Add(StepKind.State, change, node, steps); return; }
        }
        Setup(node, steps);

        string Argument() => call.ArgumentList.Arguments.Count == 0 ? "an item"
            : CodeModel.Strip(call.ArgumentList.Arguments[^1].Expression) is InvocationExpressionSyntax made && Spawn(made, scope) is { } spawnedHere ? spawnedHere.Tag : Words.Clip(text.Describe(call.ArgumentList.Arguments[^1].Expression, scope), 40);
    }

    private void AddComponent(InvocationExpressionSyntax call, IMethodSymbol method, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        var receiver = (call.Expression as MemberAccessExpressionSyntax)?.Expression;
        string component = Words.ComponentName(method.TypeArguments.Length > 0 && call.ArgumentList.Arguments.Count == 0 ? method.TypeArguments[0].Name
            : call.ArgumentList.Arguments.Count > 0 ? code.Type(call.ArgumentList.Arguments[0].Expression)?.Name ?? "component" : "component");
        string? tag = receiver != null && code.Symbol(CodeModel.Strip(receiver)) is { } handle ? spawnNames.GetValueOrDefault(handle) : null;
        int index = steps.FindLastIndex(s => s is ActionStep { Kind: StepKind.Spawn } spawn && spawn.Subject == tag);
        if (tag != null && index >= 0)
        {
            var spawn = (ActionStep)steps[index];
            steps[index] = spawn with { Detail = spawn.Detail == null ? "with " + component : spawn.Detail + ", " + component };
            Site(node);
            return;
        }
        Setup(node, steps, $"Give {(receiver == null ? "it" : text.Describe(receiver, scope))} {component}");
    }

    private void InvokeDelegate(InvocationExpressionSyntax call, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        var target = call.Expression is MemberBindingExpressionSyntax && call.FirstAncestorOrSelf<ConditionalAccessExpressionSyntax>() is { } conditional
            ? conditional.Expression
            : call.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "Invoke" } invoke ? invoke.Expression : call.Expression;
        if (CodeModel.ChangesScene(code.Type(target))) { GoToScene(call, node, scope, steps); return; }
        var (argument, _) = code.Resolve(target, scope);
        if (argument.Expression is LambdaExpressionSyntax lambda)
        {
            steps.AddRange(Block(lambda.Body, argument.Scope with { Names = argument.Scope.Names.SetItems(scope.Names) }).Steps);
            return;
        }
        if (code.Symbol(argument.Expression) is IMethodSymbol method && code.IsOwn(method)) { CallMethod(null, method, node, scope, steps); return; }
        Add(StepKind.Call, "Run " + text.Describe(target, scope), node, steps);
    }

    private void GoToScene(InvocationExpressionSyntax call, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        var next = call.ArgumentList.Arguments.FirstOrDefault()?.Expression;
        var type = next == null ? null : code.Type(next);
        bool same = next == null || ExpressionText.IsNull(next) || next is ThisExpressionSyntax || SymbolEqualityComparer.Default.Equals(type, scene);
        Add(StepKind.Scene, same ? "Restart this scene" : next is BaseObjectCreationExpressionSyntax ? "Go to " + type?.Name : "Go to the chosen scene", node, steps);
    }

    private void CallMethod(InvocationExpressionSyntax? call, IMethodSymbol method, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        if (CodeModel.BodyOf(method) == null) { Add(StepKind.Call, CallText(call, method, scope), node, steps); return; }
        if (!effects.HasEffects(method)) { Setup(node, steps); return; }
        string id = MethodNode(method);
        steps.Add(new ActionStep(methods.TryGetValue(id, out var known) && known.IsCosmetic ? StepKind.Visual : StepKind.Call,
            Words.Clip(CallText(call, method, scope), 80), Span(node), Site(node), id));
    }

    private string CallText(InvocationExpressionSyntax? call, IMethodSymbol method, Binding scope)
    {
        string name = Words.Title(method.Name);
        if (call == null) return name;
        var given = Binding.Match(method, call.ArgumentList)
            .Where(a => !IsPlumbing(a.Parameter.Type) && a.Parameter.Type.TypeKind != TypeKind.Delegate
                && a.Expression is not DeclarationExpressionSyntax && !(a.Expression is IdentifierNameSyntax id && id.Identifier.Text is "dt" or "deltaSeconds" or "delta"))
            .Select(a => a.Expression.IsKind(SyntaxKind.TrueLiteralExpression) ? Words.Lower(a.Parameter.Name)
                : a.Expression.IsKind(SyntaxKind.FalseLiteralExpression) ? ""
                : a.Parameter.Type.SpecialType == SpecialType.System_String && text.Describe(a.Expression, scope).Trim('"') is { Length: > 28 } sentence ? $"\"{Words.Clip(sentence, 28)}\""
                : text.Describe(a.Expression, scope))
            .Where(t => t.Length > 0).ToList();
        var shown = given.Where(t => t.Length <= 30).Take(3).ToList();
        if (shown.Count < given.Count) shown.Add("…");
        return shown.Count == 0 ? name : $"{name} ({string.Join(", ", shown)})";
    }

    private static bool IsPlumbing(ITypeSymbol type) =>
        type.Name is "EntityManager" or "InputManager" or "SystemContainer" or "AudioSystem" or "Assets" or "CollisionEvent";

    private string MethodNode(IMethodSymbol method)
    {
        method = method.OriginalDefinition;
        string id = method.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        if (methods.ContainsKey(id)) return id;
        var declaration = Span(CodeModel.BodyOf(method)!.FirstAncestorOrSelf<MemberDeclarationSyntax>() ?? CodeModel.BodyOf(method)!);
        string owner = SymbolEqualityComparer.Default.Equals(method.ContainingType, scene) ? "" : Words.Title(method.ContainingType.Name);
        bool cosmetic = effects.IsCosmetic(method);
        methods[id] = new LogicMethod(id, Words.Title(method.Name), owner, LogicBlock.Empty, declaration, cosmetic);
        methods[id] = methods[id] with { Body = Body(method, Binding.None) };
        return id;
    }

    // Effects can hide inside a condition or an argument: `if (!Give(Item.Ore))` both changes the
    // pack and asks a question. They are listed as their own step just before it.
    private void Calls(ExpressionSyntax? expression, SyntaxNode node, Binding scope, List<LogicStep> steps, bool separateSite = false)
    {
        if (expression == null) return;
        foreach (var call in expression.DescendantNodesAndSelf(n => n is not AnonymousFunctionExpressionSyntax).OfType<InvocationExpressionSyntax>())
        {
            if (code.Symbol(call) is not IMethodSymbol method || method.MethodKind == MethodKind.DelegateInvoke) continue;
            var where = separateSite || node is not LocalDeclarationStatementSyntax ? (SyntaxNode)call : node;
            if (Spawn(call, scope) is { } spawned) AddSpawn(spawned, where, null, steps);
            else if (code.IsOwn(method) && CodeModel.BodyOf(method) != null && effects.HasEffects(method)) CallMethod(call, method, where, scope, steps);
        }
    }

    private void Subscribe(AssignmentExpressionSyntax a, IEventSymbol signal, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        string who = a.Left is MemberAccessExpressionSyntax m ? text.Describe(m.Expression, scope) + " " : "";
        Handler(a.Right, scope, TriggerKind.Signal, $"When {who}{Words.Lower(signal.Name)}", null, null, a);
        Setup(node, steps);
    }

    private bool Bind(InvocationExpressionSyntax call, IMethodSymbol method, SyntaxNode node, Binding scope, List<LogicStep> steps)
    {
        if (CodeModel.InEngine(method) && method.ContainingType.Name is "InputManager" or "ActionMapper")
        {
            BindEngine(call, method, scope);
            Setup(node, steps);
            return true;
        }
        if (!code.IsOwn(method) || CodeModel.BodyOf(method) is not { } body) return false;
        var callbacks = Binding.Match(method, call.ArgumentList)
            .Where(a => a.Parameter.Type is INamedTypeSymbol { DelegateInvokeMethod.ReturnsVoid: true } && !CodeModel.ChangesScene(a.Parameter.Type)).ToList();
        if (callbacks.Count == 0) return false;
        var inner = scope.Enter(method, call.ArgumentList);
        int before = events.Count;
        foreach (var nested in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            if (code.Symbol(nested) is IMethodSymbol api && CodeModel.InEngine(api) && api.ContainingType.Name is "InputManager" or "ActionMapper")
                BindEngine(nested, api, inner);
        if (events.Count == before)
        {
            if (body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(i => code.Symbol(i.Expression) is IParameterSymbol)) return false;
            foreach (var (parameter, callback) in callbacks) Stored(call, method, parameter, callback, scope);
        }
        Setup(node, steps);
        return true;
    }

    // A callback handed to a helper that keeps it for later: usually an on-screen button.
    private void Stored(InvocationExpressionSyntax call, IMethodSymbol method, IParameterSymbol parameter, ExpressionSyntax callback, Binding scope)
    {
        string? caption = null, note = null, tag = null;
        foreach (var (other, value) in Binding.Match(method, call.ArgumentList))
        {
            var returned = (other.Type as INamedTypeSymbol)?.DelegateInvokeMethod?.ReturnType.SpecialType;
            var body = value is LambdaExpressionSyntax { ExpressionBody: { } e } ? e : null;
            if (returned == SpecialType.System_String) caption ??= body == null ? text.Describe(value, scope) : text.Describe(body, scope);
            else if (returned == SpecialType.System_Boolean && !ExpressionText.IsNull(value))
                note = $"{Words.Lower(other.Name)} when {(body == null ? text.Describe(value, scope) : text.Condition(body, scope))}";
            else if (other.Type.SpecialType == SpecialType.System_String) tag ??= TagText(value, scope);
        }
        bool button = method.Name.Contains("Button", StringComparison.OrdinalIgnoreCase);
        if (caption is null or "\"\"" || tag != null && (caption.Contains(" if ", StringComparison.Ordinal) || !caption.StartsWith('"'))) caption = tag == null ? Words.Lower(parameter.Name) : Words.Title(tag);
        Handler(callback, scope, button ? TriggerKind.Button : TriggerKind.Signal, Words.Clip(caption.Trim('"'), 48), null, note, call);
    }

    private void BindEngine(InvocationExpressionSyntax call, IMethodSymbol method, Binding scope)
    {
        var arguments = call.ArgumentList.Arguments;
        if (method.Name == "AddAction" && arguments.Count == 2)
        {
            var (key, symbol) = code.Resolve(arguments[0].Expression, scope);
            string name = ActionName(arguments[1].Expression, scope);
            if (!keysByAction.TryGetValue(name, out var keys)) keysByAction[name] = keys = [];
            string label = symbol is IFieldSymbol field ? Words.Split(field.Name) : text.Describe(key.Expression, key.Scope);
            if (!keys.Contains(label)) keys.Add(label);
            return;
        }
        if (method.Parameters.LastOrDefault(p => p.Type.TypeKind == TypeKind.Delegate) is not { } last) return;
        var callback = Binding.Match(method, call.ArgumentList).FirstOrDefault(a => a.Parameter.Name == last.Name).Expression;
        if (callback == null) return;
        if (method.Name is "BindPointerAction" or "MapPointerActionToComponent")
        {
            var (kind, _) = code.Resolve(arguments[0].Expression, scope);
            string what = text.Describe(kind.Expression, kind.Scope).ToLowerInvariant();
            Handler(callback, method.Name == "MapPointerActionToComponent" ? NameComponent(callback, arguments[1].Expression, scope) : scope,
                TriggerKind.Pointer, "Pointer " + (what switch { "press" => "pressed", "move" => "moved", "release" => "released", _ => what }), null, null, call);
        }
        else if (method.Name is "BindAction" or "MapActionToComponent")
            Handler(callback, method.Name == "MapActionToComponent" ? NameComponent(callback, arguments[1].Expression, scope) : scope,
                TriggerKind.Key, "", ActionName(arguments[0].Expression, scope), null, call);
    }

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
        if (symbol is ILocalSymbol local && ExpressionText.Initializer(local) is { } built) return ActionName(built, argument.Scope);
        return code.Constant(argument.Expression) as string ?? text.Describe(argument.Expression, argument.Scope);
    }

    private void Handler(ExpressionSyntax callback, Binding scope, TriggerKind kind, string title, string? action, string? note, SyntaxNode origin)
    {
        var (argument, symbol) = code.Resolve(callback, scope);
        LogicBlock body;
        Binding inner = argument.Scope with { Names = argument.Scope.Names.SetItems(scope.Names) };
        SyntaxNode source = argument.Expression;
        bool held = false;
        if (argument.Expression is LambdaExpressionSyntax lambda)
        {
            if (kind == TriggerKind.Key && FlagParameter(lambda) is { } flag)
            {
                inner = inner.Name(flag, HeldName);
                held = lambda.Body.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                    .Any(id => SymbolEqualityComparer.Default.Equals(code.Symbol(id), flag) && !IsOnlyATest(id));
            }
            body = Block(lambda.Body, inner);
            entries.Add(new EventEntry(lambda.Body, inner));
        }
        else if (symbol is IMethodSymbol method && code.IsOwn(method) && CodeModel.BodyOf(method) is { } methodBody)
        {
            var steps = new List<LogicStep>();
            CallMethod(null, method, argument.Expression, scope, steps);
            body = new LogicBlock(steps);
            entries.Add(new EventEntry(methodBody, Binding.None));
        }
        else return;
        if (kind == TriggerKind.Key) title = held ? "held or let go" : "pressed";
        // A wrapper's own lambda is only the adapter; the caller's line is the interesting source.
        var where = scope.Arguments.Count > 0 && origin.SyntaxTree == source.SyntaxTree && source.Parent is not null && OutermostCaller(scope) is { } caller ? caller : source;
        events.Add(new PendingEvent(kind, title, action, note, body, Span(where), kind.ToString().ToLowerInvariant()));
    }

    private static SyntaxNode? OutermostCaller(Binding scope)
    {
        var argument = scope.Arguments.Values.FirstOrDefault(a => a.Expression.Parent is ArgumentSyntax);
        return argument?.Expression.FirstAncestorOrSelf<InvocationExpressionSyntax>();
    }

    private static bool IsOnlyATest(IdentifierNameSyntax id)
    {
        SyntaxNode node = id;
        while (node.Parent is BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or ParenthesizedExpressionSyntax) node = node.Parent;
        return node.Parent is IfStatementSyntax;
    }

    private ISymbol? FlagParameter(LambdaExpressionSyntax lambda)
    {
        var last = lambda switch
        {
            ParenthesizedLambdaExpressionSyntax p => p.ParameterList.Parameters.LastOrDefault(),
            SimpleLambdaExpressionSyntax s => s.Parameter,
            _ => null
        };
        return last != null && code.Declared(last) is IParameterSymbol { Type.SpecialType: SpecialType.System_Boolean } flag ? flag : null;
    }
}

internal sealed record EventEntry(SyntaxNode Body, Binding Scope);
