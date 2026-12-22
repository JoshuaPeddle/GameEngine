# Opt-in rendering effects (GE-120 through GE-125)

`GameEngine.Core.Effects` supplies runtime shaders, reduced-resolution bloom, camera response, geometric effects and deterministic PNG capture. With `RenderOptions.Effects` left null, rendering keeps its existing batched path. Camera response starts at identity and simulation time remains unchanged until a game requests hit-stop.

## Shaders and composition

Construct a `RuntimeShader` once, outside the frame loop. It compiles SkSL through `SKRuntimeEffect.CreateShader`. `Error` contains the compiler diagnostic and an optional reporting callback receives the same message. An invalid background/overlay paints its supplied fallback colour. An invalid layer or full-screen post-process preserves the unfiltered scene.

Shaders may declare these uniforms. Undeclared uniforms need no dummy values:

| Uniform | Meaning |
| --- | --- |
| `uniform float time;` | Unscaled engine presentation seconds |
| `uniform float2 resolution;` | Virtual dimensions for backgrounds, overlays and custom layers; output pixels for full-screen post-processing |
| `uniform float2 camera;` | Active camera position, or zero without a camera |
| `uniform shader content;` | Source image for a layer shader or full-screen post-process |

```csharp
using var sea = new RuntimeShader(source, SKColors.Navy, Console.Error.WriteLine);
using var grade = new RuntimeShader(gradeSource, SKColors.Transparent);
using var effects = new RenderEffects
{
    Background = sea,
    PostProcess = grade,
    Bloom = BloomQuality.Low,
    Layers = [new EffectLayer(DrawWeather), new EffectLayer(DrawEnergy, Bloom: true)]
};
engine.RenderOptions.Effects = effects;
```

The order is background, normal scene snapshots, custom layers, bloom, overlay, then full-screen post-process. Custom `EffectLayer` callbacks draw in virtual screen coordinates and may each supply a `RuntimeShader`. These are additional composition layers, independent of numeric ECS sprite layers. Use `content.eval(p)` in a layer shader to sample its rendered image. Backgrounds and overlays can animate procedurally without a source image. An overlay should return premultiplied colour and alpha. Full-screen post-processing also includes the letterbox and optional FPS counter.

Callbacks run on the paint thread. Publish immutable data or synchronize a bounded presentation buffer; do not read the live entity manager from a callback. Callbacks must not advance state or consume simulation RNG. Bloom-marked callbacks run once; their composed image supplies both the visible layer and its glow. The renderer restores the host canvas even if a callback throws.

Assign effects before starting, or use `RenderSystem.SetEffects` to replace/detach a running pipeline under its paint lock. The caller owns the pipeline and shaders. Detach before disposing them. `RenderSystem` owns its full-screen intermediate surface. `RenderEffects` owns its layer and bloom surfaces, paints and blur filter; disposing it does not dispose shaders that may be shared by other pipelines.

## Bloom and cost controls

Bloom collects additive snapshot batches, additive particles and custom layers marked `Bloom`. Ordinary opaque sprites do not require a luminance threshold pass. The bright buffer is transparent, blurred with Skia's image filter and composited with `SKBlendMode.Plus`. `BloomStrength` controls the contribution from zero to one.

| Quality | Bright and blur dimensions | At 720 by 1000 virtual |
| --- | --- | --- |
| Off | No bloom rendering or blur | No per-frame bloom work |
| Low | Quarter width and height, sigma 3 | 180 by 250 |
| Medium | One-third width and height, sigma 4 | 240 by 333 |
| High | Half width and height, sigma 5 | 360 by 500 |

Surfaces are retained across frames and rebuilt when dimensions or GPU context change. A GPU canvas uses the same `GRRecordingContext` for its intermediates, avoiding readback and upload. A raster canvas uses raster surfaces. Off retains already allocated buffers for cheap re-enabling. Dispose the pipeline to release them. Quality is read once per frame so a settings change cannot switch allocation policy halfway through drawing.

## Background quality and atmosphere (GE-130)

`RenderEffects.BackgroundScale` defaults to `1`, preserving the direct shader path. A value between zero and one evaluates the background on a retained surface of that fraction of the virtual width and height, then linearly upscales it. The shader still receives the original virtual `resolution`, time and camera uniforms. `0` paints only the fallback colour. Non-finite values and values outside zero through one are rejected. Intermediates use the host GPU context and are disposed with the effects pipeline.

