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

## Four rules that keep it honest

A person trusts a picture, so a wrong one is worse than none. Two independent reviews found the
early versions wrong. The first found untrue statements: an `if` and its `else` flattened into one
list, or a base method shown where an override runs. The second found silence: a property setter
that did three things read as one. The reader now follows these rules:

1. **Keep the shape of the code.** Every `if`, `else`, loop, `switch`, `try`, `catch` and `finally`
   stays where it is. If a statement can leave early at any depth, what follows gets "only if it
   did not stop above". The right side of `&&`, one arm of `?:` and a call behind `?.` each sit
   under the condition that decides them.
2. **Show what is really called.** A virtual call shows the scene's own override. When several
   types could be meant, each is listed. Code handed to something else, such as `Task.Run`, is
   marked as running later.
3. **Show what runs without being written.** Setters, operators, conversions, `Dispose` at the end
   of `using`, enumerators, text made from objects, static constructors and finalizers all run with
   no call in the source. The compiler knows them, so the reader asks it for the list. Such a step
   says "through its own code" and leads there. Code kept in a variable or a list is
   followed to everything the game ever puts there. Calling a method that uses `yield` runs none of
   it, so the call reads "Start wave; it runs a piece each time it is asked". `MoveNext`, `foreach`
   and the LINQ calls that read a sequence say which pieces run there, and a method nobody asks
   says so. An `async` call that is not awaited reads "the rest of it runs after its first wait".
4. **Say so when unsure.** Only calls on a known list are put into words. Anything else appears
   as written, marked AS CODE. A stage set from a value that cannot be followed puts "This map
   may be missing moves" beside the map. So does any place that writes the stage and was not met while following the
   game. Whatever is left over at the end of an expression becomes "This also runs code that is not
   shown". Bookkeeping is hidden but counted ("Not shown: 4 code details").

Two facts about the engine matter here. A normal key binding runs every frame, so it reads "W,
checked every frame" or "While W is down". A one-shot binding runs on press and again on release,
so it reads "A pressed", "A let go" or both, depending on what the handler tests.

### How it is checked

- **Truth tests.** One per C# construct, comparing everything the graph says with the expected outline.
- **Read back.** Random conditions and sums are written in C#, put into English, and the English is
  worked out again. Both must agree for every value tried. This caught wordings that lost
  their brackets and so changed meaning.
- **A second count.** Every demo scene is played with the same input by the tracer and by an
  unrelated text edit of the source. Every step's count must match. Emberbrook alone compares about
  1,400 steps.
- **No silence.** In the same runs, the game reports every piece of its own code that ran and
  changes something. Each must have a step on the graph.
- **Same game.** Every demo scene, and 34 small pieces of awkward C#, also run without counters.
  Everything in the game's memory is compared after every frame, delegates included.
- **Nothing dropped.** Each change to a field or property, and each call that returns nothing, must
  belong to a step. The test finds them from syntax, without asking the reader.
- **Half-typed code.** Scenes cut off at 40 points must still give a graph.
- **Stages.** Every phase change seen while Void Siege plays is on its map.

The quick loop is `dotnet test GameEngine.Editor.Graph.Tests --filter TestCategory!=Thorough`, just
under a minute. Without the filter, all tests take about two and a half minutes.

### Staying readable and stable

- **Grouping:** by trigger, then behaviour, then source file. Keys and buttons that do one thing share a table.
- **Collapsing:** calls stay closed on large scenes. Looks (text, animation, scale) are off by default.
- **Level of detail:** far out, cards show only a large title.
- **Shared helpers:** a behaviour used in four or more places sits in its own column without wires.
- **Stable layout:** a flow is laid out from the shape of the code, with no solver and no
  randomness. A new step moves only what follows it, and a test holds that.

### Playing

**Play runs the game's own code with your permissions, like starting the game. It is not a sandbox
for code you do not trust.** The panel says so beside the button, before the first press.

- **A process of its own.** `GameEngine.Editor.Graph.Worker` runs the game and draws it into memory
  shared with the panel. A crash, `Environment.Exit` or a loop that never ends costs that process
  and one clear message. It is killed on Stop, after five seconds without an answer, and when the
  editor goes away.
- **Its own folders.** The game gets a temporary home, temporary folder and copy of its content,
  all deleted afterwards. Before any of its code loads, the worker checks which folders the system
  would really give it. If they are the player's own, it does not play. This has been checked on
  macOS. **Play is not available on Windows yet:** .NET there does not take these folders from the
  environment. The button is off and says why, and the worker refuses as well, as checked on a Windows machine.
