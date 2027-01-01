# GameEngine: map for agents

This page is for changing the engine. To make a game with it, read the
[agent guide](docs/agent-guide.md) instead.

A 2D ECS game engine in C#, packed as NuGet packages plus a `dotnet new` template. None of them
is on nuget.org yet. About 40k lines of C# without the tests, across the engine, four runners, an
editor and the demos. Keep it small.

## Verify a change

```bash
dotnet build GameEngine.sln -c Release          # zero warnings is the standard
dotnet test                                     # Core, Demo, Editor and MCP suites
dotnet test GameEngine.Core.Tests               # the fastest loop while changing the engine
dotnet run --project GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia.Desktop
dotnet run --project GameEngine.Editor.Desktop
```

`GameEngine.Demo.Tests` drives every demo scene through a real `Engine` headlessly with a
fixed timestep — no window, no display. That harness is the reason a scene or level change
can be verified without launching anything, so add to it rather than around it.

`GameEngine.Editor.Mcp.Tests` packs the engine, makes a game from the template and works on it
through the real server, so it takes about a minute. `mcp.Dockerfile` runs it without a network.

On Linux the test host needs `libfontconfig1`, or `libSkiaSharp` fails to load and the
process dies instead of reporting failures.

`GameEngine.Graphics3D.Tests` compares real pictures and skips them without a GPU. On Linux
`scripts/with-software-gpu.sh dotnet test GameEngine.Graphics3D.Tests` draws them on the processor (needs `libc++1` and `libunwind-18`).
`GRAPHICS3D_TESTS=write` replaces the reference pictures; write them on Linux with that script, and look at them.

Android, iOS and browser heads need their workloads (`android`, `ios`, `wasm-tools`).
CI builds all of them; a local `dotnet build GameEngine.sln` will fail on any you lack.

## Layout

| Project | What it is |
|---|---|
| `GameEngine.Core` | The engine: ECS, systems, rendering, input, level and asset formats. Packed as a NuGet package. No UI framework may enter it. |
| `GameEngine.Graphics3D` | Small lit 3D worlds, opt-in and not published yet: models from shapes, one sun with shadows, drawn into pictures. Core knows nothing of it. See `docs/22-3d-package-and-mcp.md`. |
| `GameEngine.Analyzers` | Compiler warnings for mistakes in game code, packed into `GameEngine.Core`. Fixes are in `GameEngine.Analyzers.CodeFixes`. |
| `GameEngine.Demo` | Sample games, and the first consumer of everything Core exposes |
| `GameEngine.Runner.Avalonia` | `GameView` plus the Desktop / Android / iOS / Browser heads. Packed as a NuGet package. |
| `GameEngine.Audio.Sdl` | Desktop sound: decoding and mixing here, SDL2 for the device. Packed as a NuGet package. |
| `GameEngine.Audio.Apple` / `GameEngine.Audio.Android` | Native mobile audio through .NET platform bindings. |
| `GameEngine.Runner.Winforms` | A second host, which exists to keep Core honest about UI independence |
| `GameEngine.Editor` | Scene and level editor: live Roslyn compile into a collectible ALC, snapshot picking |
| `GameEngine.Editor.Operations` | Every editor operation without a UI, and the catalogue clients read. Add an operation here, not in a client. |
| `GameEngine.Editor.Mcp` | The program people install: that catalogue as an MCP server and as commands, packed as a .NET tool. See `docs/15-editor-mcp.md` for its trust model and setup. |
| `GameEngine.Editor.PlayWorker` | Runs one game scene in its own process, on the engine the game references |
| `GameEngine.Editor.Graph` | Reads a scene's C# into a graph of triggers, rules and stages, and highlights it as the scene runs. `docs/17-visual-logic.md` |
| `GameEngine.Editor.Graph.Worker` | Plays a scene for the graph in a process of its own, with its own home folder. `docs/17-visual-logic.md` |
| `GameEngine.WorldCheck` / `GameEngine.WorldCheck.Cli` | Finds where a game world differs from the real place it recreates, ranks and explains it. Independent of Core. See `docs/21-world-check.md`. |
| `templates/` | The `dotnet new gameengine-game` template pack. `templates/game/` is the project a user gets. |
| `site/` | The public web site, the README's text, and the product's name in `product.json`. |
| `packaging/` | The readme of the library packages. The tool's records are made at release, by `site/build.cs records`. |
| `docs/` | Guides, and the review, findings register (`GE-nn`) and action plan. |