`BackgroundLayers` draw after that background and before scene sprites. This supports stars, distant silhouettes, reflections and parallax without passing them through bloom. Canvas state is restored around each callback. These callbacks follow the same paint-thread synchronization rules as foreground layers.

Aurora uses scales `0`, `.25`, `.375` and `.5` for Off, Low, Medium and High. Its 720 by 1520 virtual background therefore shades zero, 68,400, 153,900 or 273,600 pixels. At 1440 by 3040 output, Low reduces background shader work by a factor of 64 compared with the direct path. This is a pixel-work bound, not a GPU timing claim. Bloom remains independent.

## Scene resolution cap and retained surfaces (GE-131, GE-132)

`RenderOptions.MaxRenderWidth` is an optional physical-pixel width limit for scene drawing. Zero preserves the direct path. A positive cap draws an oversized scene into a retained surface at that width and proportionate height, then scales it into the original viewport. Host transforms, virtual coordinates, input projection and separate native HUD controls keep their dimensions. The cap uses device dimensions so high-DPI host canvases cannot bypass it. Post-processing remains after the scene composite.

Aurora Low and Off cap the battlefield at 720 physical pixels wide; Medium permits 1080 and High permits 1440. Its Avalonia HUD remains at native resolution. Scenes below the limit use the direct path without an intermediate.

Surface retention compares exact device clip dimensions. Skia's conservative `LocalClipBounds` can expand beyond the allocated surface, which previously made the cache allocate again on every frame. The renderer inverse-maps exact device bounds for its viewport and uses exact bloom dimensions when scaling into the glow surface. Tests verify surface reuse, resize, high-DPI hosts, post-processing, canvas restoration and input coordinates.

## Camera and geometry

`engine.CameraEffects.Shake(amplitude, seconds)` applies deterministic oscillation with linear decay. Amplitude is in virtual pixels. `ZoomPunch(amount, seconds)` adds a zoom that decays quadratically. `HitStop(seconds, timeScale)` scales system and scene delta time, with a default scale of zero. Its timer and shader time advance in real supplied tick seconds, so a complete freeze expires. Values must be finite and non-negative; hit-stop scale is bounded to zero through one. Effects alter neither saved entity positions nor physics shapes. Screen-to-world conversion applies the inverse shake and zoom.

`EffectGeometry.Trail` draws a tapered polyline, `Beam` draws a gradient streak, `Ring` draws an eased shockwave, and `Lightning` returns a bounded seeded polyline with exact endpoints. Cache lightning points at birth. `Shatter` emits bounded radial fragments using the caller's sprite region or shaped fragment texture through a normal pooled `ParticleEmitter`. `ParticleEmitter.Spawn` accepts a validated direct birth with position, velocity, scale, rotation and life. Cosmetic particles retain normal pool recycling semantics and never become ECS bodies.

## Capture

`SceneCapture.Render(engine, width, height, seconds, step)` initializes/presents a queued scene, advances that supplied engine by the requested duration using fixed steps plus a final remainder, checks engine faults and returns PNG bytes. Pass a fresh identically seeded engine/scene for each reproduction. The engine is borrowed, and capture advances its state. It does not seek an already advanced scene backwards. External clocks, assets and cosmetic seeds must also be fixed by the caller.

The callback overload `SceneCapture.Render(width, height, time, draw)` supplies an `EffectFrame` and a transparent headless canvas. It can compose a captured battlefield and a headless Avalonia UI into a phone screenshot. It does not itself advance simulation. No display server or GPU is required.

## Verification and measurements

`EffectsTests` covers compiler diagnostics and fallback pixels, all three uniforms, content grading and fallback, full-screen grading, bloom spread at all four qualities and resizing, hit-stop expiry, shake/zoom decay, seeded geometry, pool saturation, canvas restoration, capture faults and repeated real-engine PNG equality. The integrated Release solution builds with zero warnings. All 701 engine tests pass: 380 Core, 249 Demo, 57 Editor and 15 Runner.

Run the reproducible desktop measurement with:

```sh
dotnet run --project GameEngine.Benchmarks -c Release -- --effects
```

`--effects --metal` additionally creates a macOS Metal surface and synchronizes each submit. This automation session could not create a Metal device, so no GPU result is claimed. Raster timings and the expected phone budget are recorded in the consuming game's `art/style-frames/verification.md`. Raster screenshot throughput must not be presented as a GPU frame-rate measurement. Both native desktop launch attempts returned Avalonia RenderTimer error `-6661`; headless rendering passes. Physical-device GPU, thermal and complete-frame measurements remain necessary to verify a 12 ms phone budget.

