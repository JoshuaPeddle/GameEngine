namespace GameEngine.Editor.Operations;

// What a client needs to decide whether to allow a call. Whether to ask a person first is the
// client's business, so these have to be accurate rather than cautious.
[AttributeUsage(AttributeTargets.Method)]
public sealed class OperationAttribute(string name, string title) : Attribute
{
    public string Name => name;

    public string Title => title;

    /// <summary>Changes nothing in the project or on the machine.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Can remove or overwrite work, even where undo would bring it back.</summary>
    public bool Destructive { get; init; }

    /// <summary>Repeating the call with the same arguments has no further effect.</summary>
    public bool Idempotent { get; init; }

    /// <summary>
    /// Arguments of one complete, useful call. It is part of the description and comes back with a
    /// refusal, because some clients shorten or drop what a schema says about nested values.
    /// </summary>
    public string? Example { get; init; }

    /// <summary>Reaches beyond this machine, which includes restoring packages.</summary>
    public bool OpenWorld { get; init; }
}
