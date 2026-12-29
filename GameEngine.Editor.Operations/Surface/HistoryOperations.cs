using System.ComponentModel;

namespace GameEngine.Editor.Operations.Surface;

internal sealed class HistoryOperations(EditorSession session)
{
    [Operation("history", "See what was done", ReadOnly = true, Idempotent = true)]
    [Description("Lists what was done to this project, newest last, by this and earlier sessions, and names the changes that undo and redo would take next.")]
    public OperationResult Read(
        [Description("How many events to return, 1 to 200. Defaults to 30.")] int? limit = null)
    {
        var project = session.Require();
        if (limit is < 1 or > 200)
            throw new OperationException($"limit must be from 1 to 200, but was {limit}.");

        var events = project.Activity.Recent(limit ?? 30);
        var (undo, redo) = project.Journal.Next();
        return OperationResult.Of($"{events.Count} recent events.", new
        {
            nextUndo = undo?.Description,
            nextRedo = redo?.Description,
            events = events.Select(e => new { e.At, e.Session, e.Operation, e.Succeeded, e.Summary })
        });
    }

    [Operation("undo", "Undo the last change", Destructive = true)]
    [Description("Takes back the most recent change made to the project's files through these operations, whichever session made it. Refuses, and touches nothing, if one of the files was changed since by something else.")]
    public async Task<OperationResult> Undo(CancellationToken cancellation = default)
    {
        var project = session.Require();
        var entry = await project.Journal.UndoAsync(cancellation);
        return OperationResult.Of($"Undid: {entry.Description}.", new { changed = entry.Files.Select(file => file.Path) });
    }

    [Operation("redo", "Redo the last undone change", Destructive = true)]
    [Description("Makes the change that undo last took back again.")]
    public async Task<OperationResult> Redo(CancellationToken cancellation = default)
    {
        var project = session.Require();
        var entry = await project.Journal.RedoAsync(cancellation);
        return OperationResult.Of($"Redid: {entry.Description}.", new { changed = entry.Files.Select(file => file.Path) });
    }
}
