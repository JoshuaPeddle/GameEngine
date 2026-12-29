# Script reports: why a frame was slow

2026-12-29. Findings `GE-220` to `GE-222`.

A script report says what game logic spent its time on, who asked for it, and what to change when
the counts prove it. It is written for people and for agents: plain data, JSON and a short text.
It only observes. The engine never skips, delays or reorders game code because of it.

## Get one

```csharp
engine.StartScriptStats();
// play
ScriptReport report = engine.StopScriptStats()!;
Console.WriteLine(report.ToText());
File.WriteAllText("report.json", report.ToJson());
```

`engine.ScriptStats` is null until then. While it runs, `engine.ScriptStats.CreateReport()` returns
the report so far and `Reset()` starts it again; both are safe from any thread.

| Option on `ScriptStatsOptions` | Default | Meaning |
|---|---|---|
| `BudgetSeconds` | half of `Engine.FixedTimeStep`, 4.17 ms | Game logic above this makes a frame slow. The other half is for drawing. |
| `WorstFrames` | 5 | How many of the slowest frames to keep in full |
| `OnSlowFrame` | none | Called with a `ScriptFrame` as a slow frame ends, at most once per simulated second |

This is the text for a scene with a misspelled tag and a loop inside a loop:

```
BadScene: 240 frames of game logic, 29 over the 4.17 ms budget. Average 2.28 ms, worst 7.10 ms.
1. 65%: UpdateEnemies (line 129, in BadScene.Update) searched every entity for a tag 400 times a frame, looking at 800,000 entities: 3.97 ms a frame. The last was 'plyaer'.
   Fix: Most of these searches found nothing, and a search that finds nothing is never cached. Nothing is tagged 'plyaer'. Keep the Entity that CreateEntity returned, or mark the entities with a component and use GetEntitiesWithComponents<T>(), which is cached even while it is empty.
2. 35%: BadScene.Update spent 2.14 ms a frame in its own code. In it, ShowScore (line 135, in BadScene.Update) walked every entity 100 times a frame, visiting 200,000 entities. Those loops, with what they did for each entity, took 2.17 ms.
   Fix: Walk the entities once, outside the loop, or ask only for the ones you need with GetEntitiesWithComponents<T1, T2>() or GetEntitiesWithTag(tag), which are cached.
Worst frame: number 1, 0.01 s in, 7.10 ms.
Most in one frame: 500 entity scans, 8,792 bytes allocated.
```

## Hold a game to it in a test

Counts repeat exactly from run to run, on any machine, so a test can assert them. Times do not, so
`ScriptLimits` has none.

```csharp
var harness = SceneHarness.Load(new MainScene());
harness.Run(5);

var report = harness.Watch(120);

new ScriptLimits { EntityScans = 0, QueryRebuilds = 0, AssetDecodes = 0, FileReads = 0 }.Check(report);
```

`SceneHarness.Watch` is in the template. Run a few frames first: a scene's first lookup of a tag or
component searches once and is then cached. A broken limit names the code:

```
SceneVoidSiege asked for too much in one frame.
- entity scans: 1, limit 0. Most from: 1 for 'siegeEnemy' in Update, line 225, in SceneVoidSiege.Update.
```

## How far it can name the culprit

| | Time | Counts |
|---|---|---|
| Each system, `Scene.Update`, each bound action, pointer events, `Post`ed work | always | always |
| The method and line that searched by tag, walked `GetEntities()` or rebuilt a component query | searches and rebuilds | always |
| An image decode or file read | always, with the asset or path | the scope, not the method |
| Any other method | only if it says `using var _ = Measure();` | only then |

- **There is no profiler here.** .NET gives a program no cheap way to time methods it did not mark,
  so a slow method that asks nothing of the engine shows up as time in its scope, and the message
  says to add `Measure()`. Doing that to each method `Update` calls finds it in one more run.
  `Measure()` only tests for null while stats are off, so it can stay.
- **The method is the direct caller.** The compiler passes its name and line to the query. A helper
  that wraps the query is named instead of the method that called the helper, and code in a lambda
  is named after the method it was written in, with the lambda's line.
- **A walk's time includes its body**, which is the game's own code. It is given as evidence, not
  subtracted.
- **Walks are counted for `GetEntities()` only.** Loops over the lists other queries return are the
  game's own; a loop inside a loop over one shows up as component lookups.
- **`fix` is absent when nothing counted proves the cause.**
- Compilation by .NET is left out of a frame's time, and garbage collection is reported as its own
  culprit with the scope that allocated the most.
- Loading a scene is not a frame. Neither are the render snapshot and drawing, which
  `RenderOptions.DrawStats` covers.
- A frame is one `Engine.Tick`. The live loop runs two per picture at 60 Hz.
- An image decoded with SkiaSharp directly, or a file opened with `System.IO`, is not counted.

## The JSON

`ScriptReport.ToJson()` uses generated serialisation, so it works trimmed and under NativeAOT with
reflection off. A host that writes a report inside something larger can use
`ScriptReportJson.Default.ScriptReport`. `ScriptReport.FromJson` reads one back.

Names are camelCase, enums are their C# names, and all times are in seconds. **A null field and a
count of zero are left out.** `version` is 1. New fields may be added without changing it; it
changes if one is removed or given another meaning.

**Report**

