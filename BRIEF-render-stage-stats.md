# Brief: per-stage render statistics (opt-in, zero allocation)

## Why
Tower Idle on the 2019 Galaxy Note10+ spends about 13 ms of CPU per frame in scene plus HUD at
Low quality (GPU only about 5.7 ms), so Medium misses the 60 fps budget. `RenderOptions.DrawMeasured`
only reports one total. We cannot see whether the time goes to the background shader, sprite
batches, game-supplied `EffectLayer` callbacks, bloom, the resolution-cap blit or post-processing.
This job adds an opt-in breakdown so every later optimization is aimed by data.

## Decided design
- Add to `GameEngine.Core` (namespace `GameEngine.Core.Systems`, beside `DrawMeasurement`):
  - `public readonly struct RenderFrameStats` with at least: `TotalSeconds`, `BackgroundSeconds`
    (background shader and `BackgroundLayers`, including cache hits), `EntitiesSeconds` (snapshot
    entries, atlas batches, animations, text), `LayersSeconds` (all `EffectLayer` work outside bloom
    compositing), `BloomSeconds` (bloom source, blur and composite), `CompositeSeconds` (resolution-cap
    surface blit and post-process pass), `Accelerated` (canvas has a GPU context), counts:
    `EntriesDrawn`, `AtlasBatches`, `AtlasSprites`, `AnimationDraws`, `TextDraws`, `LayerCount`,
    `BackgroundCacheHit` (bool), `SurfacesCreated` (offscreen surfaces allocated during this draw),
    and the scene surface size actually rendered (`SceneWidth`, `SceneHeight` in device pixels).
    Pick exact names to fit the codebase; keep them obvious.
  - `public delegate void RenderStatsHandler(in RenderFrameStats stats, ReadOnlySpan<double> layerSeconds);`
    `layerSeconds[i]` is the CPU time of `RenderEffects.Layers[i]` this frame (0 when skipped).
  - `RenderOptions.DrawStats` of type `RenderStatsHandler?`. Null (default) means no `Stopwatch`
    calls, no counters touched beyond what exists today, and identical pixels.
- Timing uses `Stopwatch.GetTimestamp()` around stage boundaries inside `RenderSystem` and
  `RenderEffects`. Buffers (the per-layer array) are allocated once and reused; resize only when the
  layer count changes. Enabled steady-state drawing must allocate zero managed bytes per frame.
- Keep `DrawMeasured` exactly as it is (Tower Idle uses it). Both may be set at once.
- The handler runs on the paint thread inside the draw lock, same contract as `DrawMeasured`:
  short, non-throwing. If it throws, behave the same way `DrawMeasured` does today (check and match).
- Do not change public behavior or pixels of any existing path. No new package dependencies.
- `GameEngine.Benchmarks`: add `--stages` that runs the existing effects workload with `DrawStats`
  set and prints mean and p95 per stage and the counts, on the raster surface. Say plainly in its
  output that raster CPU timings are not phone GPU timings.

## Files and limits
- Expected: `GameEngine.Core/Systems/RenderSystem.cs`, `GameEngine.Core/Effects/RenderEffects.cs`,
  a new small file for the struct and delegate if cleaner, `GameEngine.Benchmarks`, tests in
  `GameEngine.Core.Tests`, docs.
- Follow `AGENTS.md`: no comments in code except short "why" notes, zero warnings, time in seconds.
- Do not touch Android/iOS/browser heads, the UI kit, the template, or package versions.
- Do not build the whole solution (it builds Android, iOS and browser heads and fills the disk).
  Build and test only: `GameEngine.Core.Tests`, `GameEngine.Demo.Tests`,
  `GameEngine.Runner.Avalonia.Tests`, `GameEngine.Benchmarks`, all `-c Release`. Add
  `-p:UsedAvaloniaProducts=` to every dotnet command.
- Never push to master, never force-push. Commit on this branch (`render-stage-stats`) and push with
  `git push origin render-stage-stats`. If the sandbox blocks commits, leave the work uncommitted and
  say so.

## Acceptance
1. Tests in `GameEngine.Core.Tests` prove: (a) with `DrawStats` null, a scene with background,
   layers, bloom and a resolution cap renders byte-identical PNG output before and after this change
   (compare against output produced with the handler set too: pixels must be equal either way);
   (b) with the handler set, stage times are finite, non-negative, and their sum does not exceed
   `TotalSeconds` by more than a small epsilon; (c) counts match a known scene (for example N sprites
   in one atlas batch, M text entries, K layers, bloom on and off, cache hit on the second frame of a
   cached background); (d) `layerSeconds.Length == Layers.Length`; (e) steady-state enabled drawing
   allocates 0 bytes over 100 frames (`GC.GetAllocatedBytesForCurrentThread`, after warmup), and the
   disabled path also allocates 0 bytes; (f) a throwing handler behaves like a throwing
   `DrawMeasured`.
2. `dotnet test` passes for the three test projects named above, zero warnings.
3. `dotnet run --project GameEngine.Benchmarks -c Release -p:UsedAvaloniaProducts= -- --stages`
   prints the breakdown. Also run `-- --effects` before (on `origin/master` numbers already in
   docs/12) and after, and report whether the disabled path changed mean draw time beyond noise.
4. Docs: a short section in `docs/12-render-effects.md` (after GE-142) titled "Per-stage render
   statistics (GE-170)" explaining the API, the boundaries of each stage, that the numbers are CPU
   submission time and not GPU time, and how a game logs p95 per stage. Add GE-170 to
   `docs/02-findings.md` in the style of nearby entries, status fixed. One line in `AGENTS.md` if
   there is a natural place. No em dashes anywhere.
5. Delete this brief in the final commit.

## Final message must report
Files changed, the public API added (signatures), test names and counts, benchmark output (stages and
the before/after effects numbers), anything you could not verify, and the commit hashes.
