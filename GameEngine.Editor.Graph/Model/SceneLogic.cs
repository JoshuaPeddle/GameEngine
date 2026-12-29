namespace GameEngine.Editor.Graph.Model;

public enum StepKind { State, Motion, Timer, Spawn, Remove, Sound, Say, Scene, Visual, Call, Setup }

public enum TriggerKind { Start, Key, Pointer, Button, Signal, Frame, Collision }

public sealed record SourceSpan(string FilePath, int StartLine, int EndLine, string Code)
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
            IEnumerable<LogicBlock> children = step switch
            {
                DecisionStep decision => decision.Branches.Select(b => b.Body),
                LoopStep loop => [loop.Body],
                _ => []
            };
            foreach (var child in children)
                foreach (var nested in child.Descendants())
                    yield return nested;
        }
    }
}

public abstract record LogicStep(SourceSpan Source, int Site);

public sealed record ActionStep(StepKind Kind, string Text, SourceSpan Source, int Site,
    string? Target = null, string? Subject = null, string? Detail = null) : LogicStep(Source, Site);

public sealed record GuardStep(string Condition, SourceSpan Source, int Site) : LogicStep(Source, Site);

// `Meaning` spells out what an "otherwise" stands for, for places that show it on its own.
public sealed record LogicBranch(string Condition, bool IsOtherwise, LogicBlock Body, SourceSpan Source, int Site, string? Meaning = null);

// `Rest` is what must hold for the code after it to run, when its only branch leaves.
public sealed record DecisionStep(string? Question, IReadOnlyList<LogicBranch> Branches, SourceSpan Source, int Site,
    string? Rest = null) : LogicStep(Source, Site);

public sealed record LoopStep(string Text, LogicBlock Body, bool IsCollision, SourceSpan Source, int Site)
    : LogicStep(Source, Site);

public sealed record StopStep(string Text, SourceSpan Source, int Site) : LogicStep(Source, Site);

public sealed record LogicEvent(string Id, TriggerKind Kind, string Title, string? Note, LogicBlock Body,
    SourceSpan Source);

public sealed record LogicMethod(string Id, string Title, string Owner, LogicBlock Body, SourceSpan Source,
    bool IsCosmetic);

public sealed record StateTransition(string? From, string To, string Trigger, string? Condition,
    SourceSpan Source, int Site);

// `Holder` and `Member` name the variable, and `Values` its constants in the order of `States`,
// so a running scene can be asked which stage it is in.
public sealed record StateMachine(string Name, string? Initial, IReadOnlyList<string> States,
    IReadOnlyList<StateTransition> Transitions, string Holder, string Member, IReadOnlyList<long> Values);

public sealed record SceneLogic(string Name, string FullName, SourceSpan Source, IReadOnlyList<LogicEvent> Events,
    IReadOnlyDictionary<string, LogicMethod> Methods, IReadOnlyList<StateMachine> Machines, int SiteCount)
{
    public IEnumerable<LogicBlock> Bodies => Events.Select(e => e.Body).Concat(Methods.Values.Select(m => m.Body));

    public int StepCount => Bodies.Sum(body => body.Descendants().Count());
}
