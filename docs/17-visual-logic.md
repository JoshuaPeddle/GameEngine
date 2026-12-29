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
rules such as "if hull ≤ 0: phase becomes Defeat".

![Void Siege after a scripted run](logic-graph/void-siege-played.png)

**Step by step.** Down the page means "and then". To the right means "if" or "for each".

![Snake, every step](logic-graph/snake-steps.png)

**Large scenes.** Above 30 behaviours, a card each stops being readable. Behaviours are listed by
the source file they live in, and each line opens.

![Emberbrook overview](logic-graph/emberbrook-overview.png)

**Live.** Play runs the scene beside the graph. A step flashes when its code runs, settles to a
faint glow if it runs every frame, and shows its run count or "never". The current stage is
outlined. This works by compiling a copy of the code with counters added; no file on disk and no
engine code changes.

### How it reads code

1. Find `Initialize`, `Update`, and every callback bound to a key, pointer, on-screen button or
   C# event. Scenes wrap binding in helpers such as `Bind(input, GeKeys.Space, "Dash", () => ...)`,
   so arguments are followed from the call site into the helper.
2. Turn each statement into a step: state change, movement, timer, spawn, removal, sound, message,
   scene change or call. An early `return` becomes "only if". Tag tests in either order become
   "ball hits wall". A field reduced by the frame time is a timer, so `fireTimer <= 0` reads
   "fire timer has run out".
3. Find stages: an enum or a set of constants that the code both assigns and tests. Follow every
   trigger through the calls, tracking which stages are still possible, to get the transitions.
4. Keep what is not recognised as a "code detail". Headers count them ("Not shown: 4 code details")
   and a checkbox shows them, so the graph never hides something silently.

### Staying readable and stable

- **Grouping:** by trigger, then behaviour, then source file. Keys and buttons that do one thing
  share a table.
- **Collapsing:** calls stay closed on large scenes. Looks (text, animation, scale) are off by default.
- **Level of detail:** far out, cards show only a large title.
- **Shared helpers:** a behaviour used in four or more places sits in its own column without wires.
- **Stable layout:** a flow is laid out from the shape of the code, with no solver and no
  randomness. A new step moves only what follows it, and a test holds that.

### Links to source

Every step carries its file, line range and text. Clicking one shows the C# beside the graph and
raises `LogicPanel.SourcePicked`, which an editor can use to move its caret.

## Is it honest?

A wrong graph is worse than none, so the tests aim at that:

- Every statement in every demo scene's reachable methods maps to a step or a counted detail.
- Every step's line number contains its code.
- Traced Void Siege ends in exactly the same state as untraced Void Siege after 400 frames.
- Every phase change seen while playing Void Siege is on its graph.
- Every demo scene except Emberbrook runs traced without a fault. Emberbrook saves to the
  player's real save folder, so tests leave it out; it was traced by hand on its welcome screen.

Could a person understand each game from its picture?

- **Pong and Snake: yes.** Keys, collisions, scoring and restart read straight off the page.
- **Void Siege and Void Salvage: yes for the rules, no for the feel.** Stages, damage, upgrades and
  salvage are clear. Enemy movement is not, because it is vector arithmetic.
- **Emberbrook: only as a map.** You can see the quests, triggers and where each behaviour lives.
  You then have to open cards. Nobody will grasp the whole RPG from one image.

This is one agent's reading of the images. The real test is a person who has not seen the code.

## Known limits

- **Names decide the quality.** `Contact(a, b)` stays "a" and "b". Clear names in scene code now
  pay off twice, which is worth adding to the agent guidelines.
- Vector and layout arithmetic is shortened, not explained.
- Logic hidden in data (JSON levels), property getters or LINQ queries is shown thinly or not at all.
- Some stages stay numbers ("Stage 2"), because the code uses integers for quests.
- Two transitions that share one line of code cannot be told apart while tracing, so neither lights.
- Overview cards show the last two conditions and an ellipsis when there are more. The step view has them all.
- Phrases are English and tuned to this engine's API. A new state machine or event helper in Core
  would need a few lines here to be recognised. Until then it appears as ordinary calls.
- Playing a scene has its normal side effects, including saves.

## Graph libraries checked (December 2026)

| Library | Licence | State | Fit |
|---|---|---|---|
| [NodeEditorAvalonia](https://github.com/wieslawsoltes/NodeEditor) 12.2.0 | MIT | Active, Avalonia 12.2 | Best of these, but built for editing diagrams |
| [NodifyAvalonia](https://github.com/BAndysc/nodify-avalonia) 6.6.0 | MIT | Active, package targets Avalonia 11.1 | Wrong Avalonia version |
| [Nodify.Avalonia](https://www.nuget.org/packages/Nodify.Avalonia) 2.0.0 | MIT | Avalonia 12, under 10,000 downloads | Young, editing focused |
| [AvaloniaGraphControl](https://github.com/Oaz/AvaloniaGraphControl) 0.7.0 | MIT | Package targets Avalonia 11.3 | Wrong Avalonia version |
| [MSAGL](https://github.com/microsoft/automatic-graph-layout) 1.1.6 | MIT style | Last release tag 2022 | Layout only, and its positions can shift as a graph changes |

All the licences suit a public repo and commercial games. None was added. The canvas is about 450
lines on Skia, which is already a dependency. Drawing directly gives headless PNG export, level of
detail and live highlights from the same code.

## Next step: a panel in the editor

`LogicPanel` is a plain Avalonia `UserControl` with no window, so it can sit beside the preview.
`GameEngine.Editor` was being changed in parallel, so nothing there was touched. The hookup:

1. Reference `GameEngine.Editor.Graph` from `GameEngine.Editor` and place a `LogicPanel` in a tab
   next to the code editor.
2. Expose the live `Compilation` from `SceneProjectCompiler` and wrap it in a `LogicProject`, so the
   graph updates on each recompile without opening the project twice.
3. On `SourcePicked`, select the file and line in the code editor. When the caret moves, select the
   matching step.
4. Run the editor's own preview from the traced build, instead of the panel's second preview.
5. Let the MCP server return `GraphPainter.ToBitmap` images and the step list, so an agent can show
   its work and check that what it wrote reads the way it meant.

## Effort for a full version

The prototype, its tests and this document took one agent session of roughly an hour. On that basis:

| Piece | Size |
|---|---|
| Editor panel, steps 1 to 4 above | One or two sessions |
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