## The public pages

`README.md`, `llms.txt`, `packaging/library/README.md` and the pages in `docs/` that say so in their
first line are generated. Change
`site/product.json`, `site/pages` or `site/parts`, then:

```bash
dotnet run site/build.cs -- write      # the files above
dotnet run site/build.cs -- check      # what CI checks: current files, links, no install command for a package that is not published
dotnet run site/build.cs -- build      # the web site, in artifacts/site
```

After changing the MCP server's tools, refresh the tool reference: build the server, then
`dotnet run site/build.cs -- tools dotnet <server dll> --projects <empty folder>`, then `write`.

## The formats

Both are strict: unknown keys, unknown types and wrong value kinds are rejected with a
message naming what was allowed. That is deliberate — silent drops are the one thing an
agent cannot recover from.

- **Levels** — `GameEngine.Core/levels/level.schema.json`, generated from
  `ComponentSchemas`. `LevelSchemaTests.PublishedSchemaMatchesTheComponentVocabulary`
  fails if the two drift, so regenerate the schema when you change the vocabulary.
- **Assets** — `GameEngine.Core/assets.schema.json`, parsed by `AssetManifest`. The old
  positional `assets.txt` is still read; nothing new should be written in it.

Adding a component means touching `ComponentSchemas`, the factory, the editor form in
`LevelComponentViewModel`, and the schema file — the tests will tell you which you missed.

## Conventions

- **No comments in code.** Names and structure carry the meaning; explanations belong in
  documents like this one. The exception is a short note about *why* something
  non-obvious is the way it is.
- **Time is in seconds** everywhere except animation frame delays, which are milliseconds
  because that is a file-format value.
- **Coordinates are virtual.** A scene declares `VirtualWidth`/`VirtualHeight`; the engine
  letterboxes and maps pointer input back through the same transform.
