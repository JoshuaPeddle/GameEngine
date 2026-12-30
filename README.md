# GameEngine

A 2D entity–component–system game engine in C#, rendering through SkiaSharp, with
runners for desktop, mobile, and the browser, plus an editor that compiles and
previews scenes live.

Targets .NET 10.

Mobile lifecycle, touch, Back, keep-awake, haptics and artifact verification are described in
[mobile platform support](docs/09-mobile-platforms.md).

## Start a game

```bash
dotnet new install GameEngine.Templates
dotnet new gameengine-game -n MyGame
cd MyGame
dotnet run --project src/MyGame.Desktop
```

That gives you a playable game with desktop, Android, iOS and browser heads, a headless
test project, an `AGENTS.md`, and a GitHub Actions workflow that publishes every target on
a tag push. Or add the engine to a project you already have:

```bash
dotnet add package GameEngine.Core            # the engine, UI-agnostic
dotnet add package GameEngine.Runner.Avalonia # the Avalonia GameView, if you want a host
```

### With an AI agent

```bash
dotnet pack GameEngine.Editor.Mcp -c Release -p:Version=0.2.0-trial -o ~/.gameengine/feed
dotnet tool install --global GameEngine.Tool --version 0.2.0-trial --source ~/.gameengine/feed
gameengine setup --projects ~/Games
```

That prints what Claude Code, Codex or any other MCP client needs. Then ask for a game. The agent creates the project, writes its scenes and levels, plays it
without a window, looks at screenshots and runs its tests. Open the same project in the editor
to watch. Codex, the trust model and the sandbox image are in
[the editor for agents](docs/15-editor-mcp.md).

---

## Layout

| Project | What it is |
|---|---|
| `GameEngine.Core` | The engine: ECS, systems, rendering, input, level format |
| `GameEngine.Demo` | Sample games — Emberbrook RPG, Void Bastion, Void Siege, Void Salvage, Tetris, Astral Relay, Pong, Brick Breaker, Snake, side-scrollers |
| `GameEngine.Runner.Avalonia` | Shared Avalonia host, with Desktop / Android / Browser / iOS heads |
| `GameEngine.Runner.Winforms` | WinForms host |
| `GameEngine.Editor` | Scene and level editor (Avalonia) |
| `GameEngine.Editor.Desktop` | Editor entry point |
| `GameEngine.Editor.Operations` | Everything the editor can do, without a UI |
| `GameEngine.Editor.Mcp` | The program to install: an MCP server that lets an AI agent make and play games, and the same operations as commands ([setup](docs/15-editor-mcp.md)) |
| `GameEngine.Editor.PlayWorker` | Runs a scene for the editor operations in its own process |
| `GameEngine.Editor.ImageGen` | ComfyUI client for generating sprite art |
| `GameEngine.Core.Tests` | Unit and integration tests for the engine |
| `GameEngine.Demo.Tests` | Headless smoke tests that drive every demo scene |
| `GameEngine.Editor.Tests` | Headless view-model tests for the editor |
| `GameEngine.Editor.Mcp.Tests` | Tests that make a game through the real MCP server |
| `templates` | The `dotnet new gameengine-game` template pack |

## Running

```bash
dotnet run --project GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia.Desktop
dotnet run --project GameEngine.Runner.Winforms          # Windows only
dotnet run --project GameEngine.Editor.Desktop           # the editor
```

**Emberbrook RPG** is the first demo-menu entry. Choose New adventure or Continue.
Click to walk and interact; release the mouse and the action continues. **X** stops
an action; **M** repeats gathering. Backpack, Skills, and Journal tabs keep the
current activity running while you inspect your progress.

Complete four connected quests through the village, Sunken Halls, and Ashen Trail.
Gather ore, fish, and ash; use explicit recipe panels to craft equipment and batch
cook food. The **Broken Crossing** is a parallel project after Copper Promise:
pay Bram with materials or coins to open a shortcut and learn smoked trout.
Reinforced tools open a richer vein; an ash spear trades shield protection for
reach. Defeated bosses, a restored bell, a feast, and repaired crossings leave
persistent changes in the world.

The twelve-slot backpack stacks materials to five and smoked trout to two.
The bank supports all item types. **E** eats food; **T** switches the earned charm;
**S/L** save/load; **Q** returns to the menu. Safe village milestones autosave,
with a persistent status for failures. The Sound button mutes feedback cues.

This chapter uses version 6 saves and requires a fresh adventure for older saves.
Desktop saves live under local application data at
`GameEngine/Emberbrook/save.json`; browser disk saves are not supported yet.
See [the RPG play guide](GameEngine.Demo/Emberbrook/README.md) for recipes, quests,
controls, and verification, and [the design plan](GameEngine.Demo/Emberbrook/DESIGN.md)
for the chapter's rationale and remaining human playtest questions.

