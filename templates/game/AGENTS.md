# GameTemplate — map for agents

A 2D GameEngine game. Everything here is small and conventional on purpose: the whole
project fits in one context window, and every format rejects what it does not understand
rather than ignoring it.

## Verify a change

```bash
dotnet test tests/GameTemplate.Tests        # boots every scene headlessly, no window needed
dotnet build src/GameTemplate.Desktop       # the no-workload build
dotnet run --project src/GameTemplate.Desktop
```

`dotnet test` is the inner loop. `SceneHarness` runs a scene through a real engine with a
fixed timestep, so a broken level or scene fails with the engine's own error, not a blank
window. Mobile and browser heads need extra workloads (see README); the desktop head and
the tests need none.

## Layout

| Path | What it is |
|---|---|
| `src/GameTemplate/MainScene.cs` | The game. Scenes are plain C# with `Initialize` and `Update`. |
| `src/GameTemplate/levels/*.json` | Levels: entities and their components. |
| `src/GameTemplate/assets.json` | Names every texture, animation and sound. |
| `src/GameTemplate/level.schema.json` | JSON Schema for level files. Levels point at it with `$schema`. |
| `src/GameTemplate/assets.schema.json` | JSON Schema for the asset manifest. |
| `src/GameTemplate.Desktop` etc. | Platform heads. They set the startup scene and the sound backend, and nothing about the game. |
| `tests/GameTemplate.Tests` | Headless scene tests. |

## Level format

Every component object needs a `type`. Unknown types, unknown properties and wrong value
kinds are rejected with a message naming what was allowed — read the error, it lists the
vocabulary. Property names are case-insensitive.

| Type | Required | Optional |
|---|---|---|
| `CTransform` | `position` | `velocity`, `scale`, `rotation`, `layer`, `onScreen` |
| `CBoundingBox` | `size`, `blockVision`, `blockMovement` | |
| `CAnimation` | `animationName` | `flipX` |
| `CMovement` | `speed`, `maxSpeed` | |
| `CText` | | `text`, `size` |
| `CCamera` | | `position`, `zoom` |
| `CGravity` | | `acceleration` |
| `CLight` | | `radius`, `color`, `strength`, `flicker`, `castsShadows` |
| `CInput` | | |

`position`, `velocity`, `scale` and `size` are `{ "x": <number>, "y": <number> }`.
`animationName` must name an entry in `assets.json`.

## Writing a scene

| To | Write |
|---|---|
| Build an entity | `entities.CreateEntity("coin").With(new CTransform(at)).With<CInput>()` |
| Load assets | `LoadAssets().GetAnimation("Player")`. Shared between scenes. Do not dispose it, and call it in every `Initialize`. |
| Steer with keys or swipes | `input.MapDirections(player)` on an entity with `CInput` |
| Run something once per press | `input.OnPressed(GeKeys.Space, Jump)` |
| Put several keys on one action | `input.MapKeys("Jump", GeKeys.W, GeKeys.Space)`, then `input.OnPressed("Jump", Jump)` |
| React to a contact | `if (contact.TryMatch("player", "coin", out var player, out var coin))` |
| Remove an entity | `coin.Destroy()`. Permanent, and applied at the end of the frame. |
| Find an entity that must exist | `entities.RequireEntityWithTag("player")` |
| Go to another scene | `ChangeScene(new GameOverScene())` |
| Clean up on leaving | override `Unload()` |
| See why a frame is slow | `engine.StartScriptStats()`, play, `engine.StopScriptStats()!.ToText()` |
| Time a method of your own | `using var _ = Measure();` as its first line |

- A new entity is invisible to queries until the frame ends. Keep the reference `CreateEntity`
  returns.
- `CTransform.Position` is the top left of an entity with a box. Use `entity.Center`.
- `CMovement(speed, maxSpeed)`: `speed` is an acceleration, `maxSpeed` is the speed.
- A scene that throws stops the engine instead of throwing out of `Tick`. `SceneHarness` fails
  the test when that happens.

## Compiler warnings from the engine

`GAME001` to `GAME007` point at mistakes that compile: a misspelled asset or tag, a `oneShot`
callback that runs twice, reviving a destroyed entity, and loading or searching for the same thing
in every frame. `GAME001`, `GAME003` and `GAME005` fail this build. The others are warnings: act on
one when it is right about your game, and suppress it where it is not. Each is explained at
https://github.com/JoshuaPeddle/UnscriptedEngine/blob/master/docs/20-analyzer.md

## Conventions

- **No comments in code.** Names and structure carry the meaning; anything that needs
  explaining goes in a document like this one.
- **Time is in seconds.** `Update` receives `deltaSeconds`; `CGravity.Acceleration` and
  `CMovement.Speed` are per second.
- **Coordinates are virtual.** A scene declares `VirtualWidth`/`VirtualHeight` and the
  engine letterboxes to the window.
- **`blockMovement` means solid.** A solid entity pushes a non-solid one out.
- **Scene `Update` runs after the systems**, so collisions are already resolved.
- Add a test to `tests/GameTemplate.Tests` for anything you change in a scene or a level.
- `NothingIsLoadedDuringPlay` fails when a scene decodes an image or opens a file while it is being
  played, and names which. Move the load to `Initialize`. A scene that is meant to load as it runs,
  such as a loading screen, should not have this test.
