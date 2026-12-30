using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Extraction;

// Collects a block's steps. After a statement that might leave the block, the condition for
// getting past it waits here and is written down as soon as anything follows.
internal sealed class StepList
{
    private readonly List<LogicStep> steps = [];
    private readonly HashSet<LogicStep> implied = [];
    private Func<GuardStep>? pending;

    public int Count => steps.Count;
    public LogicStep this[int index] { get => steps[index]; set => steps[index] = value; }

    public void Add(LogicStep step)
    {
        Settle();
        steps.Add(step);
    }

    public void AddRange(IEnumerable<LogicStep> more)
    {
        foreach (var step in more) Add(step);
    }

    public void OnlyIfPast(Func<GuardStep> guard)
    {
        Settle();
        pending = guard;
    }

    private void Settle()
    {
        if (pending is not { } guard) return;
        pending = null;
        var step = guard();
        steps.Add(step);
        implied.Add(step);
    }

    // Whether anything from this step on might not run after all.
    public bool IsCertainSince(int index) => pending == null && steps.Skip(index).All(s => s is ActionStep);

    public int FindLast(Predicate<LogicStep> match) => steps.FindLastIndex(match);

    public LogicBlock ToBlock()
    {
        for (int i = steps.Count - 1; i >= 0; i--)
            if (implied.Contains(steps[i]) && steps.Skip(i + 1).All(s => s is ActionStep { Kind: StepKind.Detail })) steps.RemoveAt(i);
        return new LogicBlock(steps.ToList());
    }
}