**Void Bastion** is available in the demo menu: a twelve-wave tower defence game
in the same neon sci-fi setting. Click a socket and a tower card to build. Pulse guns
handle light drones, Rail guns pierce armor and shields, Cryo slows groups, and Mortars
fire predictive splash shells. Every tower has three tiers and First / Strongest / Nearest
targeting; selling recovers 70% of its investment.

Press Space to send the next convoy. E triggers an ion storm that strips shields and slows
enemies; P pauses while you plan or build, and B toggles double speed. Arrow keys select
sockets, A/S/D/F build, U upgrades, X sells, T changes targeting, R restarts, and Q returns
to the menu. Clear rewards fund reinforcements and repair one point of core hull. Wardens
arrive on waves 4, 8, and 12 and deal six core damage if they escape.

`BastionBattle` owns deterministic combat and economy rules; `SceneVoidBastion` maps them
onto pooled engine entities and mouse/keyboard input. Tests play the campaign through
`Engine.Tick`, including victory, defeat, letterboxing, pause, speed, and economy checks.

**Void Siege** is also available in the demo menu. Press Space to start a five-sector
arena campaign: automatic targeting, pursuing drones, strafing gunners, splitting enemies,
destructible cover, salvage repairs, upgrade choices, and a two-phase bullet-pattern boss.
Move with WASD or arrows, dash with Space, and use E for an EMP that clears nearby enemy
shots and stuns drones. Between sectors, choose F for more projectiles, G for firing and
movement speed, or H for armor and repairs. R restarts; Q returns to the menu.

The game runs through Core's movement and swept collision systems. It caps projectiles at
220 and reuses 128 particle entities. `SceneVoidSiegeTests` exercises combat, cover, abilities,
wave transitions, splitting, the boss, victory, and defeat through the headless engine.

**Void Salvage** is a three-sortie cargo extraction game using the Void fleet artwork.
Press Space to launch, move with WASD or arrows, and collect green cores on contact.
Cargo trails behind your tug and slows it down; return to the carrier ring to bank it
and repair one hull. Meet each sortie's quota before the 65-second jump window closes.
Space dashes and destroys raiders on contact. Enemy hits scatter recoverable cargo;
the carrier repels nearby raiders. Between sorties choose F for cargo capacity, G for
engine speed, or H for armor; every upgrade fully repairs the tug. R restarts, Q opens
the menu. Headless tests cover towing, banking, damage, swept ramming, upgrades,
the complete campaign, deadline failure, and scene navigation.

Android, iOS and Browser heads need their platform workloads and SDKs installed.

```bash
dotnet test                                              # both test suites
docker build -f tests.Dockerfile .                       # both suites on Linux
```

On Linux the test projects need `SkiaSharp.NativeAssets.Linux` (already referenced)
and the system package `libfontconfig1`. Without the latter, `libSkiaSharp` fails to
load and the test host crashes rather than reporting failures.

## Writing a scene

A scene builds entities and reacts to collisions. `Initialize` runs once when the
scene is loaded; `Update` runs every frame, after the systems.

```csharp
public class MyScene : Scene
{
    public override int VirtualWidth => 800;
    public override int VirtualHeight => 600;

    public override void Initialize(EntityManager entities, InputManager input,
        AudioSystem? audio, Action<Scene?> resetScene)
    {
        var player = entities.CreateEntity("player")
            .With(new CTransform(new Vec2(100, 100)))
            .With(new CAnimation(LoadAssets().GetAnimation("PlayerIdle")))
            .With(new CBoundingBox(new Vec2(32, 32), blockVision: false, blockMove: false))
            .With(new CMovement(600, 250))
            .With<CInput>();

        input.MapDirections(player);
        input.OnPressed(GeKeys.R, () => ChangeScene(new MyScene()));
    }

    public override void Update(EntityManager entities, SystemContainer systems, double deltaSeconds)
    {
        foreach (var contact in systems.Get<PhysicsSystem>().CollisionEvents)
        {
            if (contact.TryMatch("player", "coin", out var player, out var coin))
                coin.Destroy();
        }
    }
}
```

`contact.Overlap` and `contact.VelocityOf(entity)` describe the impact. `LoadAssets()` decodes a
manifest once and shares it between the scenes a game moves through; the engine owns the result, so
call it in every `Initialize` and never dispose it. Override `Unload()` to undo
anything that outlives the scene. [The scripting guide](docs/16-scripting.md) lists the other
helpers, the mistakes they prevent and what they cost.

Point a runner at it by setting the startup scene in that host's entry point —
for Avalonia, `App.StartupScene = () => new MyScene();`.

## Input

