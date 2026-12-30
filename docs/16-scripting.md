# Scripting: the language and classes games are written in

2026-12-29, against `d21f0e3`. Findings `GE-200` to `GE-212`.

There is no separate script language. A game is C#: classes deriving from `Scene`, which a
host compiles normally and the editor compiles with Roslyn
(`GameEngine.Editor/Magic/SceneProjectCompiler.cs`). This review treats that C# as the script
language and asks three things: what authors keep repeating, what they get wrong, and what it
costs per frame.

## Summary

- **Keep C#.** Nothing found here would be fixed by another language. The friction is missing
  helpers and quiet failures, and both are fixable in the classes.
- **The engine got faster with no game changes.** A 1,000 body frame costs about a quarter of
  what it did, and spawning no longer allocates by the size of the world.
- **Restarting a scene no longer decodes every texture again**, once a scene uses
  `LoadAssets()`: about 45 ms before, about 0.1 ms or less after.
- **Scenes got shorter.** The two converted demos lost 28% and 11% of their lines and behave
  identically.
- **Two editor defects block live editing** and are left for the editor's owner: see
  [proposals 1 and 2](#proposals).

## What authors repeat

Counted over the 25 demo scene files and the template's scene (5,213 lines) by
`python3 tools/count-scripting-friction.py <checkout>`, before any change:

| Pattern | Count | Files | Now |
|---|---:|---:|---|
| `AddComponent` statements | 241 | 19 | `CreateEntity(..).With(..).With(..)` |
| `GetComponent` calls | 190 | 19 | unchanged, but half the cost |
| `AddAction` calls | 82 | 16 | `MapKeys("Jump", GeKeys.W, GeKeys.Space)` |
| `MapActionToComponent` calls | 53 | 15 | `OnPressed`, `MapDirections` |
| Directions mapped one at a time | 36 | 10 | `MapDirections(player)` |
| `contact.A.Tag` / `contact.B.Tag` comparisons | 47 | 6 | `TryMatch`, `TryGetOther` |
| Fields that only cache an `Initialize` argument | 20 | 9 | `Entities`, `Input`, `Audio`, `ChangeScene` |
| "has not been initialized" guards | 10 | 9 | `LoadAssets()` |
| Places that decode the whole manifest | 16 | 15 | `LoadAssets()` |
| Private sprite or label builders | 11 | 6 | shorter with `With` and `CText.Color` |
| Private "centre of this entity" helpers | 4 | 4 | `entity.Center` |
| Radians to degrees by hand | 11 | 6 | `vector.AngleDegrees` |
| Countdowns and elapsed-time counters | 40 | 7 | unchanged, see [decided against](#decided-against) |

One demo created an entity with nothing on it but `CInput`, only because a key press could not
be bound without one.

## What authors get wrong

These fail quietly, which is the expensive kind of mistake for an agent: the code compiles,
runs and does something else.

| Trap | What happens | Status |
|---|---|---|
| A scene throws in a test | The engine records the fault and stops, and `Tick` returns normally. The test harness in the template and in `GameEngine.Demo.Tests` never looked, so a game frozen on its first frame passed. | **Fixed**, GE-203 |
| `oneShot: true` | The callback runs twice per press, with `true` then `false`. 21 of 29 uses only wanted the press and had to ignore the second call. | `OnPressed`, GE-204 |
| `AddAction` on a key already in use | Ignored without a word; the key keeps its first action. | `MapKeys` throws, GE-204. Proposal 5 for `AddAction` |
| `OnPressed` or a binding with a misspelled action | Never runs. | `OnPressed` throws with a suggestion |
| A contact handled after its entity was removed | `Active = false` applies at the end of the frame, so one pickup can be collected twice. | `TryMatch` and `TryGetOther` skip it, GE-205 |
| `Active = false` read as "switch off" | It is permanent. Setting it back to true does nothing once the frame ends. | `Destroy()` says so, GE-205 |
| Looking up an entity in the frame that created it | `GetEntityWithTag` returns null, which is indistinguishable from a typo. | `RequireEntityWithTag` tells them apart, GE-206 |
| `Position` treated as the centre | It is the top left for an entity with a box. | `entity.Center`, GE-205 |
| A misspelled asset, or a missing component | The error named what was wrong but not what was there. | Suggests or lists, GE-206 |
| `new CMovement(450)` read as a speed | `Speed` is an acceleration; `MaxSpeed` is the speed. Seven uses pass 0 only to have the entity move at all. | Proposal 4 |
| Subscribing to something that outlives the scene | Nothing told a scene it was being left. | `Unload()`, GE-208 |

## What a frame costs

`dotnet run -c Release --project GameEngine.Benchmarks -- --scripting`, Apple M4, .NET 10,
120 Hz step. Each figure is the median of three separate runs of each build, alternated, with
the lowest and highest run in brackets. Other work was running on the machine at a low level.

| Workload | Before | After | Change | Bytes before | Bytes after |
|---|---:|---:|---:|---:|---:|
| Get 3 components on 1000 entities | 18.6 us (18.1 us to 18.7 us) | 9.0 us (9.0 us to 9.3 us) | -52% | 0 | 0 |
| Miss 1 component on 1000 entities | 10.6 us (10.6 us to 10.6 us) | 5.7 us (5.7 us to 5.8 us) | -46% | 0 | 0 |
| Cached query, two components | 11.2 ns (11.1 ns to 11.2 ns) | 9.7 ns (9.7 ns to 9.7 ns) | -13% | 0 | 0 |
| Find one entity by tag, 1000 before it | 1.5 us (1.5 us to 1.5 us) | 10.1 ns (10.1 ns to 10.1 ns) | -99% | 0 | 0 |
| 6 queries after an unrelated component is added | 97.8 us (97.3 us to 97.9 us) | 85.7 ns (82.6 ns to 85.9 ns) | -99.9% | 80,858 | 24 |
| Spawn and despawn 1000 entities | 476.6 us (473.0 us to 492.0 us) | 338.3 us (338.3 us to 341.2 us) | -29% | 916,144 | 716,240 |
| Spawn 1 and despawn 1 beside 1000, then 6 queries | 107.6 us (105.5 us to 108.0 us) | 43.9 us (43.8 us to 46.0 us) | -59% | 81,714 | 64,634 |
| MovementSystem, 1000 bodies | 13.8 us (11.9 us to 13.9 us) | 8.8 us (8.7 us to 10.0 us) | -36% | 0 | 0 |
| PhysicsSystem, 1000 bodies | 646.4 us (636.6 us to 676.2 us) | 174.2 us (167.4 us to 175.2 us) | -73% | 0 | 0 |
| PhysicsSystem, 1000 scattered bodies | 169.4 us (167.5 us to 170.0 us) | 85.6 us (85.3 us to 95.1 us) | -49% | 0 | 0 |
| InputManager.DoActions, 8 bindings | 827.6 ns (825.9 ns to 829.5 ns) | 835.5 ns (817.5 ns to 853.3 ns) | +1% | 0 | 0 |
| Engine.Tick, 1000 bodies, nothing spawns | 698.7 us (683.8 us to 700.6 us) | 170.2 us (170.1 us to 174.1 us) | -76% | 0 | 0 |
| Engine.Tick, 1000 bodies, 1 spawns per frame | 786.2 us (782.6 us to 799.8 us) | 219.7 us (212.2 us to 220.2 us) | -72% | 65,306 | 368 |
| Engine.Tick, 1000 bodies, 8 spawn per frame | 819.7 us (806.3 us to 843.5 us) | 223.8 us (215.3 us to 229.3 us) | -73% | 72,810 | 2,944 |
| Pong frame | 2.0 us (2.0 us to 2.0 us) | 1.6 us (1.6 us to 1.6 us) | -22% | 0 | 0 |
| Snake frame | 17.2 us (17.1 us to 17.2 us) | 14.1 us (14.0 us to 14.2 us) | -18% | 326 | 266 |
| Side scroller frame (scene also converted) | 36.7 us (36.6 us to 37.8 us) | 28.4 us (27.5 us to 28.7 us) | -23% | 40 | 0 |
| Emberbrook frame | 329.7 us (328.9 us to 330.6 us) | 209.8 us (209.6 us to 213.2 us) | -36% | 23,070 | 23,193 |
| Void Siege combat frame | 54.1 us (54.1 us to 55.4 us) | 42.6 us (42.4 us to 43.3 us) | -21% | 1,775 | 720 |
| Restart Void Salvage | 44.92 ms (44.84 ms to 45.05 ms) | 28.1 us (27.5 us to 29.2 us) | -99.9% | 1,678,181 | 74,807 |
| Restart Void Siege | 44.40 ms (44.13 ms to 44.48 ms) | 109.6 us (108.7 us to 110.9 us) | -99.9% | 1,825,935 | 168,357 |

The two restarts use `LoadAssets()` in the "after" build; an unconverted scene still decodes its
manifest. The other demo frames run unchanged game code on the new engine.

The builds were compared again after review fixes, against `master` in the same sitting. The
machine was then running about twice as fast, so the times were about half those above, and the
ratios held: a 1,000 body frame took 89 us against 373 us, a Void Siege frame 22 us against 29 us,
and restarting Void Salvage 0.015 ms against 22.8 ms. Listing a tag nobody has costs 5 ns, as before.

What changed, in order of effect:

1. **Broad phase keys (GE-202).** The collision grid packed a cell's coordinates into a
   `long`, whose hash is its two halves combined, so every cell on a diagonal collided in the
   dictionary. Multiplying by an odd constant spreads them. Worlds laid out on a grid gain most.
2. **Component storage (GE-200).** An entity holds a few components, so scanning a small array
   beats hashing a type, and costs 200 bytes less per entity.
3. **Query invalidation (GE-201).** Any spawn, removal or component change used to discard every
   cached query. Each query now depends only on the types it names, or on its tag, and the engine
   keeps an entry only for tags a live entity has. Movement,
   physics and animation refill lists of their own instead of allocating.

A list returned to game code is still never modified afterwards, so removing components while
walking a query stays safe. The price is that a scene that itself queries a component of
something spawning every frame still allocates a new list each time.

### Editor reload

`dotnet run -c Release --project tools/SceneReloadBenchmark -- <project.csproj> <SceneName>`
on the demo project (25 scene files):

| Stage | First, ms | Later reloads, median ms |
|---|---:|---:|
| Open the project | 2,846 | 1,357 |
| Discover scenes | 100 | 76 |
| Compile and load | 1,076 | 791 |
| **Full reload, what the editor does today** | **about 4,020** | **about 2,220** |
| Incremental edit, if proposal 1 lands | 787 | 440 |

Middle of three runs, each reopening the project five times in one process. The incremental row
runs the same Roslyn calls with an encoding supplied, without the assembly load, because the
editor's own path fails before it can be timed. The benchmark references `GameEngine.UI.Avalonia`
itself to get past proposal 2. Nothing in this change affects these times.

## Before and after

`SceneSideScroll2` went from 292 lines to 210 and `SceneVoidSalvage` from 305 to 270. Contacts
in the first:

```csharp
if ((collision.A.Tag == "player" && collision.B.Tag == "coin") ||
    (collision.B.Tag == "player" && collision.A.Tag == "coin"))
{
    var coin = collision.A.Tag == "coin" ? collision.A : collision.B;
    if (coin.Active) { /* collect it */ }
}
```

```csharp
if (contact.TryMatch("player", "coin", out _, out var coin)) { /* collect it */ }
```

**Same behaviour.** Ten demo scenes were played for 6,000 frames each with three seeds of
scripted keys and pointer input, four of them again with frequent restarts, on the old and new
builds, hashing every entity's transform, sprite, text, box and camera and every contact each
frame. Every frame matches except the one in which a scene asks to restart, where the old world
now stays on screen instead of an empty one. `SimulationFuzzTests` keeps checking queries and
contacts against models that cache nothing and test every pair.

## Compatibility

No signature changed. An existing scene compiles untouched unless one of its names meets one of
the new ones, below.

Names to check:

- `Scene` gained the protected members `Entities`, `Input`, `Audio`, `LoadAssets` and
  `ChangeScene`, and the virtual method `Unload`. A scene that already declares one of those
  names gets warning CS0108 or CS0114, which is an error in a project that treats warnings as
  errors. Rename the member, or mark it `new`.
- **A game's own type or namespace called `Input`, `Audio` or `Entities` is hidden inside a
  scene.** There, `Input.Poll()` or `Audio.Mixer` now means the property of `Scene`, so it stops
  compiling, or in the worst case calls a member of the same name on the engine's object. Write
  the full name, such as `MyGame.Input.Poll()` or `global::Audio.Mixer`, or add
  `using GameInput = MyGame.Input;`. Code outside scenes is not affected.

Behaviour that changed:

- **The callback given to `Initialize`, and `Engine.ResetScene`, no longer empty the world on the
  spot.** The scene finishes its frame with its entities in place, then `Unload` runs, then the
  world is replaced. Before, the rest of that frame ran on an empty world, which was also
  painted. Code after a reset in the same `Update` can now find entities it used to miss.
- **Two calls to a query may return the same list.** A list used to be replaced after any change
  in the world; it is now kept until something it depends on changes. Its contents are as
  correct as before and it is still never modified, but do not compare lists to detect change.
  `GetEntitiesWithTag` returns one shared empty list whenever nothing matches.
- **A disposed engine has no snapshot to paint.** `GetRenderSnapshot` returns an empty one.

Using the new members:

- The engine owns what `LoadAssets()` returns. Scenes the game moves between share it. When a
  host calls `Engine.ChangeScene` or disposes the engine, it is released as soon as no snapshot
  can draw it. Do not dispose it, and call `LoadAssets()` in every `Initialize`: a result kept
  in a field by a scene that is started again throws `ObjectDisposedException`. An `Animation`
  kept that way does not throw, and stops being drawn.
- A host that paints should call `Engine.ReleaseRenderSnapshot()` after each paint. `GameView`
  does. Without it nothing breaks, but the textures of a disposed engine wait for the garbage
  collector.
- `ChangeScene` does nothing when called by a scene that is being unloaded or has already been
  replaced. **The reset callback given to `Initialize` has no such guard**, as before: called late,
  by a timer for example, it still replaces whatever scene is running. Prefer `ChangeScene`.
- If `Unload` throws, the fault goes to `Engine.FaultAction` and the next scene starts anyway.
  `Engine.Fault` is clear again by then, so tests should use `SceneHarness`, which fails.
- A missing asset throws `AssetNotFoundException`, which is a `KeyNotFoundException` as before.
- The updated test harness fails tests that were passing over a faulted scene. That is the point.

The template uses the new members, so a template release needs the `GameEngine.Core` release
made with it.

## Proposals

Ranked by value for effort. 7 is done, and so are the compiler part of 1 and all of 2, which came with the editor work in
[`15-editor-mcp.md`](15-editor-mcp.md); reloading still reopens the project.

| # | Proposal | Effort | Compatibility |
|---|---|---|---|
| 1 | **Make live edits compile (GE-210).** `SceneProjectCompiler.UpdateSceneAsync` creates its source text without an encoding, so every call fails with CS8055. Nothing calls it, and the editor reopens the whole project instead. Pass `Encoding.UTF8` and use it for reload. | Small | None |
| 2 | **Load projects that reference other projects (GE-211).** The compiler looks for dependencies only beside package references, so the demo project, which references `GameEngine.UI.Avalonia`, compiles and then fails to load. Probe the output folders of project references too. | Small | None |
| 3 | **Shorter scene signatures.** `Initialize()` and `Update(double deltaSeconds)`, with the old overloads forwarding to them. The arguments are all properties now. | Medium | Source compatible if the old overloads stay; two ways to write a scene until they go |
| 4 | **Rename `CMovement.Speed` to `Acceleration`.** Keep `Speed` as an obsolete alias, and accept both in level files for a release. | Medium | Breaks when the alias goes; touches the level schema and saved levels |
| 5 | **Make `AddAction` throw on a key that has another action**, as `MapKeys` does. | Small | Breaks a game that relies on the second call being ignored |
| 6 | **Dispatch input in the order it was bound (GE-212).** Two actions pressed in one frame run in the order of a hash table today. | Small | Can change what happens when two keys land in one frame |
| 7 | **A Roslyn analyzer in the Core package** for the traps above: a misspelled tag or asset, `if (active)` under `oneShot`, `Active = true`. Done: see [20-analyzer.md](20-analyzer.md). | Medium | None |
| 8 | **Convert the remaining demos**, so an agent copying from them copies the short form. | Medium | None |

## Decided against

- **A dedicated language, or C# script files.** Agents and people already know C#, its
  compiler errors are precise, and an incremental edit compiles in under half a second.
  iOS does not allow generated code to run, so a second language would need an interpreter
  there, as well as a debugger, documentation and schema of its own.
- **Timer and cooldown types.** 40 uses, nearly all one readable line such as
  `cooldown = Math.Max(0, cooldown - deltaSeconds)`. A type would save nothing and add
  something to forget to tick.
- **A state machine.** Four games keep a phase in an enum and switch on it. That is already
  the clearest form.
- **Tweens, coroutines and an event bus.** Three easing lines and no demand for the others.
- **Entity pooling.** A spawn and despawn costs about a third of a microsecond. Particles and
  sprite batches cover the cases that need more.
- **Queries over three components.** The demos make five component queries in total.
