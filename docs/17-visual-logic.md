# Seeing game logic as a graph

AI agents write most of the C# in a game made with this engine. A person has to understand and
review it. This document looks at an Unreal Blueprint style view for that person, recommends one
approach, and describes the prototype in `GameEngine.Editor.Graph`.

**Recommendation:** derive the graph from the C# with Roslyn, and light it up from a running
scene. Keep it read-only. C# stays the only source of truth, so there is no second file to go
stale and nothing extra for an agent to write.

Try it:

```bash
dotnet run --project GameEngine.Editor.Graph.Desktop -- --project GameEngine.Demo/GameEngine.Demo.csproj --scene SceneSnake
dotnet run --project GameEngine.Editor.Graph.Desktop -- --export out --project GameEngine.Demo/GameEngine.Demo.csproj --scene SceneVoidSiege
```

The second form writes a PNG with no display. `--view flow --expand 5` draws every step,
`--view "Hurt player"` draws one behaviour, and `--play 20 --hold Space,D` runs the scene first
and prints how often each step ran.

## The four approaches

| | Derived from C# | Recorded from a run | Graph authored by agents | Two-way editing |
|---|---|---|---|---|
| Source of truth | C# | C# | The graph file | Both, kept in step |
| Can it disagree with the game? | Only if the reader has a bug, and tests check it against runs | No, for what ran | Yes, unless C# is generated from it | Yes, on every edit it cannot map |
| Shows code that has not run | Yes | No, so a boss on wave 5 is missing until somebody reaches it | Yes | Yes |
| Shows what really happened | No | Yes | No | No |
| Cost to agents | None | None | A second language to write and debug, with far less training data than C# | None, but their style must stay inside what the mapper accepts |
| Works on existing games | Yes | Yes | No, they need rewriting | Partly |
| Main weakness | Names are only as clear as the code | Needs somebody to play | Loses the C# toolchain | Reformatting, comments and helpers break the mapping |

The first two complete each other, so the prototype does both: structure from the code, and
highlights and counts from a run. Authored graphs move the problem, because someone still has to
review them. Two-way editing costs the most and serves the secondary need. A limited form, such
as editing a number on a card and writing it back to one literal, would be safe to add later.

## What to take from Unreal, and what to avoid

Good for a reader:

- **Events are the entry points.** You start at "when this happens", not at line 1.
- **Execution is a visible line**, separate from data.
- **You can watch it run.** The [Blueprint Debugger](https://dev.epicgames.com/documentation/en-us/unreal-engine/blueprint-debugger-in-unreal-engine)
  has an execution trace, breakpoints and watched values.
- **Graphs collapse.** Epic documents [collapsing nodes](https://dev.epicgames.com/documentation/unreal-engine/collapsing-graphs-in-unreal-engine)
  into a graph, function or macro, and [comment boxes](https://dev.epicgames.com/documentation/en-us/unreal-engine/comments-in-unreal-engine)
  that stay readable when zoomed out.

Bad for a reader:

- **One node per operation.** Simple arithmetic becomes a cluster of boxes and wires.
- **Layout is manual work.** Epic's [best practices](https://dev.epicgames.com/documentation/en-us/unreal-engine/blueprint-best-practices-in-unreal-engine)
  ask authors to keep graphs tidy from the start. An agent has no reason to, and nobody would
  want to tidy up after it.
- **Data wires cross everything**, which is where the "spaghetti" comes from.
- **Boxes are not automatically clearer than text.** Green and Petre's
  [study](https://core.ac.uk/works/16724972) is titled "When Visual Programs are Harder to Read
  than Textual Programs". A picture has to leave things out to earn its place.

So the prototype keeps events, execution lines, collapsing and live highlighting. It drops data
wires and arithmetic nodes, writes conditions as short phrases, and lays itself out.

## What the prototype shows

**Overview.** Stages at the top, triggers on the left, behaviours to the right. Each card lists
rules such as "if hull ≤ 0: phase becomes Defeat". Rows that depend on a condition sit in a
bracket under it.

![Void Siege after a scripted run](logic-graph/void-siege-played.png)

**Step by step.** Down the page means "and then". To the right means "if" or "for each".

![Snake, every step](logic-graph/snake-steps.png)

**Large scenes.** Above 30 behaviours, a card each stops being readable. Behaviours are listed by
the source file they live in, and each line opens.

![Emberbrook overview](logic-graph/emberbrook-overview.png)

**Live.** Play runs the scene beside the graph. A step flashes when its code runs, settles to a
faint glow if it runs every frame, and shows its count: "×12" ran twelve times, "not yet" has not
run in this run, and "?" cannot be counted. A count covers every caller of that line. The current
stage is outlined.

## Three rules that keep it honest

An independent review of the first version found that it said untrue things about ordinary C#: it
flattened an `if` and its `else` into one list, showed a base method where an override runs, and
let code after a nested `return` look unconditional. A person trusts a picture, so a wrong one is
worse than none. The reader was rebuilt on three rules:

1. **Keep the shape of the code.** Every `if`, `else`, loop, `switch`, `try`, `catch` and `finally`
   stays where it is. If a statement can leave early at any depth, what follows gets "only if it
   did not stop above". The right side of `&&`, one arm of `?:` and a call behind `?.` each sit
   under the condition that decides them.
2. **Show what is really called.** A virtual call shows the scene's own override. When several
   types could be meant, each is listed. Code handed to something else, such as `Task.Run`, is
   marked as running later.
3. **Say so when unsure.** Only calls on a known list are put into words. Anything else appears
   as written, marked AS CODE. A stage set from a value that cannot be followed puts "This map
   may be missing moves" beside the map. Bookkeeping is hidden but counted ("Not shown: 4 code details").

Two facts about the engine matter here. A normal key binding runs every frame, so it reads "W,
checked every frame" or "While W is down". A one-shot binding runs on press and again on release,
so it reads "A pressed", "A let go" or both, depending on what the handler tests.

### How it is checked

- **Truth tests.** One per C# construct, comparing everything the graph says with the expected outline.
- **Read back.** Random conditions and sums are written in C#, put into English, and the English is
  worked out again. Both must agree for every value tried. This caught wordings that lost
  their brackets and so changed meaning.
- **A second count.** Every demo scene is played twice with the same input. One run is counted by the
  tracer and the other by an unrelated text edit of the source. Every step's count must match.
  Emberbrook alone compares about 1,400 steps.
- **Nothing dropped.** Each change to a field or property, and each call that returns nothing, must
  belong to a step. The test finds them from syntax, without asking the reader.
- **Half-typed code.** Scenes cut off at 40 points must still give a graph.
- **Same game.** Traced Void Siege ends in the same state as untraced, and every phase change seen
  in play is on its map.

### Staying readable and stable

- **Grouping:** by trigger, then behaviour, then source file. Keys and buttons that do one thing share a table.
- **Collapsing:** calls stay closed on large scenes. Looks (text, animation, scale) are off by default.
- **Level of detail:** far out, cards show only a large title.
- **Shared helpers:** a behaviour used in four or more places sits in its own column without wires.
- **Stable layout:** a flow is laid out from the shape of the code, with no solver and no
  randomness. A new step moves only what follows it, and a test holds that.

### Playing never touches real saves

Play compiles a copy of the game with counters added. File paths in the game's code are sent to a
temporary folder, which is deleted afterwards; the game may read its own content but writes to a
copy. A game that uses the network, other programs, native code or another store is not played,
and the panel says why.

### Reading while you type

Reading and compiling run off the UI thread, can be cancelled, and are done once per version of the
code. While the code has errors, the panel keeps the last version without any and says so.

## Could a person understand each game?

- **Pong and Snake: yes.** Keys, collisions, scoring and restart read straight off the page.
- **Void Siege and Void Salvage: yes for the rules, no for the feel.** Stages, damage, upgrades and
  salvage are clear. Enemy movement is not, because it is vector arithmetic.
- **Emberbrook: only as a map.** You can see the quests, triggers and where each behaviour lives.
  You then have to open cards. Nobody will grasp the whole RPG from one image.

This is one agent's reading of the images. The real test is a person who has not seen the code.

## Known limits

- **Names decide the quality.** `Contact(a, b)` stays "a" and "b". Clear names in scene code now
  pay off twice, which is worth adding to the agent guidelines.
- Vector and layout arithmetic is shortened, with an ellipsis, and not explained.
- Shown as code, not in words: `goto`, bit operations, LINQ query syntax with effects, unusual
  loops, pointer code and any call the reader does not know.
- Not shown at all: logic in data files such as JSON levels, user-defined operators and
  conversions that change something, and effects inside other projects or packages the game uses.
- Conditions on an overview card show the last two, and always who touched whom, with an ellipsis
  for the rest. The step view has them all.
- "?" counts: calls behind a second `?.`, calls that return a reference or span, and code in one
  helper that several keys share.
- Two stage moves that share one line of code cannot be told apart while tracing, so neither lights.
- Some stages stay numbers ("Stage 2"), because the code uses integers for quests.
- Phrases are English and tuned to this engine's API. The scene
  helpers in [`16-scripting.md`](16-scripting.md) are understood: a contact found with `TryMatch` or
  `TryGetOther` says "with neither gone yet", because both refuse a contact with something already
  destroyed. Keys mapped by `MapDirections` show "?", because the engine runs them, not the scene.

## Graph libraries checked (December 2026)

| Library | Licence | State | Fit |
|---|---|---|---|
| [NodeEditorAvalonia](https://github.com/wieslawsoltes/NodeEditor) 12.2.0 | MIT | Active, Avalonia 12.2 | Best of these, but built for editing diagrams |
| [NodifyAvalonia](https://github.com/BAndysc/nodify-avalonia) 6.6.0 | MIT | Active, package targets Avalonia 11.1 | Wrong Avalonia version |
| [Nodify.Avalonia](https://www.nuget.org/packages/Nodify.Avalonia) 2.0.0 | MIT | Avalonia 12, under 10,000 downloads | Young, editing focused |
| [AvaloniaGraphControl](https://github.com/Oaz/AvaloniaGraphControl) 0.7.0 | MIT | Package targets Avalonia 11.3 | Wrong Avalonia version |
| [MSAGL](https://github.com/microsoft/automatic-graph-layout) 1.1.6 | MIT | Last release tag 2022 | Layout only, and its positions can shift as a graph changes |

All the licences suit a public repo and commercial games. None was added. The canvas is about 500
lines on Skia, which is already a dependency. Drawing directly gives headless PNG export, level of
detail and live highlights from the same code.

## Next step: a panel in the editor

`LogicPanel` is a plain Avalonia `UserControl` with no window. The hookup in `GameEngine.Editor`:

1. Reference `GameEngine.Editor.Graph`, and place a `LogicPanel` with `ShowsSource = false` in a tab
   next to the code editor.
2. Expose the live `Compilation` from `SceneProjectCompiler`. On each recompile, call
   `panel.UpdateAsync(LogicProject.From(projectPath, compilation))`.
3. On `SourcePicked`, select the file and line in the code editor. When the caret moves, call
   `panel.ShowLine(file, line)`.
4. Later: let the MCP server return `GraphPainter.ToBitmap` images and the step list, so an agent can
   check that what it wrote reads the way it meant.

## Effort for a full version

The first version took one agent session of about an hour, and the rebuild after review about
another hour. On that basis:

| Piece | Size |
|---|---|
| Editor panel, steps 1 to 3 above | Under a session |
| Compare two versions: colour steps an agent added, changed or removed | One session |
| Search, "what changes this value?", keyboard navigation | One session |
| Recognise new Core helpers, levels and more collision styles | One session, then small updates |
| Edit a literal from its card | One session |
| Two-way editing of structure | Not recommended |

The version comparison is the most useful of these for reviewing an agent's work.

## Decisions for the owner

1. **Read-only graph with C# as the source?** Built this way. The alternative is agents authoring graphs.
2. **Panel in the main editor?** Assumed yes. The small window exists only to run the prototype.
3. **What next?** Suggested: the editor panel, then the version comparison.
4. **Ask agents to write for the graph** (stage enums, clear method and parameter names)? Suggested yes.