- **A clean environment.** Keys and tokens in the editor's environment are not passed on.
- **What it costs to start.** The project's whole content is copied for each Play, 23 MB for the demo.
- **What still gets out.** A game that writes to a full path, or uses the network, does that for real.
- **Counting changes nothing.** The tracer may do two things: put a counting statement between the
  game's statements, and pass a finished value through a method that hands back the same value. It
  never replaces a delegate or an object. Every traced file is checked against the original, word by
  word, and Play refuses if anything but counters was added.

The worker is started and spoken to like `GameEngine.Editor.PlayWorker` in pull request 109: the same
arguments, load context and line protocol. The two should become one once that is merged.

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
- Not shown at all: logic in data files such as JSON levels, effects inside other projects or
  packages the game uses, and changes made by reflection or by loading saved data into an object.
- Conditions on an overview card show the last two, and always who touched whom, with an ellipsis
  for the rest. The step view has them all.
- "?" counts: calls behind a second `?.`, calls that return a reference or span, code in one helper
  that several keys share, and a method that is both a handler and called elsewhere.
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

## In the editor

The graph sits beside the code editor, in the Code view. The **Graph** button below hides it.

- **It follows the file being edited.** A scene's file shows that scene. Any other file shows the
  scene on screen if that uses it, or else the nearest one that does.
- **It follows the edit.** Unsaved typing counts, and so does an agent changing files on disk. What
  an edit changed is marked in the colour the code editor uses, named under the graph, and fades
  after six seconds. Moving code or changing a comment marks nothing. While the code has errors,
  the last version without any stays.
- **It goes both ways.** The caret selects the step for its line. Clicking a step goes to its line,
  in another file if need be. When the code has been edited since the graph was read, the line is
  looked for in the same method only. If it is gone or there are several, the panel says so and
  stays where it is.
- **It can be used without a mouse or without the drawing.** Arrow keys move from step to step, Space
  goes to the code, and Enter opens what a step leads to. **As a list** shows the page as text, which
  a screen reader can read.
- **It opens where it matters,** at a size that can be read. A scene that fits is shown whole. A
  larger one opens on what changed last, on the method the caret is in, or at its beginning, and a
  small map in the corner shows all of it, with a frame around the part on screen. Click or drag on
  the map to go there. **Whole scene** shows everything from further away. Drag the border to give
  either side more room.
- **With "Follow changes" on,** it also moves to what an agent just changed.
- **It keeps out of the way.** Reading, comparing and layout run in the background, 0.35 seconds
  after the last key press. Nothing runs while the graph cannot be seen, so the level view has the
  machine to itself. Typing into Emberbrook, the largest scene, while it was being read again and
  again, 99 of 100 key presses waited under 41 ms, against 29 ms with the graph hidden. The longest
  waited 83 ms, against 49 ms. That was on a machine busy with other builds, in four rounds each,
  taken in turns.
- **It never touches the text.** Going to a line marks it and does not select it, because the next key
  would replace a selection. A test types with real key presses while slow readings run, and checks the
  text after every key and in the saved file.
- **It keeps up on slow machines.** A reading that has started is finished, and what was typed
  meanwhile is read next. The graph is then at most one reading behind.

**Reading does not run the game's code.** Opening a project does evaluate its build files, as the
editor always has, and build files can run commands. Open only projects you trust.

In a window narrower than 1,000 pixels there is no room for both, and the button turns from code to
graph and back.

`CodeAndGraph` holds the code panel and the graph; `LiveLogicSource` opens the project once and then
swaps in the files that changed. The rest of the editor knows nothing of either. Two costs: the
project is opened a second time beside the scene compiler, which takes memory, and changes in other
projects that the game references show only after the project is opened again.

**Play, beside the code.** "Play and trace" runs the scene above the graph and counts its steps, in a
program of its own as described above. It ends on Stop, on leaving the Code tab, on closing the
editor, and when a frame never ends. An edit that comes in while the game runs waits until it stops,
because the counts belong to the code that is running; the panel says so. For the same reason a look
at another file does not turn the graph while a game runs.

**Later: show a slow-script report on the graph.** A [script report](19-script-reports.md) names what
made a frame slow as a `Method` and a `Line`. The graph knows the source of every step, so it can
mark the steps in that method with their share of the time and the suggested fix, and list the
culprits beside the graph. `ShowLine` already finds the step for a line. Reports can come from Play,
or from a file saved by a test or an agent. Not built.

The MCP server can also return `GraphPainter.ToBitmap` images and the step list, so an agent can
check that what it wrote reads the way it meant.

## Effort for a full version

The first version took one agent session of about an hour, and the rebuild after review about
another hour. On that basis:

| Piece | Size |
|---|---|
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
