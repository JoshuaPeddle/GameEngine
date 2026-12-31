# GameTemplate

A 2D game built on [GameEngine](https://github.com/JoshuaPeddle/UnscriptedEngine).

## Run it

```bash
dotnet run --project src/GameTemplate.Desktop
```

WASD or the arrow keys move the player (swipe on a touch screen); collect the gold pickups.

## Test it

```bash
dotnet test tests/GameTemplate.Tests
```

The tests boot every scene through a real engine headlessly, with no window or display. This
is the fastest way to find out whether a change to a scene or a level works.

## Edit it

- **The game** is `src/GameTemplate/MainScene.cs`. Scenes are plain C#.
- **The level** is `src/GameTemplate/levels/level1.json`. It points at
  `level.schema.json`, so an editor that understands `$schema` will complete and validate
  it as you type. The loader rejects anything it does not recognise and tells you what it
  did expect.
- **The assets** are listed in `src/GameTemplate/assets.json`.

## Publish it

`.github/workflows/publish.yml` builds every target in CI on a tag push, so you never have
to install a mobile or web SDK locally:

```bash
git tag v0.1.0 && git push --tags
```

Locally, each head needs its own toolchain:

| Head | Needs |
|---|---|
| `src/GameTemplate.Desktop` | nothing beyond the .NET SDK |
| `src/GameTemplate.Browser` | `dotnet workload install wasm-tools` |
| `src/GameTemplate.Android` | `dotnet workload install android`, plus a JDK |
| `src/GameTemplate.iOS` | `dotnet workload install ios`, plus Xcode on macOS |

`dotnet build` at the root builds every head and will fail on any workload you have not
installed. Build the head you want instead, or install the workloads you need.


## Mobile host services

The Android activity, iOS delegate and browser visibility bridge pause the engine when the
host becomes inactive. Subscribe to Engine.LifecycleChanged to checkpoint a save at Pause
or Background. Resume is idempotent and preserves a separate game pause.

Pointer events carry ContactId and IsCaptured. Bind Cancel to abandon an interrupted drag.
Release-to-key gestures default off; set inputManager.ReleaseGesturesEnabled in Initialize
only when the game wants Space/WASD taps and swipes. Android Back raises Engine.BackRequested;
mark it handled to dismiss a panel. Otherwise it pauses first and allows platform navigation
when already paused.

Engine.HostServices exposes KeepAwakeEnabled, HapticsEnabled, capability flags and unavailable
reasons. Keep-awake is released on pause, background and detachment. Haptics uses Placement,
Rejection and Reward cues and persists the mobile user toggle in private preferences. Browser
wake locks depend on browser support and permission. Test both services on physical devices.

The iOS head requires iOS 15.0 and bundles PrivacyInfo.xcprivacy. Review its declarations when
adding SDKs or changing data use, and inspect the final signed archive before store submission.

## Frame pacing

The starter scene declares `FrameActivity.Idle` because its custom update only responds to
collisions. The engine automatically stays Active for held input, movement, sprite animation,
particles and camera effects. Once quiet it offers 15 fps briefly, then sleeps until input or
`Engine.Post` wakes it. Add timers or transitions by returning `FrameActivity.Active` while they
run; return `FrameActivity.Ambient` for continuous subtle motion. Unmodified custom scenes default
to Active so their update logic keeps running.

`engine.FramePolicy.MaxFrameRate = 30` caps presentation for a battery saver setting while
preserving fixed simulation steps. Use `engine.Post(e => e.FramePolicy.MaxFrameRate = 30)` from
UI code. `FramePolicy.Activity = FrameActivity.Idle` explicitly freezes a board behind a modal;
assign `null` to restore automatic detection. `engine.RequestFrame()` requests a fresh snapshot
and paint, respecting the cap. Direct `Engine.Tick` remains deterministic and ignores pacing.
