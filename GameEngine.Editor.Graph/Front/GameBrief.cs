using GameEngine.Editor.Graph.Model;

namespace GameEngine.Editor.Graph.Front;

public enum BriefPart { Round, Story, Controls, Buttons, Counts, Ends, Modes }

// One thing to know about a game. `Text` is what a player would say. When that leaves out a
// condition `IsShort` is set, and it is shown with an ellipsis. `Details` always has all of it,
// as the graph words it. `Quote` is what the game itself puts on the screen there.
public sealed record BriefLine(string Lead, string Text, SourceSpan Source, string Target)
{
    public bool IsShort { get; init; }
    public IReadOnlyList<string> Details { get; init; } = [];
    public string? Quote { get; init; }
    // The conditions that have to hold, all of them.
    public IReadOnlyList<string> Rule { get; init; } = [];
    // The step it is about, when it is about one.
    public SourceSpan? Step { get; init; }

    // As it is shown.
    public string Shown => IsShort ? Text + " …" : Text;
}

public sealed record BriefSection(BriefPart Part, string Title, string? Note, IReadOnlyList<BriefLine> Lines);

// The first page of a game: what somebody who did not write it wants to know in a minute.
// Everything on it is read from the code, and where the code does not say, neither does it.
public sealed record GameBrief(string Title, IReadOnlyList<string> Opening, StateMachine? Round, IReadOnlyList<BriefSection> Story, IReadOnlyList<BriefSection> Sections, string Foot)
{
    // Where a line leads that is about all of it.
    public const string WholeScene = "scene";

    public IEnumerable<BriefSection> All => Story.Concat(Sections);
}
