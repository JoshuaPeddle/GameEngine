# Script reports: why a frame was slow

2026-12-29. Findings `GE-220` to `GE-222`.

A script report says what game logic spent its time on, who asked for it, and, in the few cases the
counts prove, what to change. It is written for people and for agents: plain data, JSON and a short text.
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

This is the text for a scene that searches everything inside a loop and compares every pair:

```
BadScene: 240 frames of game logic, 240 over the 4.17 ms budget. Average 5.94 ms, worst 12.72 ms.
1. 51%: BadScene.Update > CountPairs spent 3.03 ms a frame in its own code. It looked up a component 1,200,000 times a frame.
   Fix: Read components from the tuples GetEntitiesWithComponents<T1, T2>() returns, or look each one up once and keep it in a local while a loop uses it.
2. 49%: BadScene.Update spent 2.90 ms a frame in its own code. Of that, 2.90 ms was in a loop over GetEntities() in UpdateEnemies (line 136, in BadScene.Update), counting what the loop does for each entity. It walked every entity 400 times a frame, visiting 800,000 entities. If the loop needs only some of them, GetEntitiesWithTag(tag) and GetEntitiesWithComponents<T1, T2>() return just those from a cache.
Worst frame: number 1, 0.01 s in, 12.72 ms.
Most in one frame: 401 entity scans, 1,200,000 component lookups, 48 KB allocated.
```

## Hold a game to it in a test

Counts repeat exactly from run to run, on any machine, so a test can assert them. Times do not, so
`ScriptLimits` has none.

```csharp
var harness = SceneHarness.Load(new MainScene());
harness.Run(5);

var report = harness.Watch(120);

new ScriptLimits { AssetDecodes = 0, FileReads = 0 }.Check(report);
```

`SceneHarness.Watch` is in the template, and this is the limit its test sets. **Zero is right for
loading and wrong for the rest.** A game that creates or removes one tagged entity in a frame causes
one scan and one rebuild the next time it asks for that tag or component, and nothing is wrong with
it. For the other counts, set a limit a little above what the game does today, so that a test fails
when a change multiplies it. A broken limit names the code:

```
BadScene asked for too much in one frame.
- entity scans: 401, limit 0. Most from: 400 in UpdateEnemies, line 136, in BadScene.Update; 1 for 'enemy' in CountPairs, line 143, in BadScene.Update > CountPairs.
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
  says to add `Measure()`. Doing that to each method `Update` calls finds it in one more run. Leave
  it out of methods that run once per entity.
  `Measure()` only tests for null while stats are off, so it can stay.
- **The method is the direct caller.** The compiler passes its name and line to the query. A helper
  that wraps the query is named instead of the method that called the helper, and code in a lambda
  is named after the method it was written in, with the lambda's line.
- **A walk's time includes its body**, which is the game's own code. The report says where the loop
  is, how often it ran and how long it took with its body, and offers no fix, because only the game
  knows whether it needs every entity. `operation` is `EntityWalk` only when there were several
  walks and each visit took under 60 ns, so the number of visits is what cost the time.
- **Walks are counted for `GetEntities()` only.** Loops over the lists other queries return are the
  game's own; a loop inside a loop over one shows up as component lookups.
- **`fix` appears in seven cases, and is absent in every other:** the same tag searched for again in
  one frame, or the same component query rebuilt in one, because the answer was thrown away
  between; the same image decoded or the same file read again; so many component lookups that even
  the least they can cost is a fifth of the time; a time that is largely the cost of measuring; and
  one collision box at least twice the size of
  any other that spreads the grid.
- **Measuring has a cost, and nearly all of it is left out.** Each `Measure()` costs about 0.1 us
  while stats are on. The time it takes is taken off what is reported, except for reading the clock.
  In a method that runs thousands of times a frame that remainder shows. The report gives the number
  of `calls` and says when a tenth or more of a time is the cost of measuring it. From a quarter up,
  its `fix` is to take `Measure()` out.
- Compilation by .NET is left out of a frame's time, and garbage collection is reported as its own
  culprit with the scope that allocated the most.
- Loading a scene is not a frame. Neither are the render snapshot and drawing, which
  `RenderOptions.DrawStats` covers.
- A frame is one `Engine.Tick`. The live loop runs two per picture at 60 Hz.
- An image decoded with SkiaSharp directly, or a file opened with `System.IO`, is not counted.

## The JSON

`ScriptReport.ToJson()` uses generated serialisation, so it works trimmed and under NativeAOT with
reflection off. A host that writes a report inside something larger can use
`ScriptReportJson.Default.ScriptReport`. `ScriptReport.FromJson` reads one back, and refuses one of
another version.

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
`EngineWork`), `calls`, `seconds`, `selfSeconds` (without scopes inside it), `worstSeconds`, and `counts` for
what it asked for itself. In a report the seconds are averages, and the calls and counts are the
most in any one frame. In a frame they are that frame's.

**Operation**: `operation`, `scope`, `method`, `line`, `detail` (the last tag, component, asset or
file), `count`, `mostInOneFrame`, `entitiesVisited`, `misses` (times a tag was asked for
that no entity had, which costs nothing but is often a misspelling) and
`seconds`, each a total over all frames unless named otherwise.

**Frame**: `number`, `simulatedSeconds`, `seconds`, `garbageCollectionSeconds`,
`compilationSeconds`, `counts`, `culprits`, `scopes`.

### Counts

What game code asked for. Lookups and allocations by the engine's own systems are left out.

| Field | Counts |
|---|---|
| `entityScans` | The first search for a tag after its entities change, plus walks over `GetEntities()` |
| `entitiesVisited` | Entities those scans and rebuilds looked at |
| `queryRebuilds` | Component queries whose cached list was out of date |
| `componentLookups` | `GetComponent`, `TryGetComponent` and `HasComponent` |
| `entitiesCreated`, `componentChanges` | `CreateEntity`, and components added, replaced or removed on a live entity |
| `assetDecodes`, `fileReads` | Images decoded or resized, and files opened through the asset source |
| `collisionPairs`, `contacts` | Pairs the physics system tested, and contacts it found |
| `allocatedBytes` | Nearly repeatable: .NET may allocate less once it has optimised a method |

## What it costs

Apple M4, .NET 10, 120 Hz step, other work running on the machine at a low level.

**Off**, against `master` without it, `--scripting`, median of five alternated runs with the
lowest and highest in brackets:

| Workload | Before | After |
|---|---:|---:|
| 3,000 component lookups | 4.84 us (4.56 to 5.05) | 4.96 us (4.73 to 5.08) |
| Cached query, two components | 5.0 ns (4.8 to 5.4) | 5.0 ns (4.9 to 5.2) |
| Cached query, tag | 5.0 ns | 5.0 ns |
| List a tag nobody has | 5.2 ns | 5.5 ns |
| Engine.Tick, 1,000 bodies | 89.1 us (88.0 to 91.4) | 90.8 us (86.9 to 91.7) |
| Engine.Tick, 1,000 bodies, 8 spawn per frame | 115.2 us (113.5 to 122.8) | 115.7 us (114.7 to 117.3) |
| Pong frame | 825 ns (813 to 1,905) | 819 ns (809 to 827) |
| Side scroller frame | 14.7 us (14.3 to 30.8) | 14.6 us (14.3 to 14.8) |
| Emberbrook frame | 103.6 us (100.4 to 177.4) | 102.6 us (101.3 to 110.7) |
| Void Siege combat frame | 22.5 us (21.8 to 37.0) | 22.8 us (22.3 to 23.2) |

No frame changed by more than the spread between runs. Each lookup gains a test of one static
flag, about 0.05 ns, which shows only in a loop of nothing but lookups.

**On**, `--script-stats`, the same scene with and without stats taking turns in one process, middle
of three runs:

| Workload | Off | On | Added, as part of an 8.33 ms step |
|---|---:|---:|---:|
| Pong frame | 885 ns | 1,731 ns | 0.010% |
| Side scroller frame | 14.0 us | 15.0 us | 0.012% |
| Void Siege frame | 15.5 us | 17.7 us | 0.027% |
| Emberbrook frame | 99.9 us | 101.2 us | 0.016% |
| 1,000 bodies, 8 spawn per frame | 117.8 us | 121.8 us | 0.048% |
| 100,000 component lookups | 304 us | 341 us | 0.44% |

Once a scene has settled, measuring a frame allocates nothing except the enumerator for a walk.

## What it found here

`--script-stats --describe` plays every demo. Nineteen of twenty stay within the budget and are
reported in two lines. `SceneBasic` goes over it because its 3,001 boxes pile up: about 140,000
pairs and 9,600 contacts a frame. It is a stress scene and was left alone.

Before `GE-201` was finished, the report also caught `SceneVoidSiege` searching the whole world each
frame for an enemy tag nobody had yet.

`ScriptCostTests` holds every demo to no decodes, no file reads and at most ten scans a frame.

## Compatibility

- The queries on `EntityManager` gained two optional parameters the compiler fills in. The old
  signatures remain, hidden from completion, so compiled games and method references still work.
- `Scene` gained the protected method `Measure`. A scene that declares a method with that name and
  one optional string gets warning CS0108: rename it, or mark it `new`.
- While stats are on, `GetEntities()` returns a read-only view of the list, not the list itself.