| Field | Meaning |
|---|---|
| `version`, `scene` | The scene is the one last running |
| `debugBuild` | The game was compiled without optimisation, so times are far above a release's |
| `frames`, `slowFrames`, `budgetSeconds` | How many frames were measured and how many went over |
| `averageSeconds`, `worstSeconds` | Game logic per frame |
| `peakCounts` | [Counts](#counts): the most of each in any one frame |
| `culprits` | What the slow frames spent their time on, largest first, at most five, each at least a tenth of the time. Empty when no frame was slow. |
| `worstFrames` | The slowest frames over the budget, slowest first |
| `scopes` | Every system, scene and action, and each measured method above 1% of the time |
| `operations` | Every costly operation and who asked for it, slow frame or not |

**Culprit**

| Field | Meaning |
|---|---|
| `kind` | `Operation`, `GameCode`, `EngineSystem` or `GarbageCollection` |
| `scope` | Where it ran, such as `BattleScene.Update > UpdateEnemies` |
| `method`, `line` | The direct caller, when known |
| `operation` | `TagSearch`, `EntityWalk`, `QueryRebuild`, `AssetDecode` or `FileRead` |
| `seconds`, `share` | Time in an average slow frame, and the part of the slow frames it took, 0 to 1 |
| `message`, `fix` | Sentences to act on. `fix` is absent when the cause is not proven. |

**Scope**: `name`, `kind` (`Scene`, `System`, `Input`, `PostedWork`, `Measured`, `EngineSystem`,
`EngineWork`), `seconds`, `selfSeconds` (without scopes inside it), `worstSeconds`, and `counts` for
what it asked for itself. In a report the seconds are averages and the counts are the most in any
one frame. In a frame they are that frame's.

**Operation**: `operation`, `scope`, `method`, `line`, `detail` (the last tag, component, asset or
file), `count`, `mostInOneFrame`, `entitiesVisited`, `misses` (searches that found nothing) and
`seconds`, each a total over all frames unless named otherwise.

**Frame**: `number`, `simulatedSeconds`, `seconds`, `garbageCollectionSeconds`,
`compilationSeconds`, `counts`, `culprits`, `scopes`.

### Counts

What game code asked for. Lookups and allocations by the engine's own systems are left out.

| Field | Counts |
|---|---|
| `entityScans` | Tag searches the cache could not answer, plus walks over `GetEntities()` |
| `entitiesVisited` | Entities those scans and rebuilds looked at |
| `queryRebuilds` | Component queries whose cached list was out of date |
| `componentLookups` | `GetComponent`, `TryGetComponent` and `HasComponent` |
| `entitiesCreated`, `componentChanges` | `CreateEntity`, and components added, replaced or removed on a live entity |
| `assetDecodes`, `fileReads` | Images decoded or resized, and files opened through the asset source |
| `collisionPairs`, `contacts` | Pairs the physics system tested, and contacts it found |
| `allocatedBytes` | Nearly repeatable: .NET may allocate less once it has optimised a method |

## What it costs

Apple M4, .NET 10, 120 Hz step, other work running on the machine at a low level.

**Off**, against the commit before it, `--scripting`, median of five alternated runs with the
lowest and highest in brackets:

| Workload | Before | After |
|---|---:|---:|
| 3,000 component lookups | 4.72 us (4.57 to 4.84) | 4.82 us (4.80 to 4.89) |
| Cached query, two components | 5.0 ns (4.8 to 5.0) | 5.0 ns (5.0 to 5.1) |
| Cached query, tag | 5.2 ns | 5.2 ns |
| Engine.Tick, 1,000 bodies | 88.9 us (87.9 to 89.4) | 88.2 us (87.2 to 89.3) |
| Engine.Tick, 1,000 bodies, 8 spawn per frame | 115.1 us (113.9 to 115.4) | 115.2 us (113.4 to 117.4) |
| Pong frame | 815 ns (812 to 823) | 809 ns (802 to 812) |
| Side scroller frame | 14.3 us (14.3 to 14.7) | 14.2 us (14.1 to 14.5) |
| Emberbrook frame | 100.7 us (99.8 to 104.5) | 101.1 us (98.6 to 103.9) |
| Void Siege combat frame | 22.3 us (21.8 to 22.8) | 22.8 us (22.7 to 25.4) |

Every row is within the spread between runs. A lookup gains one test of a static flag, about
0.03 ns.

**On**, `--script-stats`, the same scene with and without stats taking turns in one process, middle
of three runs:

| Workload | Off | On | Added, as part of an 8.33 ms step |
|---|---:|---:|---:|
| Pong frame | 789 ns | 1,461 ns | 0.008% |
| Side scroller frame | 14.5 us | 14.9 us | 0.004% |
| Void Siege frame | 15.6 us | 17.6 us | 0.025% |
| Emberbrook frame | 100.2 us | 101.5 us | 0.015% |
| 100,000 component lookups | 316 us | 354 us | 0.45% |

Once a scene has settled, measuring a frame allocates nothing except the enumerator for a walk.

## What it found here

`--script-stats --describe` plays every demo. Nineteen of twenty stay within the budget and are reported in
two lines. The report found:

- `SceneBasic` runs over it because its 3,001 boxes pile up: 142,763 pairs and 9,600 contacts a
  frame. It is a stress scene and was left alone.
- `SceneVoidSiege` searches every entity for `siegeEnemy` each frame while there are none, about
  2 us a frame. Too small to change.

`ScriptCostTests` holds every demo to no decodes, no file reads and at most one scan a frame.

## Compatibility

- The queries on `EntityManager` gained two optional parameters the compiler fills in. The old
  signatures remain, hidden from completion, so compiled games and method references still work.
- `Scene` gained the protected method `Measure`. A scene that declares a method with that name and
  one optional string gets warning CS0108: rename it, or mark it `new`.
- While stats are on, `GetEntities()` returns a read-only view of the list, not the list itself.