`GeKeys` is the engine's key vocabulary: `A`–`Z`, `Space`, and `Up`/`Down`/`Left`/`Right`.
Each runner builds its own map from those names — Avalonia and WinForms parse them against
their own key enums, the browser head maps them to DOM key names — so a value added to
`GeKeys` reaches every platform without touching a runner.

Keys are bound to named actions, and **several keys can share one action**: an action stays
active until the last key holding it is released, so binding both `D` and `Right` to
`"Right"` behaves the way a player expects.

A touch swipe is classified as `W`/`A`/`S`/`D` (`SwipeGesture.Classify`), so a game that
wants touch input should bind those letters, with or without the arrows alongside.

## Embedding

`GameEngine.Core` has no UI dependency: `Engine.Tick(deltaSeconds)` advances one frame on
whatever thread you call it from, rendering hands out immutable snapshots, and input is a
queue. The headless test harness embeds it that way, so embedding is a tested path rather
than a claim.

Live hosts use demand-driven frame pacing. Static scenes settle through 15 fps Ambient to Idle;
input and posted work wake them. Scenes with custom updates stay Active unless they declare their
activity. Set `engine.FramePolicy.MaxFrameRate = 30` for a battery saver cap, or declare an Idle
board behind a modal through `FramePolicy.Activity`. Fixed simulation steps and direct `Tick`
remain unchanged. See [frame pacing](docs/14-frame-pacing.md) for the API, detection rules,
static-background caching, measurements and Tower Idle adoption steps.

For Avalonia, `GameView` is a plain control you can hand everything to, so several games
can run side by side in one process:

```xml
<local:GameView x:Name="Preview" AudioEnabled="False" />
```

```csharp
Preview.Engine = myEngine;       // or leave it and set Scene / AssetSource instead
Preview.Scene = new MyScene();
Preview.AssetSource = new FileAssetSource(contentRoot);
```

An engine you supply is driven by the view but not owned by it: the view attaches its
invalidation callback and leaves the run loop to you. Set nothing and the view builds its
own engine, falling back to `App.AssetSource` / `App.StartupScene` — the convenience layer
the single-game app template uses.

### Things worth knowing

- **Time is in seconds.** Every `Update` receives `deltaSeconds`, and component
  values like `CGravity.Acceleration` are in virtual pixels per second squared.
- **Coordinates are virtual.** A scene declares its own `VirtualWidth`/`VirtualHeight`
  and the engine letterboxes to the real window. Pointer input is mapped back
  through the same transform, so both agree.
- **Draw order** is spawn order, then `CTransform.Layer` if a scene sets one.
- **`CBoundingBox.BlockMovement` means "solid".** A solid entity pushes a non-solid
  one out; two solids separate, with a stationary one staying put; two non-solid
  boxes only raise a collision event and move nothing.
- **Scene logic runs after the systems**, so by the time `Update` sees a collision
  the positions are already resolved. Use `VelocityA`/`VelocityB` from the event
  if you need the velocity at impact.

## Components

| Component | Purpose |
|---|---|
| `CTransform` | Position, velocity, rotation, scale, layer |
| `CBoundingBox` | Size and solidity |
| `CAnimation` | Sprite strip playback |
| `CText` | Text drawing |
| `CInput` | Directional input flags |
| `CMovement` | Speed and maximum speed |
| `CGravity` | Downward acceleration |
| `CCamera` | View position and zoom; tag the entity `camera` to make it active |

## Assets

`assets.json` sits beside the executable and names everything a game can ask for.

```json
{
  "$schema": "./assets.schema.json",
  "textures": { "TexPlayer": "images/player.png" },
  "animations": { "PlayerIdle": { "texture": "TexPlayer", "frames": 4, "frameDelayMs": 250 } },
  "sounds": { "Hit": "sounds/hit.wav" }
}
```

Frames are read left to right across a single horizontal strip; `frameDelayMs` of `0`
means a static image. Unknown sections and unknown keys are rejected with a message
listing what was allowed. `GameEngine.Core/assets.schema.json` is the published schema —
point a manifest at it with `$schema` and an editor will complete and check it.

The old positional format (`Texture TexPlayer images/player.png` in `assets.txt`) is still
read so existing projects keep working, including its `Font` lines, which remain ignored.

### Where assets are read from

Every read goes through an `IAssetSource` that the host supplies when it builds
the engine:

```csharp
var engine = new Engine(invalidate, assetSource: new FileAssetSource());
```

`FileAssetSource` is the default: it opens rooted or already-existing paths as
given, and resolves everything else under `assets/`. Platforms whose content is
packaged rather than on disk — Android and browser — pass a
`DelegateAssetSource` wrapping their own loader. A scene reads the engine's
source through the inherited `AssetSource` property, so nothing needs a global.

## Level files