## Optional draw timing (GE-133)

Set `RenderOptions.DrawMeasured` to receive `DrawMeasurement(CpuSeconds, Accelerated)` after each draw. The timer includes resolution-cap rendering and compositing and reports whether the host canvas has a GPU context. It excludes asynchronous GPU completion, the host HUD and frame pacing. The callback runs on the paint thread and must remain short and non-throwing. With no callback, timing is disabled.

Aurora enables sampling only with `TOWER_IDLE_PROFILE=1`, or Android launch extra `--ez profile true`. Its log prints mean and p95 draw and scene-update milliseconds every 300 presentations. Normal launch keeps this instrumentation disabled.

## Intermediate bloom quality (GE-140)

`BloomQuality.Medium` adds one-third-size retained bloom buffers and sigma 4 between Low (one-quarter, sigma 3) and High (one-half, sigma 5). Off, Low and High retain numeric values 0, 1 and 2; Medium is 3. Menu code should order levels explicitly instead of assuming enum numeric order is visual quality order. Bloom spread and resize coverage includes all four levels.

Aurora chooses physical scene caps and atmospheric scales per quality level. The game's opt-in Android benchmark starts an asynchronous GPU timer inside the scene lease, ends it after native HUD submission and collects completed results on later frames. CPU markers include the native HUD. System compositor work is outside these measurements. It is independent of `DrawMeasured`, which continues to report CPU submission only. Quality selection, raw phone CSV paths, measurement boundaries and presentation cadence are documented in the game's verification notes.

## Single-pass bloom layers (GE-141)

Bloom-marked custom layers draw once into a retained source surface, with any layer shader applied before their visible and glow contributions are composited. Source dimensions are half the virtual size at Low, three quarters at Medium, and full size at High. These dimensions are independent of the quarter, third and half-size glow buffers. A shader still receives virtual resolution and coordinates. Unmarked layers keep their direct drawing path. Coverage verifies graded glow pixels, single callback invocation, reuse and resize at all enabled qualities.

## Host GPU instrumentation (GE-142)

`GameView.DrawBoundary` is an optional `Action<SKCanvas, bool>`. It receives `true` before scene rendering and `false` afterward, with the after callback protected by `finally`. Both calls use the scene's existing graphics lease. The canvas is borrowed for the duration of each callback and must not be retained. Observers run on the paint thread, must not throw and must not access live ECS state. With no observer, the host keeps its ordinary drawing path. Aurora uses these boundaries only in its isolated Android benchmark; a real Skia game UI check verifies balanced callbacks.

## Per-stage render statistics (GE-170)

Set `RenderOptions.DrawStats` to a `RenderStatsHandler(in RenderFrameStats stats, ReadOnlySpan<double> layerSeconds)`. The callback runs under the draw lock on the paint thread after canvas restoration. Keep it short and non-throwing. It can run alongside `DrawMeasured`. The span is borrowed for the callback and has one slot per `RenderEffects.Layers` entry in array order, with zero for skipped layers. A null handler disables stage instrumentation. The renderer reuses the timing buffer while the layer count stays the same.

| Stage | Work measured |
|---|---|
| Background | Background shader and layers, including the cached image draw on a hit |
| Entities | Snapshot traversal and culling, sprite atlas batches, animations, text and debug entity draws |
| Layers | Custom layer callbacks and their shaders, plus the overlay shader. Each span slot measures the work for that layer only. |
| Bloom | Source buffers and blits, additive batch redraw, blur and glow composite |
| Composite | Resolution-cap and post-process buffer setup, cap blit and full-screen post-process pass |

`TotalSeconds` also includes setup and cleanup outside these stages. The stats describe CPU draw and submission time. They exclude asynchronous GPU completion, the host HUD and frame pacing. `Accelerated` indicates whether the canvas has a GPU context. Counts cover snapshot entries that issued a draw, nonempty atlas batches and their real sprites in the entity pass, animation and text draws, configured layers, and offscreen surfaces created during the draw. `BackgroundCacheHit` flags reuse of the cached background image. `SceneWidth` and `SceneHeight` are the scene target size in device pixels after any resolution cap.

To log p95, have the callback copy each stage's seconds into preallocated arrays and hand completed batches to a logger off the paint thread. For example, sort 300 samples per stage, read index 284 for the nearest-rank p95 and multiply by 1000 to log milliseconds. Copy any per-layer samples you need before the callback returns. Run `dotnet run --project GameEngine.Benchmarks -c Release -p:UsedAvaloniaProducts= -- --stages` for a raster example.
