using GameEngine.Editor.Graph.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace GameEngine.Editor.Graph.Extraction;

public sealed record ExtractedScene(SceneLogic Logic, IReadOnlyDictionary<SiteKey, int> Sites)
{
    internal Lazy<SceneFacts> LaterFacts { private get; init; } = new(SceneFacts.None);

    public SceneFacts Facts => LaterFacts.Value;
}

// Reads a scene's C# into triggers, conditions and effects. Three rules keep it honest: the
// step tree has the shape of the code, a call shows the code it really reaches, and anything not
// positively recognised is shown as written.
public sealed partial class SceneLogicExtractor
{
    private readonly CodeModel code;
    private readonly INamedTypeSymbol scene;
    private readonly ExpressionText text;
    private readonly ShownTexts shown;
    private readonly TimerIndex timers;
    private readonly EffectIndex effects;
    private readonly ImplicitCalls unseen;
    private readonly DelegateSources delegates;
    private readonly Sequences sequences;
    private readonly SiteMap sites = new();
    private readonly Dictionary<string, LogicMethod> methods = [];
    // Which spawn a variable holds, by the place in the code that made it: two can share a tag.
    private readonly Dictionary<ISymbol, SourceSpan> spawnedAt = new(SymbolEqualityComparer.Default);

    private SceneLogicExtractor(Compilation compilation, INamedTypeSymbol scene, CancellationToken cancel)
    {
        code = new CodeModel(compilation, cancel);
        this.scene = scene;
        timers = new TimerIndex(code);
        text = new ExpressionText(code, timers, TagPrefix());
        shown = new ShownTexts(code, text);
        delegates = new DelegateSources(code);
        sequences = new Sequences(code, delegates);
        unseen = new ImplicitCalls(code, sequences);
        effects = new EffectIndex(code, unseen, delegates);
    }

    public static IReadOnlyList<INamedTypeSymbol> FindScenes(Compilation compilation, CancellationToken cancel = default)
    {
        var found = new List<INamedTypeSymbol>();
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var tree in compilation.SyntaxTrees)
        {
            cancel.ThrowIfCancellationRequested();
            SemanticModel? model = null;
            foreach (var declaration in tree.GetRoot(cancel).DescendantNodes(n => n is not MemberDeclarationSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax).OfType<ClassDeclarationSyntax>())
                if (declaration.BaseList != null && (model ??= compilation.GetSemanticModel(tree)).GetDeclaredSymbol(declaration, cancel) is INamedTypeSymbol { IsAbstract: false } type
                    && CodeModel.Is(type.BaseType, "Scene") && seen.Add(type)) found.Add(type);
        }
        return found.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    public static ExtractedScene Extract(Compilation compilation, INamedTypeSymbol scene, CancellationToken cancel = default) =>
        new SceneLogicExtractor(compilation, scene, cancel).Run();

    private ExtractedScene Run()
    {
        var self = Binding.None.For(scene);
        var before = new List<(LogicEvent Event, EventEntry Entry)>();
        var after = new List<(LogicEvent Event, EventEntry Entry)>();
        for (var type = scene; type != null && code.IsOwn(type); type = type.BaseType)
        {
            var parts = code.FirstUse(type).Where(effects.HasEffects).ToList();
            if (parts.Count == 0) continue;
            var steps = new StepList();
            foreach (var part in parts) if (part is ExpressionSyntax { Parent: not ArrowExpressionClauseSyntax } value) Evaluate(value, null, Place.Value, self, steps); else steps.AddRange(Block(part, self).Steps);
            string owner = SymbolEqualityComparer.Default.Equals(type, scene) ? "this scene" : Words.Lower(type.Name);
            before.Insert(0, (new LogicEvent("first:" + type.Name, TriggerKind.Start, $"First time {owner} is used", "Once, however often the scene is made", steps.ToBlock(), Span(parts[0])), new EventEntry(parts[^1], self)));
        }
        foreach (var constructor in scene.InstanceConstructors)
        {
            var made = code.HowMade(constructor);
            if (!(made.Body != null && effects.HasEffects(made.Body)) && !effects.HasEffects(constructor)) continue;
            var source = constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(code.Cancel) ?? scene.DeclaringSyntaxReferences[0].GetSyntax(code.Cancel);
            before.Add((new LogicEvent("created", TriggerKind.Start, "Scene is made", null, Construct(constructor, self), Span(source)), new EventEntry(made.Body ?? made.Fields.FirstOrDefault() ?? source, self)));
        }
        foreach (var method in EngineMethods())
        {
            var (id, title, kind) = method.Name switch
            {
                "Initialize" => ("start", "Scene starts", TriggerKind.Start),
                "Update" => ("frame", "Every frame", TriggerKind.Frame),
                "Unload" => ("left", "Scene is left", TriggerKind.Signal),
                var name => ("engine:" + name, "The engine calls " + Words.Lower(name), TriggerKind.Signal)
            };
            (id == "start" ? before : after).Add(Entry(id, title, kind, method));
        }
        while (waiting.TryDequeue(out var read)) read();

        var all = before.Concat(Finish()).Concat(after).ToList();
        var stages = new StateMachineAnalyzer(code, text, effects, scene, sites, Span, handled, unseen, delegates);
        var machines = stages.Find(all);
        var declaration = scene.DeclaringSyntaxReferences[0].GetSyntax(code.Cancel);
        var logic = new SceneLogic(scene.Name, scene.ToDisplayString(), Span(declaration), all.Select(e => e.Event).ToList(), methods, machines, sites.All.Count, sites.Shared, Errors(all));
        return new ExtractedScene(logic, sites.All) { LaterFacts = new Lazy<SceneFacts>(() => new SceneFactsFinder(code, shown, logic, stages.Symbols, WrittenByInput(all)).Find()) };

        (LogicEvent, EventEntry) Entry(string id, string title, TriggerKind kind, IMethodSymbol method)
        {
            var body = CodeModel.BodyOf(method)!;
            return (new LogicEvent(id, kind, title, null, Block(body, self, method), Span(method.DeclaringSyntaxReferences[0].GetSyntax(code.Cancel))), new EventEntry(body, self));
        }
    }