Levels are JSON and load through `LevelFile` / `LevelLoader`, or can be built in
code with `LevelBuilder`.

```json
{
  "$schema": "level.schema.json",
  "metadata": { "name": "Training Grounds", "version": "1.0" },
  "entities": [
    {
      "tag": "player",
      "components": [
        { "type": "CTransform", "position": { "x": 100, "y": 100 }, "rotation": 0 },
        { "type": "CBoundingBox", "size": { "x": 32, "y": 32 },
          "blockVision": false, "blockMovement": false },
        { "type": "CInput" }
      ]
    }
  ]
}
```

Every component object needs a `type`. Required and optional fields:

| Type | Required | Optional |
|---|---|---|
| `CTransform` | `position` | `velocity`, `scale`, `rotation`, `layer` |
| `CBoundingBox` | `size`, `blockVision`, `blockMovement` | |
| `CMovement` | `speed`, `maxSpeed` | |
| `CAnimation` | `animationName` | |
| `CText` | | `text`, `size` |
| `CCamera` | | `position`, `zoom` |
| `CGravity` | | `acceleration` |
| `CInput` | | |

`position`, `velocity`, `scale` and `size` are `{ "x": <number>, "y": <number> }`.
Property names are case-insensitive, and `//` comments are allowed.

The loader is strict: an unknown component type, an unknown property or a value of the
wrong kind is rejected with a message naming what was allowed, and suggesting the nearest
known name when it looks like a typo. Nothing is silently ignored — a level that loads is
a level the engine understood in full.

`GameEngine.Core/levels/level.schema.json` is the published JSON Schema. It is generated
from `ComponentSchemas`, the same table the loader validates against, and a test fails if
the two ever disagree. Point a level at it with `$schema` and an editor will complete and
check it as you type.

The loader applies no game-specific behaviour. To react to a particular tag —
wiring an entity called `player` to movement keys, say — register a handler:

```csharp
var loader = LevelManager.CreateLoader(assets);
loader.RegisterEntityHandler("player", (entity, input, audio) => { /* ... */ });
```

## Testing

`GameEngine.Core.Tests` covers the engine directly. `GameEngine.Demo.Tests` runs
every shipped scene through a real `Engine` headlessly with a fixed timestep,
checking each one loads, survives several hundred frames without faulting or
producing non-finite transforms, publishes a renderable snapshot, and survives a
reset — plus per-scene checks on what each demo exists to show.

`Engine.Tick(deltaSeconds)` is what makes that possible: it advances one frame
deterministically without starting a thread, and both run loops are built on it,
so the harness exercises the same path the runners do.

When a frame is slow, `engine.StartScriptStats()` measures game logic and
`engine.StopScriptStats()` returns a report that names what was slow and who asked for it. See
[docs/19-script-reports.md](docs/19-script-reports.md). The compiler warns about common mistakes as
`GAME001` to `GAME007`; see [docs/20-analyzer.md](docs/20-analyzer.md).

## Known limitations

- Audio backends are available for iOS (AVFoundation), Android
  (SoundPool/MediaPlayer), and the browser (Web Audio with gesture unlock).
  Desktop decodes WAV, OGG and MP3 and mixes them itself, through SDL2, so a player installs
  nothing. Mobile playback still needs physical-device acceptance checks.
  See [platform audio](docs/11-platform-audio.md) for registration, lifecycle,
  mixer controls, formats and validation limits.
- `Font` entries in the old `assets.txt` format are parsed but ignored; `assets.json` has
  no fonts section at all.
- Animations support a single horizontal strip only — no grids, no per-frame
  timing, no non-looping playback.

## License

MIT — see [`LICENSE`](LICENSE). Dependency and redistributed-binary notices are in
[`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md). Demo art and audio are CC0
(`GameEngine.Demo/assets/LICENSE`).

## Web client

Play [Emberbrook on the web](https://joshuapeddle.com/GameEngine/).

The browser build opens Emberbrook directly; Q returns to the complete demo menu.
Progress is saved in this browser using local storage. The first visit downloads
the WebAssembly runtime and game assets. Browser audio unlocks after a pointer or
keyboard gesture.

`.github/workflows/pages.yml` publishes the static client after pushes to
`master` or `reliability-plan`. GitHub Pages uses GitHub Actions as its source.

The workflow uses the interpreted WebAssembly build for a shorter deployment
cycle. Release packaging retains its existing AOT configuration. All asset URLs
are relative, so the client works under a repository path as well as a domain root.

## Opt-in visual effects

Runtime SkSL backgrounds, composition-layer shaders, full-screen colour grading,
reduced-resolution bloom, camera response, geometric effects and deterministic PNG
capture are documented in [render effects](docs/12-render-effects.md). All effects
are optional; the ordinary batched renderer keeps its existing default path.
