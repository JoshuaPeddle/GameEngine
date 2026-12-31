namespace GameEngine.Editor.Graph.Model;

// `Code` is a statement the reader could not put into words: it is shown as written. `Detail`
// is one it understood and judged to be bookkeeping: it is hidden by default, and counted.
public enum StepKind { State, Motion, Timer, Spawn, Remove, Sound, Say, Scene, Visual, Call, Wait, Code, Detail }

public enum TriggerKind { Start, Key, Pointer, Button, Signal, Frame }

public sealed record SourceSpan(string FilePath, int StartLine, int EndLine, string Code, int Start = 0)
{
    public string FileName => Path.GetFileName(FilePath);
    public override string ToString() => $"{FileName}:{StartLine}";
}

public sealed record LogicBlock(IReadOnlyList<LogicStep> Steps)
{
    public static LogicBlock Empty { get; } = new([]);

    public IEnumerable<LogicStep> Descendants()
    {
        foreach (var step in Steps)
        {
            yield return step;
            foreach (var child in step.Children)
                foreach (var nested in child.Descendants())
                    yield return nested;
        }
    }
}

// `Site` identifies the place in the code whose runs are counted for this step, or is -1.
public abstract record LogicStep(SourceSpan Source, int Site)
{
    public virtual IEnumerable<LogicBlock> Children => [];
}

public sealed record ActionStep(StepKind Kind, string Text, SourceSpan Source, int Site,
    string? Target = null, string? Subject = null, string? Extra = null) : LogicStep(Source, Site)
{
    // What the player gets to read when this step puts up or says a text: every way it can turn out.
    public IReadOnlyList<ShownText> Shows { get; init; } = [];
}

// A text on the screen. Values in it are named in braces, "HULL {hull}". `When` is null when it
// is shown whatever happens.
public sealed record ShownText(string Text, string? When);

// Everything after a guard in the same block needs its condition. `Otherwise` says what happens
// instead when that is more than simply stopping here.
public sealed record GuardStep(string Condition, string? Otherwise, bool IsSafety, SourceSpan Source, int Site) : LogicStep(Source, Site);

// `Meaning` is the whole condition of a later branch, earlier refusals included, for places that
// show it on its own.
public sealed record LogicBranch(string Condition, bool IsOtherwise, LogicBlock Body, SourceSpan Source, int Site, bool IsSafety = false, string? Meaning = null);

public sealed record DecisionStep(string? Subject, IReadOnlyList<LogicBranch> Branches, SourceSpan Source, int Site) : LogicStep(Source, Site)
{
    public override IEnumerable<LogicBlock> Children => Branches.Select(b => b.Body);

    // A later branch of an if chain also needs every earlier one to have failed.
    public string Lead(LogicBranch branch) =>
        branch.IsOtherwise && Subject == null ? "otherwise"
        : (Subject == null && branch != Branches[0] ? "otherwise, if " : "if ") + branch.Condition;
}

public sealed record LoopStep(string Text, LogicBlock Body, bool IsCollision, SourceSpan Source, int Site) : LogicStep(Source, Site)
{
    public override IEnumerable<LogicBlock> Children => [Body];
}

// Code handed to something else to run: whether and when it runs is not known here.
public sealed record CallbackStep(string Text, LogicBlock Body, SourceSpan Source, int Site) : LogicStep(Source, Site)
{
    public override IEnumerable<LogicBlock> Children => [Body];
}

public sealed record TryStep(LogicBlock Body, IReadOnlyList<LogicBranch> Handlers, LogicBlock? Finally, SourceSpan Source, int Site) : LogicStep(Source, Site)
{
    public const string AfterwardsText = "afterwards, even if it failed or stopped";
    public override IEnumerable<LogicBlock> Children => [Body, .. Handlers.Select(h => h.Body), .. Finally == null ? [] : new[] { Finally }];
}

public sealed record StopStep(string Text, SourceSpan Source, int Site) : LogicStep(Source, Site);

public sealed record LogicEvent(string Id, TriggerKind Kind, string Title, string? Note, LogicBlock Body, SourceSpan Source)
{
    // What the code calls the action a key is bound to, "SiegeDash".
    public string? Action { get; init; }
}

public sealed record LogicMethod(string Id, string Title, string Owner, LogicBlock Body, SourceSpan Source, bool IsCosmetic);

public sealed record StateTransition(string? From, string To, string Trigger, string? Condition, SourceSpan Source, int Site)
{
    // Every condition on the way there. `Condition` has only the last of them, for a label.
    public IReadOnlyList<string> Rule { get; init; } = [];
}

// `Holder` and `Member` name the variable, and `Values` its constants in the order of `States`,
// so a running scene can be asked which stage it is in. `NotFollowed` lists the places that set
// the stage in a way the reader could not work out, so a missing arrow is never a silent one.
public sealed record StateMachine(string Name, string? Initial, IReadOnlyList<string> States,
    IReadOnlyList<StateTransition> Transitions, string Holder, string Member, IReadOnlyList<long> Values, IReadOnlyList<SourceSpan> NotFollowed)
{
    // How conditions name this variable, "quest stage".
    public string Variable { get; init; } = "";

    // Stages that are only numbers in the code.
    public bool IsNumbered => States.All(s => s.StartsWith("Stage ", StringComparison.Ordinal) && int.TryParse(s.AsSpan(6), out _));
}

public sealed record SceneLogic(string Name, string FullName, SourceSpan Source, IReadOnlyList<LogicEvent> Events,
    IReadOnlyDictionary<string, LogicMethod> Methods, IReadOnlyList<StateMachine> Machines, int SiteCount, IReadOnlySet<int> SharedSites, int ErrorCount)
{
    public IEnumerable<LogicBlock> Bodies => Events.Select(e => e.Body).Concat(Methods.Values.Select(m => m.Body));

    public int StepCount => Bodies.Sum(body => body.Descendants().Count());
}