    // The variables a key or the pointer sets, by event.
    private Dictionary<string, IReadOnlyList<ISymbol>> WrittenByInput(IReadOnlyList<(LogicEvent Event, EventEntry Entry)> events)
    {
        var written = new Dictionary<string, IReadOnlyList<ISymbol>>();
        foreach (var (item, entry) in events.Where(e => e.Event.Kind is TriggerKind.Key or TriggerKind.Pointer))
        {
            var symbols = directions.TryGetValue(item.Title, out string? way)
                ? code.Compilation.GetTypeByMetadataName("GameEngine.Core.Components.CInput")?.GetMembers(way).ToList() ?? []
                : entry.Body.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>().Select(a => code.Symbol(CodeModel.Strip(a.Left))).OfType<ISymbol>().Where(s => s is IFieldSymbol or IPropertySymbol).Select(s => s.OriginalDefinition).ToList();
            if (symbols.Count > 0) written[item.Id] = symbols;
        }
        return written;
    }

    // What the engine calls on a scene, taking the most derived override of each.
    private IEnumerable<IMethodSymbol> EngineMethods()
    {
        var seen = new HashSet<string>();
        for (var type = scene; type != null && code.IsOwn(type); type = type.BaseType)
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(m => m is { IsOverride: true, MethodKind: MethodKind.Ordinary }))
            {
                var root = method;
                while (root.OverriddenMethod != null) root = root.OverriddenMethod;
                if (CodeModel.InEngine(root) && CodeModel.BodyOf(method) != null && seen.Add(method.Name)) yield return method;
            }
    }

    private int Errors(IEnumerable<(LogicEvent Event, EventEntry Entry)> events) =>
        events.Select(e => e.Entry.Body.SyntaxTree).Concat(scene.DeclaringSyntaxReferences.Select(r => r.SyntaxTree)).Distinct()
            .Sum(tree => code.Compilation.GetSemanticModel(tree).GetDiagnostics(null, code.Cancel).Count(d => d.Severity == DiagnosticSeverity.Error));

    // The first word most of a scene's tags share, such as "siege" in siegeEnemy and siegeShot.
    private string? TagPrefix()
    {
        var tags = scene.DeclaringSyntaxReferences.SelectMany(r => r.GetSyntax(code.Cancel).DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Select(call => call.ArgumentList.Arguments.FirstOrDefault()?.Expression).OfType<LiteralExpressionSyntax>().Select(l => l.Token.Value as string)
            .Where(t => t != null && t.Length > 2 && char.IsLetter(t[0]) && t.All(char.IsLetterOrDigit)).Distinct().Select(t => t!).ToList();
        var first = tags.Select(t => Words.Split(t).Split(' ')[0]).GroupBy(w => w).MaxBy(g => g.Count());
        return first != null && first.Count() >= 4 && first.Count() * 10 >= tags.Count * 6 && tags.Where(t => t.StartsWith(first.Key, StringComparison.Ordinal)).All(t => t.Length > first.Key.Length) ? first.Key : null;
    }

    internal static SourceSpan Span(SyntaxNode node)
    {
        var lines = node.GetLocation().GetLineSpan();
        return new SourceSpan(node.SyntaxTree.FilePath, lines.StartLinePosition.Line + 1, lines.EndLinePosition.Line + 1, node.ToString(), node.SpanStart);
    }

    private static string Flat(SyntaxNode node) => string.Join(' ', node.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // What the expression or statement being read has already had put into words. Whatever is
    // left at its end is written down as code that runs without being shown.
    private HashSet<object> said = [];
    private bool reading;

    private void Scoped(Action read)
    {
        var (before, was) = (said, reading);
        (said, reading) = ([], false);
        try { read(); }
        finally { (said, reading) = (before, was); }
    }

    private LogicBlock Construct(IMethodSymbol constructor, Binding scope)
    {
        var made = code.HowMade(constructor);
        var steps = new StepList();
        Scoped(() =>
        {
            foreach (var value in made.Fields) Evaluate(value, null, Place.Value, scope, steps);
            foreach (var argument in made.Passed?.Arguments ?? []) Evaluate(argument.Expression, null, Place.Value, scope, steps);
        });
        if (made.Above is { } above && effects.HasEffects(above)) steps.Add(new ActionStep(StepKind.Call, "Make it " + Words.A(Words.ComponentName(above.ContainingType.Name)) + " first", Span((SyntaxNode?)made.Passed ?? scene.DeclaringSyntaxReferences[0].GetSyntax(code.Cancel)), -1, MethodNode(above, scope.Self)));
        if (made.Body != null) steps.AddRange(Block(made.Body, scope, constructor).Steps);
        return steps.ToBlock();
    }

    private LogicBlock Block(SyntaxNode body, Binding scope, IMethodSymbol? method = null)
    {
        LogicBlock block = LogicBlock.Empty;
        Scoped(() => block = BlockOf(body, scope, method));
        return block;
    }

    private LogicBlock BlockOf(SyntaxNode body, Binding scope, IMethodSymbol? method)
    {
        var steps = new StepList();
        if (body is StatementSyntax statement) Statement(statement, scope, steps);
        else if (body is ExpressionSyntax expression)
        {
            // An arrow body is one statement with no statement around it.
            Evaluate(expression, expression, Place.Body, scope, steps);
            if (method is { ReturnsVoid: false, IsAsync: false } && steps.Count > 0 && steps.FindLast(s => s is not ActionStep { Kind: StepKind.Detail }) >= 0)
                steps.Add(new StopStep("Answer: " + Words.Clip(text.Describe(expression, scope), 80), Span(expression), -1));
        }
        return steps.ToBlock();
    }

    private void Detail(SyntaxNode node, int site, StepList steps, string? words = null) =>
        steps.Add(new ActionStep(StepKind.Detail, words ?? Words.Clip(Flat(node), 110), Span(node), site));

    private void AsCode(SyntaxNode node, int site, StepList steps) =>
        steps.Add(new ActionStep(StepKind.Code, Words.Clip(Flat(node), 160), Span(node), site));

    // One statement that cannot be read must not cost the reader the rest of the scene.
    private void Statement(StatementSyntax statement, Binding scope, StepList steps)
    {
        try { Scoped(() => { Read(statement, scope, steps); Unseen(statement, scope, steps); }); }
        catch (Exception problem) when (problem is ArgumentException or InvalidOperationException or NullReferenceException or InvalidCastException or FormatException or IndexOutOfRangeException or KeyNotFoundException)
        {
            AsCode(statement, sites.Get(statement, Place.Before, scope), steps);
        }
    }

    private void Read(StatementSyntax statement, Binding scope, StepList steps)
    {
        switch (statement)
        {
            case BlockSyntax block: All(block.Statements, scope, steps); return;
            case EmptyStatementSyntax or LocalFunctionStatementSyntax: return;
            case CheckedStatementSyntax { Block: var block }: All(block.Statements, scope, steps); return;
            case UnsafeStatementSyntax { Block: var block }: All(block.Statements, scope, steps); return;
            case LockStatementSyntax held: Evaluate(held.Expression, null, Place.Value, scope, steps); Statement(held.Statement, scope, steps); return;
            case LabeledStatementSyntax labelled: Statement(labelled.Statement, scope, steps); return;
            case UsingStatementSyntax use:
                foreach (var variable in use.Declaration?.Variables ?? []) Evaluate(variable.Initializer?.Value, null, Place.Value, scope, steps);
                Evaluate(use.Expression, null, Place.Value, scope, steps);
                Finishing(use, use.Declaration, use.Expression, scope, steps, rest => Statement(use.Statement, scope, rest), () => Gate(use.Statement, scope, steps));
                return;
            case ExpressionStatementSyntax expression: Evaluate(expression.Expression, statement, Place.Before, scope, steps); break;
            case LocalDeclarationStatementSyntax local: Local(local, scope, steps); break;
            case IfStatementSyntax choice: If(choice, scope, steps); return;
            case SwitchStatementSyntax choice: Switch(choice, scope, steps); break;
            case ForEachStatementSyntax loop: ForEach(loop, code.Declared(loop), scope, steps); break;
            case ForEachVariableStatementSyntax loop: ForEach(loop, null, scope, steps); break;
            case ForStatementSyntax loop: For(loop, scope, steps); break;
            case WhileStatementSyntax loop:
                steps.Add(new LoopStep(code.Constant(loop.Condition) is true ? "Repeat until something below leaves the loop" : "Repeat while " + text.Condition(loop.Condition, scope),
                    LoopBody(loop.Condition, loop.Statement, null, scope), false, Span(loop), sites.Get(loop.Statement, Place.Body, scope)));
                break;
            case DoStatementSyntax loop:
                steps.Add(new LoopStep("Do once, then repeat while " + text.Condition(loop.Condition, scope), LoopBody(null, loop.Statement, loop.Condition, scope), false, Span(loop), sites.Get(loop.Statement, Place.Body, scope)));
                break;
            case TryStatementSyntax attempt: Try(attempt, scope, steps); break;
            case ReturnStatementSyntax result:
                Evaluate(result.Expression, null, Place.Value, scope, steps);
                if (result.Expression != null && CodeModel.Strip(result.Expression) is AnonymousFunctionExpressionSyntax handedBack && effects.HasEffects(handedBack.Body)) Later(handedBack, "code handed back, to run when that is called", scope, steps);
                steps.Add(new StopStep(result.Expression != null ? "Answer: " + Words.Clip(text.Describe(result.Expression, scope), 80) : Exits.IsInLoop(result) ? "Stop everything here" : "Stop here", Span(result), Site(result)));
                return;
            case ContinueStatementSyntax: steps.Add(new StopStep("On to the next one", Span(statement), Site(statement))); return;
            case BreakStatementSyntax: steps.Add(new StopStep(Exits.Breaks(statement) == Leaves.Choice ? "Leave this choice" : "Leave the loop", Span(statement), Site(statement))); return;
            case ThrowStatementSyntax fail:
                Evaluate(fail.Expression, null, Place.Value, scope, steps);
                steps.Add(new StopStep("Fail with an error", Span(statement), Site(statement)));
                return;
            case YieldStatementSyntax give:
                Evaluate(give.Expression, null, Place.Value, scope, steps);
                if (give.Expression == null) steps.Add(new StopStep("Stop here", Span(statement), Site(statement)));
                else steps.Add(new ActionStep(StepKind.Wait, $"Wait here, giving {Words.Clip(text.Describe(give.Expression, scope), 60)}, until asked again", Span(statement), Site(statement)));
                return;
            default: AsCode(statement, Site(statement), steps); break;
        }
        Gate(statement, scope, steps);

        int Site(StatementSyntax node) => sites.Get(node, Place.Before, scope);
    }

    private void All(IEnumerable<StatementSyntax> statements, Binding scope, StepList steps)
    {
        var list = statements as IReadOnlyList<StatementSyntax> ?? statements.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var statement = list[i];
            if (statement is LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } use)
            {
                // `using var x` finishes with x where the block ends, however it ends.
                Scoped(() => Local(use, scope, steps));
                var after = list.Skip(i + 1).ToList();
                Finishing(use, use.Declaration, null, scope, steps, rest => All(after, scope, rest), () => { foreach (var one in after) Gate(one, scope, steps); });
                return;
            }
            Statement(statement, scope, steps);
            if (Exits.Always(statement)) return;
        }
    }

    // `using` calls Dispose at the end even when the code inside stops or fails.
    private void Finishing(StatementSyntax use, VariableDeclarationSyntax? held, ExpressionSyntax? value, Binding scope, StepList steps, Action<StepList> read, Action gate)
    {
        var calls = unseen.At(use).Where(c => c.Kind is Runs.Finish or Runs.End && effects.Does(c)).ToList();
        foreach (var call in calls) said.Add(call);
        if (calls.Count == 0) { read(steps); return; }
        var inside = new StepList();
        read(inside);
        string what = held != null ? string.Join(", ", held.Variables.Select(v => Words.Lower(v.Identifier.Text))) : text.Describe(value!, scope);
        var last = new StepList();
        foreach (var call in calls) last.Add(new ActionStep(StepKind.Call, call.Kind == Runs.End ? $"End {Words.Lower(call.Method!.Name)}; if it was partway, what it does afterwards runs now" : "Finish with " + what + (calls.Count > 1 ? $", if it is {Words.A(Words.ComponentName(call.Method!.ContainingType.Name))}" : ""), Span(use), -1, MethodNode(call.Method!, null)));
        steps.Add(new TryStep(inside.ToBlock(), [], last.ToBlock(), Span(use), sites.Get(use, Place.Before, scope)));
        gate();
    }

    // Records what must hold for the code after this statement to run at all.
    private void Gate(StatementSyntax statement, Binding scope, StepList steps, string? exact = null, bool safety = false)
    {
        var leaves = Exits.Of(statement);
        if (leaves == Leaves.None || Exits.Always(statement)) return;
        steps.OnlyIfPast(() =>
        {
            string condition = exact ?? Vague(statement, leaves, scope);
            return new GuardStep(Words.Clip(condition, 200), null, safety, Span(statement), sites.Get(statement, Place.After, scope));
        });
    }

    private string Vague(StatementSyntax statement, Leaves leaves, Binding scope)
    {
        bool loop = statement is CommonForEachStatementSyntax or ForStatementSyntax or WhileStatementSyntax or DoStatementSyntax;
        if (loop) return "it did not stop inside the loop above";
        string verb = leaves switch
        {
            Leaves.Behaviour => "stop",
            Leaves.Iteration => "move on to the next one",
            Leaves.Loop => Exits.Breaks(statement) == Leaves.Choice ? "leave this choice" : "leave the loop",
            _ => "stop or move on"
        };
        var reasons = new List<string>();
        bool complete = Reasons(statement, scope, [], reasons) && reasons.Count is > 0 and <= 3;
        string why = string.Join(", or if ", reasons);
        return $"it did not {verb} above" + (complete && why.Length <= 130 ? $" (it {(verb.Contains(' ') ? "does" : verb + "s")} if {why})" : "");
    }

    private bool Reasons(StatementSyntax? statement, Binding scope, List<string> path, List<string> reasons)
    {
        switch (statement)
        {
            case null: return true;
            case ReturnStatementSyntax or ContinueStatementSyntax or BreakStatementSyntax or ThrowStatementSyntax:
                reasons.Add(Words.All(path));
                return path.Count > 0;
            case BlockSyntax block: return block.Statements.All(s => Reasons(s, scope, path, reasons));
            case IfStatementSyntax choice:
                return Reasons(choice.Statement, scope, [.. path, text.Condition(choice.Condition, scope)], reasons)
                    && Reasons(choice.Else?.Statement, scope, [.. path, text.Condition(choice.Condition, scope, negated: true)], reasons);
            default: return Exits.Of(statement) == Leaves.None;
        }
    }

    private void Local(LocalDeclarationStatementSyntax local, Binding scope, StepList steps)
    {
        int before = steps.Count;
        foreach (var variable in local.Declaration.Variables)
        {
            if (variable.Initializer == null) continue;
            var value = CodeModel.Strip(variable.Initializer.Value);
            if (value is InvocationExpressionSyntax call && SpawnChain(call, scope) is { } chain) Whole(value, scope, steps, () => AddSpawnChain(chain, call, Place.Value, code.Declared(variable), scope, steps));
            else if (value is AnonymousFunctionExpressionSyntax held && !(code.Declared(variable) is ILocalSymbol symbol && code.IsSettled(symbol)) && effects.HasEffects(held.Body)) Later(held, "code kept in " + Words.Lower(variable.Identifier.Text), scope, steps);
            // A callback with a name is read where the name is used.
            else if (value is AnonymousFunctionExpressionSyntax) continue;
            else Evaluate(variable.Initializer.Value, null, Place.Value, scope, steps);
        }
        if (steps.Count == before) Detail(local, sites.Get(local, Place.Before, scope), steps);
    }

    private void If(IfStatementSyntax choice, Binding scope, StepList steps)
    {
        if (text.Known(choice.Condition, scope) is { } known)
        {
            // The caller already decided this one, so only one side can run from here.
            if (known) Statement(choice.Statement, scope, steps);
            else if (choice.Else != null) Statement(choice.Else.Statement, scope, steps);
            return;
        }
        Evaluate(choice.Condition, null, Place.Value, scope, steps);
        bool safety = IsSafetyCheck(choice.Condition);
        if (choice.Else == null && Exits.IsBare(choice.Statement))
        {
            string condition = text.Condition(choice.Condition, scope, negated: true);
            string? otherwise = Exits.Only(choice.Statement) switch
            {
                ThrowStatementSyntax => "it fails with an error",
                ContinueStatementSyntax => "on to the next one",
                BreakStatementSyntax stop => Exits.Breaks(stop) == Leaves.Choice ? "leave this choice" : "leave the loop",
                _ => Exits.IsInLoop(choice) ? "everything here stops" : null
            };
            steps.Add(new GuardStep(Words.Clip(condition, 200), otherwise, safety, Span(choice), sites.Get(choice, Place.After, scope)));
            return;
        }
        var branches = new List<LogicBranch>();
        var refused = new List<string>();
        var current = choice;
        StatementSyntax? last;
        while (true)
        {
            string condition = text.Condition(current.Condition, scope);
            branches.Add(new LogicBranch(Words.Clip(condition, 200), false, Block(current.Statement, scope), Span(current), sites.Get(current.Statement, Place.Body, scope), IsSafetyCheck(current.Condition),
                refused.Count == 0 ? null : Words.All([.. refused, condition])));
            refused.Add(text.Condition(current.Condition, scope, negated: true));
            last = current.Else?.Statement;
            if (last is IfStatementSyntax next && !effects.HasEffects(next.Condition) && text.Known(next.Condition, scope) == null) { current = next; continue; }
            if (last != null) branches.Add(new LogicBranch("otherwise", true, Block(last, scope), Span(last), sites.Get(last, Place.Body, scope), Meaning: Words.All(refused)));
            break;
        }
        steps.Add(new DecisionStep(null, branches, Span(choice), sites.Get(choice, Place.Before, scope)));
        Gate(choice, scope, steps, Exact(choice, scope), safety);
    }

    // When the branches that leave come first and always leave, what follows needs exactly that
    // none of them was taken.
    private string? Exact(IfStatementSyntax choice, Binding scope)
    {
        var refused = new List<string>();
        StatementSyntax? current = choice;
        while (current is IfStatementSyntax test && Exits.Always(test.Statement))
        {
            refused.Add(text.Condition(test.Condition, scope, negated: true));
            current = test.Else?.Statement;
        }
        if (refused.Count > 0 && Exits.Of(current) == Leaves.None) return Words.All(refused);
        return refused.Count == 0 && choice is { Else.Statement: var otherwise } && Exits.Always(otherwise) && Exits.Of(choice.Statement) == Leaves.None ? text.Condition(choice.Condition, scope) : null;
    }

    // Checks that something is there at all. They are real conditions and always shown; marking
    // them lets a summary say "and it exists" more quietly than a rule of the game.
    private bool IsSafetyCheck(ExpressionSyntax condition) => ExpressionText.Flatten(condition, CodeModel.Strip(condition).Kind()).All(term =>
    {
        if (term is PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not) term = CodeModel.Strip(not.Operand);
        if (term is MemberAccessExpressionSyntax { Name.Identifier.Text: "Active" } active) return CodeModel.Is(code.Type(active.Expression), "Entity");
        var subject = term switch
        {
            BinaryExpressionSyntax b when (b.IsKind(SyntaxKind.EqualsExpression) || b.IsKind(SyntaxKind.NotEqualsExpression)) && ExpressionText.IsNull(b.Right) => b.Left,
            IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax { Expression: var c } } p when ExpressionText.IsNull(c) => p.Expression,
            IsPatternExpressionSyntax { Pattern: UnaryPatternSyntax { Pattern: ConstantPatternSyntax { Expression: var c } } } p when ExpressionText.IsNull(c) => p.Expression,
            _ => null
        };
        return subject != null && code.Symbol(CodeModel.Strip(subject)) is ILocalSymbol or IParameterSymbol;
    });

    private void Switch(SwitchStatementSyntax choice, Binding scope, StepList steps)
    {
        Evaluate(choice.Expression, null, Place.Value, scope, steps);
        Unseen(choice, scope, steps);
        foreach (var asked in choice.Sections.SelectMany(s => s.Labels).OfType<CasePatternSwitchLabelSyntax>()) if (asked.WhenClause != null) Whole(asked.WhenClause.Condition, scope, steps, () => { });
        string subject = text.SwitchSubject(choice.Expression, scope);
        var branches = choice.Sections.Select(section =>
        {
            var cases = section.Labels.Select(label => label switch
            {
                CaseSwitchLabelSyntax c => text.CaseWords(c.Value, choice.Expression, scope),
                CasePatternSwitchLabelSyntax p => text.CaseWords(p.Pattern, choice.Expression, scope) + (p.WhenClause == null ? "" : " when " + text.Condition(p.WhenClause.Condition, scope)),
                _ => "anything else"
            }).ToList();
            var body = new StepList();
            All(section.Statements is [.., BreakStatementSyntax] ? section.Statements.Take(section.Statements.Count - 1) : section.Statements, scope, body);
            return new LogicBranch(Words.Clip($"{subject} is {Words.List(cases)}", 200), section.Labels.Any(l => l is DefaultSwitchLabelSyntax), body.ToBlock(), Span(section), sites.Get(section, Place.Body, scope));
        }).ToList();
        steps.Add(new DecisionStep(subject, branches, Span(choice), sites.Get(choice, Place.Before, scope)));
    }

    private void ForEach(CommonForEachStatementSyntax loop, ISymbol? item, Binding scope, StepList steps)
    {
        Evaluate(loop.Expression, null, Place.Value, scope, steps);
        bool collisions = ElementType(code.Type(loop.Expression))?.Name == "CollisionEvent";
        Unseen(loop, scope, steps, c => c.Kind != Runs.Piece && c.Method?.Name == "GetEnumerator");
        var body = new StepList();
        Unseen(loop, scope, body, c => c.Method?.Name != "Dispose" && c.Kind != Runs.End);
        body.AddRange(Block(loop.Statement, scope).Steps);
        steps.Add(new LoopStep(collisions ? "For each collision" : "For each " + Each(loop.Expression, item, scope), body.ToBlock(), collisions, Span(loop), sites.Get(loop.Statement, Place.Body, scope)));
    }

    private static ITypeSymbol? ElementType(ITypeSymbol? type) => type is INamedTypeSymbol { TypeArguments.Length: 1 } generic ? generic.TypeArguments[0] : (type as IArrayTypeSymbol)?.ElementType;

    private string Each(ExpressionSyntax source, ISymbol? item, Binding scope)
    {
        source = CodeModel.Strip(source);
        if (source is InvocationExpressionSyntax call && code.Symbol(call) is IMethodSymbol method && CodeModel.InEngine(method))
        {
            if (method.Name == "GetEntitiesWithTag") return text.Describe(source, scope);
            if (method.Name.StartsWith("GetEntitiesWith", StringComparison.Ordinal) && method.TypeArguments.Length > 0)
                return "entity with " + Words.List(method.TypeArguments.Select(t => Words.ComponentName(t.Name)).ToList(), "and");
        }
        return item == null ? "item in " + text.Describe(source, scope) : $"{Words.Lower(item.Name)} in {text.Describe(source, scope)}";
    }

    private void For(ForStatementSyntax loop, Binding scope, StepList steps)
    {
        foreach (var variable in loop.Declaration?.Variables ?? []) Evaluate(variable.Initializer?.Value, null, Place.Value, scope, steps);
        foreach (var first in loop.Initializers) Evaluate(first, null, Place.Value, scope, steps);
        string? count = PlainCount(loop, scope);
        var body = new StepList();
        AddChecks(loop.Condition, scope, body, " (to check, every round)");
        Statement(loop.Statement, scope, body);
        if (count == null) foreach (var next in loop.Incrementors) AddChecks(next, scope, body, " (after every round)");
        steps.Add(new LoopStep(count ?? Words.Clip("Loop: for (" + Header(loop) + ")", 160), body.ToBlock(), false, Span(loop), sites.Get(loop.Statement, Place.Body, scope)));

        static string Header(ForStatementSyntax loop) =>
            $"{(loop.Declaration != null ? Flat(loop.Declaration) : string.Join(", ", loop.Initializers.Select(Flat)))}; {(loop.Condition == null ? "" : Flat(loop.Condition))}; {string.Join(", ", loop.Incrementors.Select(Flat))}";
    }

    // Only a counter that goes up by one and is touched nowhere else can be put into words.
    private string? PlainCount(ForStatementSyntax loop, Binding scope)
    {
        if (loop.Declaration?.Variables is not [{ Initializer.Value: var start } variable] || code.Declared(variable) is not ILocalSymbol counter) return null;
        if (loop.Condition is not BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LessThanExpression or (int)SyntaxKind.LessThanOrEqualExpression } limit || !IsCounter(limit.Left)) return null;
        if (loop.Incrementors is not [var next] || !(next switch
        {
            PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" } p => IsCounter(p.Operand),
            PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" } p => IsCounter(p.Operand),
            AssignmentExpressionSyntax { OperatorToken.Text: "+=" } a => IsCounter(a.Left) && code.Constant(a.Right) is 1,
            _ => false
        })) return null;
        if (loop.Statement.DescendantNodes().OfType<IdentifierNameSyntax>().Where(IsCounter).Any(id => id.Parent is AssignmentExpressionSyntax a && a.Left == id
            || id.Parent is PostfixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } or PrefixUnaryExpressionSyntax { OperatorToken.Text: "++" or "--" } || id.Parent is ArgumentSyntax { RefKindKeyword.RawKind: not 0 })) return null;
        if (code.Constant(start) is not 0 || limit.IsKind(SyntaxKind.LessThanOrEqualExpression))
            return $"For {Words.Lower(counter.Name)} from {text.Describe(start, scope)} {(limit.IsKind(SyntaxKind.LessThanOrEqualExpression) ? "to" : "up to but not including")} {text.Describe(limit.Right, scope)}";
        return CodeModel.Strip(limit.Right) is MemberAccessExpressionSyntax { Name.Identifier.Text: "Count" or "Length" } sized && !code.IsOwn(code.Symbol(sized))
            ? "For each of " + text.Describe(sized.Expression, scope) : $"Repeat {text.Describe(limit.Right, scope)} times";

        bool IsCounter(ExpressionSyntax e) => SymbolEqualityComparer.Default.Equals(code.Symbol(CodeModel.Strip(e)), counter);
    }

    private LogicBlock LoopBody(ExpressionSyntax? before, StatementSyntax body, ExpressionSyntax? after, Binding scope)
    {
        var steps = new StepList();
        AddChecks(before, scope, steps, " (to check, every round)");
        Statement(body, scope, steps);
        AddChecks(after, scope, steps, " (to check, every round)");
        return steps.ToBlock();
    }

    private void AddChecks(ExpressionSyntax? expression, Binding scope, StepList steps, string note)
    {
        var checks = new StepList();
        Evaluate(expression, null, Place.Value, scope, checks);
        foreach (var step in checks.ToBlock().Steps) steps.Add(step is ActionStep action ? action with { Text = action.Text + note } : step);
    }

    private void Try(TryStatementSyntax attempt, Binding scope, StepList steps)
    {
        var handlers = attempt.Catches.Select(c =>
        {
            if (c.Filter != null) Whole(c.Filter.FilterExpression, scope, steps, () => { });
            string words = "if that fails" + (c.Declaration == null ? "" : " with " + Words.Lower(c.Declaration.Type.ToString().Split('.')[^1])) + (c.Filter == null ? "" : ", when " + text.Condition(c.Filter.FilterExpression, scope));
            return new LogicBranch(Words.Clip(words, 200), false, Block(c.Block, scope), Span(c), sites.Get(c.Block, Place.Body, scope));
        }).ToList();
        steps.Add(new TryStep(Block(attempt.Block, scope), handlers, attempt.Finally == null ? null : Block(attempt.Finally.Block, scope), Span(attempt), sites.Get(attempt, Place.Before, scope)));
    }

    private string MethodNode(IMethodSymbol method, INamedTypeSymbol? self)
    {
        method = method.OriginalDefinition;
        // A scene's own methods, inherited ones included, always run on this scene.
        bool ofScene = Inherits(scene, method.ContainingType);
        string id = method.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var body = CodeModel.BodyOf(method) ?? method.DeclaringSyntaxReferences.Concat(method.ContainingType.DeclaringSyntaxReferences).First().GetSyntax(code.Cancel);
        if (method.MethodKind == MethodKind.LocalFunction) id += "@" + body.SpanStart;
        if (method.MethodKind is MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove) id += " " + method.MethodKind;
        if (methods.ContainsKey(id)) return id;
        var declaration = body.FirstAncestorOrSelf<SyntaxNode>(n => n is MemberDeclarationSyntax or LocalFunctionStatementSyntax) ?? body;
        string name = method.MethodKind switch
        {
            MethodKind.PropertySet => "When " + Words.Lower(method.AssociatedSymbol!.Name) + " changes",
            MethodKind.PropertyGet => "Work out " + Words.Lower(method.AssociatedSymbol!.Name),
            MethodKind.Constructor => "Make " + Words.A(Words.ComponentName(method.ContainingType.Name)),
            MethodKind.StaticConstructor => "First use of " + Words.ComponentName(method.ContainingType.Name),
            MethodKind.Destructor => "When " + Words.A(Words.ComponentName(method.ContainingType.Name)) + " is thrown away",
            MethodKind.UserDefinedOperator => $"{Words.Title(method.ContainingType.Name)}: {Words.Lower(method.Name.Replace("op_", ""))}",
            MethodKind.Conversion => $"Turn {string.Join(", ", method.Parameters.Select(p => TypeWords(p.Type)))} into {Words.A(TypeWords(method.ReturnType))}",
            MethodKind.EventAdd or MethodKind.EventRemove => (method.MethodKind == MethodKind.EventAdd ? "Start" : "Stop") + " listening to " + Words.Lower(method.AssociatedSymbol!.Name),
            _ => Words.Title(method.Name)
        } + (code.IsIterator(method) ? ", a piece at a time" : "");
        methods[id] = new LogicMethod(id, name, ofScene ? "" : Words.Sentence(Words.ComponentName(method.ContainingType.Name)), LogicBlock.Empty, Span(declaration), effects.IsCosmetic(method));
        methods[id] = methods[id] with { Body = method.MethodKind == MethodKind.Constructor ? Construct(method, Binding.None.For(ofScene ? scene : null)) : Block(body, Binding.None.For(ofScene ? scene : null), method) };
        return id;
    }

    // A lambda kept in a variable, as a behaviour that whatever runs it can point to.
    private string KeptNode(AnonymousFunctionExpressionSyntax lambda, string name)
    {
        string id = $"kept@{lambda.SyntaxTree.FilePath}:{lambda.SpanStart}";
        if (methods.ContainsKey(id)) return id;
        methods[id] = new LogicMethod(id, Words.Sentence("Code kept in " + name), "", LogicBlock.Empty, Span(lambda), false);
        methods[id] = methods[id] with { Body = Block(lambda.Body, Binding.None.For(lambda.FirstAncestorOrSelf<TypeDeclarationSyntax>() is { } type && code.Declared(type) is INamedTypeSymbol owner && Inherits(scene, owner) ? scene : null)) };
        return id;
    }

    private static string TypeWords(ITypeSymbol type) => type.SpecialType != SpecialType.None ? type.ToDisplayString() : Words.ComponentName(type.Name);

    private static bool Inherits(INamedTypeSymbol? type, INamedTypeSymbol wanted)
    {
        for (; type != null; type = type.BaseType) if (SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, wanted.OriginalDefinition)) return true;
        return false;
    }
}

internal sealed record EventEntry(SyntaxNode Body, Binding Scope);