- **A clip is not a viewport.** A host passes its control's full logical bounds to
  `DrawEntitiesToCanvas(canvas, snapshot, viewport)`. Layout, the `MaxRenderWidth` surface and
  post-processing are sized from those bounds and the canvas transform; the canvas clip (a
  compositor's damage rectangle) only limits which pixels are written. Without bounds the scene
  fills the whole canvas.
- **Render statistics are opt-in.** `RenderOptions.DrawStats` reports CPU stage timings with a per-layer span borrowed for the callback.
- **Script statistics are opt-in too.** `Engine.StartScriptStats()` times game logic, counts scans,
  lookups and decodes, and reports the culprits; `ScriptLimits` holds a test to counts. Anything
  costly added to the engine should report itself through `ScriptStats.Current`. The report's shape
  is a contract: see `docs/19-script-reports.md`.
- **The engine ships compiler warnings, `GAME001` to `GAME007`.** The demos, their tests and the
  benchmarks import `GameEngine.Analyzers/FromSource.targets` and stay free of them. Fix what a
  warning says rather than suppressing it. See `docs/20-analyzer.md` before adding a rule.
- **Components are data; logic lives in systems.** Rendering stays inside `RenderSystem`.
- **`CTransform.Position` is the top-left of the bounding box, or the sprite centre when
  there is no box.** A sprite is drawn centred on that point; rotation and scale are applied
  about that centre and a negative scale mirrors on its axis. `CBoundingBox.Size` is
  collision geometry and is deliberately unaffected by `CTransform.Scale`. `SpriteGeometry`
  is the single definition, shared by drawing, culling and the editor's picking.
- **`GeKeys` is the key vocabulary** (`A`–`Z`, `Space`, arrows). Every runner builds its
  map from those names, so adding a value reaches all platforms; a swipe is classified as
  `W`/`A`/`S`/`D`. Several keys may share one action.
- **Entity mutation goes through the entity.** `Id` is immutable, `Tag` is a property and
  `Components` is read-only from outside, because every one of those changes has to reach
  `EntityManager` to invalidate its cached queries — replacing a component included, even
  though the component set is unchanged. A new entity is invisible to every query until the
  next `EntityManager.Update()`, and a removed one can never re-enter an index however long
  a caller holds its reference. `ActionMapper` bindings resolve their component per
  invocation, so they follow a replacement and go inert after a removal.
- **`Engine.Tick(deltaSeconds)` is the single frame primitive.** Both run loops are built
  on it, which is what makes the headless harness exercise the real path. It advances by
  exactly what it is given and rejects anything that is not a finite, non-negative number of
  seconds. The live loops reach it through a `FixedStepAccumulator`: `FixedTimeStep` sets the
  simulation rate, `MaxCatchUpSteps` bounds one frame's catch-up, and time beyond that budget
  is dropped rather than queued. `TargetFrameRate` paces presentation and nothing else.
- **Fast bodies are swept, not just tested where they land.** `PhysicsSystem` sweeps each
  pair along the paths they took this step and resolves at the moment they met, so a body
  cannot cross a thin solid wall inside one step and a deep overlap is not pushed out the far
  side. `CTransform.PreviousPosition` is where the entity started the step; `MovementSystem`
  records it for every transform, so a scene that repositions an entity directly does not
  leave a stale path behind.
- **A view owns the engine it constructs and borrows the one it is handed.** `GameView`
  stops and disposes an engine it built when it leaves the visual tree, and reattaching
  builds a fresh one; an engine passed in through the `Engine` property only has the view's
  paint callback put on at attach and the owner's put back at detach. `Engine.Systems` is
  published as a whole on a scene change, so look systems up with `TryGet` from UI code —
  the container is empty between disposal and the last queued event that still refers to it.
- **A scene failure faults the engine; it does not kill the loop.** An exception from a
  system, a scene's `Update`, or a scene's `Initialize` is recorded as an `EngineFault`
  naming the scene, the operation and the system, handed to `Engine.FaultAction`, and stops
  the simulation. The last snapshot stays paintable and loading another scene clears it.
- **Assets outlive the engines that draw from them.** An `Assets` owns every texture it
  decodes and every scaled animation it derives; a plain `Animation` borrows its texture and
  releases nothing. Nothing is freed when an entity, an animation or a scene goes away,
  because a render snapshot the host is still painting holds those bitmaps. Dispose an
  `Assets` you created only after the engines using it. The engine owns the ones a scene gets
  from `LoadAssets()`, and releases them once no snapshot can draw them, so a host calls
  `ReleaseRenderSnapshot()` after painting. Use `GetAnimation(name, scaleSize)` rather than
  `AsScaledAnimation` — the cached one does not decode a new bitmap per scene load.
- **Audio integration lives outside Core.** Core defines `IAudioBackend` and always builds
  an `AudioSystem` when audio is enabled; a host registers a backend through
  `AudioBackends.Factory` before the first engine. With none registered the service reports
  why it is silent through `UnavailableReason` instead of being absent, so a game runs
  everywhere and the gap is diagnosable. Adding a platform means writing a backend.
- **An editor operation is described where it is written.** `[Operation]` and `[Description]` are
  what an agent reads to choose and call it, and its annotations are what a client uses to allow
  or deny it, so keep them accurate. Operations have no approval steps; that is the client's job.
  Write project files only through `ChangeJournal`, which is what makes everything undoable, and
  take every path from a caller, or from a file in a project, through `ConfinedFolder`. Start
  programs through `ProcessRunner`, which ends them with the server and hides the environment.
- **The editor has one look.** Colours, sizes, control styles and icons live in `GameEngine.Editor/Theme`,
  and views use their keys instead of values of their own. A colour other than ink and quiet means
  something: blue is where you are, mint is running, amber was just changed, red failed. The name and
  mark of the product come from `Product.cs`. `EditorLookTests` draws every view at two sizes and
  measures contrast, target sizes and names for screen readers.
- **Write scenes with the short forms.** `CreateEntity(..).With(..)`, `Input.OnPressed`,
  `MapKeys` and `MapDirections`, `contact.TryMatch`, `LoadAssets()` and `ChangeScene(..)`.
  They throw on the mistakes the longer forms ignore. `Destroy()` is permanent and applies at
  the end of the frame. Undo outside subscriptions in `Unload()`. See `docs/16-scripting.md`.
- **A scene that throws does not throw out of `Tick`.** It faults the engine. Test through
  `SceneHarness`, which fails on a fault, or assert `Engine.Fault` yourself.
- **Zero warnings.** `TreatWarningsAsErrors` is on in Core and Demo.
- Reference finding IDs from `docs/02-findings.md` in commit messages: `fix(core): read
  velocity from level files (GE-67)`.
