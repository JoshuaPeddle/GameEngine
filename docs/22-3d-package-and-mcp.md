# A small 3D package, and a server for agents to use it

Design, December 2026. The tests are in [`spikes/graphics-3d-headless`](../spikes/graphics-3d-headless), and step 2 of [the plan](#5-plan) has
begun: [`GameEngine.Graphics3D`](../GameEngine.Graphics3D) draws a world into a picture. The rest is not built. It follows
[the 3D exploration](18-3d-graphics.md) and aims at that document's tier 1: small lit worlds with made
and imported models, shadows, sky and physics, on desktop and one phone.

## In short

- **One opt-in package, `GameEngine.Graphics3D`.** A 3D scene is an ordinary scene that also owns a 3D
  world. The engine, its input, sound, tests and 2D drawing stay as they are, and so does its loop on a desktop. On a phone
  3D needs a host with a loop of its own, and sound has not been tried there.
- **One separate MCP server with 8 tools** for models, worlds, looking and measuring. Projects, code,
  tests, playing, undo and releases stay in
  [the 2D server](https://github.com/JoshuaPeddle/UnscriptedEngine/pull/109).
- **Agents can see 3D without a GPU.** Tested: the same renderer drew in a Linux container with no GPU,
  display, network or root, in 35 ms a picture, about 1 % of pixels visibly different from a Mac's GPU.
- **No change to the engine was needed** for 3D to appear in its own headless capture.
- **The phone is half answered.** On one strong phone the 2D and 3D layers work together, but not in the way designed
  at first: under a full frame the 2D layer must be painted smaller or less often. [Three of four proofs](23-3d-on-android.md#the-four-proofs)
  have passed. No weaker phone has run it, so 3D on Android would start as [experimental](18-3d-graphics.md#which-phones).
- **20 to 30 agent sessions** to something that can be announced, without an iPhone. The package already draws in a
  browser, and [a first trial there](#the-browser) can come right after step 2. [The smallest first
  step](#5-plan) needs no phone and ends with a trial by an agent.

![A valley from four views, drawn in the container](graphics-3d/headless-valley.jpg)

## What agents did without 3D tools

An outside AI assistant made two 3D games with only the 2D tools, one run each. Both were finished and
passed their own tests. It wrote its own 3D drawing code both times.

| | Flying game | First-person maze |
|---|---|---|
| Tool calls | 90 | 118 |
| Calls on its own drawing code, with builds only that code caused | 12 | 29 |
| Share of everything it sent that was drawing code | 13 % | 50 % |
| Calls to replace the template's scene, tests and four start-up lines | 11 | 10 |
| Refused calls, of which for one guessed argument name | 9, 6 | 6, 4 |
| Calls spent arranging the game so that a key and the pursuer could be seen | 0 | 21 |

What this says about the design:

1. **The words are already there.** The flying game used metres, `Vector3` with Y up, a camera with a place and a
   target, haze with a start and an end, and shapes of a few polygons. The maze used rows of tiles and eye height.
2. **Worlds came from code and a seed, not from a file.** Both deleted the template's level. Tools that
   only understand world files would have been useless, so they must also look at a *running scene*.
3. **It could not look around.** To check one sprite the assistant tried seeds, printed the maze as text,
   added temporary code to move things and took it out again. A free camera removes all of that.
4. **Mistakes were spatial.** The plane was "a flat white blob". Its start lay below the first ring, so
   straight flight missed it. The maze had holes in its outer wall. Each is one measurement.
5. **It wanted surfaces, light and translucency:** brick walls, a lamp, glowing keys, faint columns of air.

## 1. The package

### In and out of the first version

| | In | Out, for now |
|---|---|---|
| World | Things, ground (flat or heights), sky, sun, haze, up to 8 lamps | Terrain streaming, water, weather, day cycle |
| Models | Made from shapes; glTF 2.0 (`.glb`) | FBX, OBJ, Blender files, a model editor |
| Surfaces | Colour, texture, roughness, metal, glow, opacity, and patterns: brick, tiles, planks, noise | Custom shaders, decals |
| Shadows | The sun, one map near the camera | Shadows from lamps, several cascades |
| Movement | Skinned clips from glTF, cross-fade, or turning things in code | State graphs, inverse kinematics |
| Physics | Walking, falling bodies, touching, rays | Vehicles, joints, ragdolls, cloth |
| Sound | Quieter with distance | Direction, echo, Doppler |
| Drawing | 4x multisampling, three quality levels, instancing, culling | Bloom, reflections, occlusion, reflections of the world |

### Next to the 2D engine

`Scene3D` derives from the engine's `Scene`. That one decision gives the rest:

- **Input, sound, assets, scene changes, faults and `Seed`** are the engine's own, and on a desktop the loop too. On a phone
  [a small host](23-3d-on-android.md#how-it-works) runs the loop and calls the engine's tick in it. Touch, pause and return worked
  there. **Sound was not in that test.**
- **2D on top.** Entities, text, effects and the UI kit's drawing are the picture's front layer: score,
  map, touch buttons. An agent that knows the 2D engine already knows this half.
- **Tests** build a scene and tick it. Without a renderer the rules run and nothing is drawn, so tests
  need no GPU.
- **Headless pictures.** The 3D picture is a background layer of the engine's
  [`RenderEffects`](12-render-effects.md). The spike used the unchanged `SceneCapture.Render` and got 3D
  with its 2D text on top, so `play_start` and `play_step` can show 3D in the same way.
- **On a screen** the order is turned round: 3D owns the surface and the 2D layer is a texture blended
  over it at the end, painted again only when it changed. [Tested on one phone](23-3d-on-android.md): both layers
  show the same tick, and the 2D layer is painted by a second thread into memory shared with the GPU. This avoids handing GPU images between Avalonia and
  Dawn on phones: outside Windows, Avalonia 12.2.2's Vulkan
  support accepts [only a file descriptor](https://github.com/AvaloniaUI/Avalonia/blob/12.2.2/src/Avalonia.Vulkan/VulkanExternalObjectsFeature.cs).
  Avalonia controls over 3D work on macOS today and are not promised on phones.

### The 2D layer has a budget

On a phone the 2D layer is painted on the processor, and [a heavy one does not fit beside a full 3D frame](23-3d-on-android.md#proof-c-a-full-frame-on-a-warm-phone-without-a-charger).
Half size passed there once, in one count of 40 seconds, under one kind of load. That is too little for a fixed number, so:

1. 2D that did not change is not painted again. This comes first and costs no sharpness.
2. 2D that changes has a budget in milliseconds and three sizes: full, three quarters and half. A game starts at half and goes up
   only after some seconds without late pictures. It goes down at once when more than 1 % come late.
3. **What counts as late comes from Android's compositor, not from the app's clock.** At three quarters 1.8 % came late on the
   screen while the app counted none.
4. A game may fix the size, for example for small text, and `measure` then warns.
5. Where the screen reports nothing, the layer stays at half size while it changes.

The test read the compositor through `adb`, which a game cannot do. Two ways to try in a game:
[present fences](https://developer.android.com/ndk/reference/group/native-activity) of a surface transaction, from Android 10, or
[past presentation times](https://docs.vulkan.org/refpages/latest/refpages/source/VK_GOOGLE_display_timing.html) in Vulkan. Dawn owns
the swapchain, so neither is certain to be reachable. Finding out belongs to the Android host. If neither works, rule 5 holds.

### GPU objects belong to the package

WebGPUSharp 0.6.0 takes one reference too many for most objects, and the spikes give it back by reaching into the binding's private
fields. That broke once between two .NET runtimes and can break with every new version of the binding. The package does not do it:

- It creates and releases GPU objects through Dawn's C functions alone and holds the handles in a small type of its own, with exactly one
  reference each. The binding still supplies the function declarations, the structures and Dawn itself.
- [The same functions exist for browsers](#the-browser), so there is one GPU layer and not two.
- A test makes 100 devices and compares the process's memory over the last 50. It reads 0.0 MB for each, and 0.6 MB when the
  release of one object is left out on purpose.

Things are not entities. The engine's `CTransform` is 2D and its systems would move, collide and draw them.
As in 2D, the renderer reads a copy of the world made at the end of a tick, never the live one.

### A complete game

This is the spike's own file, played in the container through the engine: a script walks, turns and finds a key.

```csharp
using System.Numerics;
using GameEngine.Core;
using GameEngine.Core.Components;

namespace Headless3D;

public sealed class CourtyardScene : Scene3D
{
    private static readonly string[] Map = ["#########", "#k..#..k#", "#.#.#.#.#", "#.#...#.#", "#.###.#.#", "#...#...#", "#.#.#.#k#", "#.#@..#.#", "#########"];
    private readonly List<Thing> keys = [];
    private Lamp lamp = null!;
    private CText score = null!;
    private Vector3 player;
    private float heading;

    public override int VirtualWidth => 960;
    public override int VirtualHeight => 540;

    protected override void Build(World3D world)
    {
        world.Sky = Sky.Night;
        world.Sun = null;
        world.Fog = new Fog(3, 16);
        world.Ground(40, "#6d6a62");
        Model wall = Load("wall"), key = Load("key");
        world.PlaceRows(Map, cell: 2, (symbol, at) =>
        {
            if (symbol == '#') world.Place("wall", wall, at, solid: true);
            if (symbol == 'k') keys.Add(world.Place("key", key, at + new Vector3(0, 1.1f, 0), floats: true));
            if (symbol == '@') player = at;
        });
        world.Lamps.Add(lamp = new Lamp(player, 9, "#ffd9a0", 1.6f));
        Entities.CreateEntity("hud").With(new CTransform(new Vec2(110, 40))).With(score = new CText("", 30) { Color = SkiaSharp.SKColors.White });
        Input.MapKeys("ahead", GeKeys.W, GeKeys.Up);
        Input.MapKeys("left", GeKeys.A, GeKeys.Left);
        Input.MapKeys("right", GeKeys.D, GeKeys.Right);
    }

    protected override void Step(World3D world, float seconds)
    {
        heading += ((Input.IsActionActive("right") ? 1 : 0) - (Input.IsActionActive("left") ? 1 : 0)) * 120 * seconds;
        var ahead = Vector3.TransformNormal(-Vector3.UnitZ, Model.Turned(heading));
        if (Input.IsActionActive("ahead")) player = world.Walk(player, ahead * 3 * seconds, radius: 0.4f);
        foreach (var key in keys) key.Heading += 90 * seconds;
        foreach (var key in keys.Where(k => Vector3.Distance(k.At, player) < 1.4f).ToArray()) { keys.Remove(key); world.Things.Remove(key); }
        score.Text = $"Keys left {keys.Count}";
        var eye = player + new Vector3(0, 1.6f, 0);
        lamp.At = eye;
        world.Camera = new Camera3D(eye, eye + ahead, View: 70);
    }
}
```

![The scene above, played by a script in the container](graphics-3d/headless-play.jpg)

`Walk` is a simple stand-in in the spike. In the package it asks the physics library.

### Conventions

| | Rule | Why |
|---|---|---|
| Units | Metres, seconds, degrees in files and tools | A size can be checked against a person |
| Axes | Right-handed, Y up | glTF, and what the flying game chose by itself |
| Ahead | -Z. Heading 0 is -Z, 90 is +X, clockwise from above | Seen from above, X goes right and Z goes down, as in the 2D engine. A map as rows of text is placed without flipping |
| Imported models | Turned half round on import | [glTF faces +Z](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#coordinate-system-and-units) |
| Turn | One number is a heading, three are pitch, heading, roll | One number is enough for most things |
| Shape size | Always the full box it fills: width, height, depth | No radius, half height or diameter to guess |
| A model's origin | Between its feet, on the ground | "Place it there" then needs no arithmetic |

### Models

A made model is a file in `models/`, strict like the engine's other formats: unknown keys are refused.

```json
{ "name": "house", "parts": [
  { "shape": "box", "size": [9, 5, 7], "at": [0, 2.5, 0], "color": "#e8dcc6" },
  { "shape": "wedge", "size": [10, 3, 8], "at": [0, 6.5, 0], "color": "#a4493d" },
  { "shape": "box", "size": [1.2, 2.2, 0.2], "at": [0, 1.1, -3.5], "color": "#5b3a29" },
  { "shape": "box", "size": [1.4, 1.2, 0.2], "at": [2.8, 2.8, -3.5], "color": "#7fa8c4", "mirror": "x" } ] }
```

Shapes: `box`, `wedge`, `sphere`, `cylinder`, `cone`, `capsule`, `ring`, and `mesh` with points and faces.
Parts take `at`, `turn`, `color`, `surface`, `glow`, `opacity`, `mirror` and `sheet` (thin, seen from both
sides). A model is one draw however many parts it has, and copies of it share that draw.

![A model sheet with a 1.75 m person for scale](graphics-3d/headless-model.jpg)

glTF is read with [SharpGLTF](https://github.com/vpenades/SharpGLTF): metal and roughness materials,
PNG and JPEG textures, skins and clips. Anything else a file asks for is named in the answer, not dropped.

### Physics

**[Jolt](https://github.com/jrouwe/JoltPhysics) through
[JoltPhysicsSharp](https://github.com/amerkoleci/JoltPhysicsSharp) 2.30**, hidden behind the package's own
words: `Solid`, `Walk`, `Touching`, `Ray`, `Falls`. 200 falling boxes cost 0.4 ms a tick on both machines.

What we found, and what follows:

- **The same drop ended differently on the Mac and in the container**, and identically each time on one
  machine. The binding's
  [build option for equal results](https://github.com/amerkoleci/joltc/blob/main/CMakeLists.txt) is off.
  Tests with falling bodies must allow a margin, and a recording is only exact on the machine type that made it.
  Walking and rays against fixed things should be checked separately.
- The package has binaries for Windows, macOS, Linux and Android. **There are none for iOS or the
  browser**, so both need our own build.
- Its build file turns AVX2 on, so an x64 machine without it may not run this. `doctor` should check.

### Weak devices

- **Three levels.** Starting values: render scale 0.6, 0.75 and 1; multisampling 1, 4 and 4; shadow map 1024,
  1024 and 2048; lamps 2, 4 and 8. Under load the render scale drops first, quickly, and returns slowly.
- **Tone mapping happens in the scene shader**, before multisampling is resolved. That fixes the jagged
  bright edges of the first spike and saves a full-screen pass.
- **Budgets are measured, not guessed.** `measure` reports triangles, draws, lamps and texture memory and
  compares them with limits set from real phones in step 7.
- **The device can be lost at any time.** The world lives in ordinary memory, so everything on the GPU can be
  made again. After two failures the game says so instead of looping.
- **Vulkan 1.1.** Android [recommends it and requires it only of new 64-bit phones from Android 16](23-3d-on-android.md#which-phones-can-share-a-picture),
  so some phones will not run 3D games. Phones that have it must also support the shared pictures that the 2D layer
  uses. Where they are missing all the same, the layer is copied instead, at half size.
- **No Vulkan or Metal:** the game says what is missing. There is no 2D imitation of 3D.
- **A check of the graphics chip at the start**, before the first 3D scene, [as described here](18-3d-graphics.md#which-phones): the
  features and limits, whether 2D can be shared, a small hidden picture read back and compared, and the time of a few heavy frames.
  It picks the level or ends in a clear message. It is written and tested on a software renderer first.

### Rules learned from the earlier spike

1. Never divide one `Vector3` by another: some .NET builds for Android then
   [give wrong answers](https://github.com/JoshuaPeddle/UnscriptedEngine/pull/115). Banned at build time. In that
   test the CoreCLR runtime was right, and
   [.NET 11 makes CoreCLR the default for MAUI apps on Android](https://devblogs.microsoft.com/dotnet/coreclr-progress-and-mono-timeline-dotnet-maui/).
2. WebGPUSharp 0.6.0 never frees objects it creates, so [the package owns its GPU handles](#gpu-objects-belong-to-the-package).
3. A phone's limit is often the processor recording draws, not the GPU. Measure them separately.
4. Paint 2D on a thread of its own, started while the game waits for the screen. Never copy a full-size picture in
   every frame: memory that the GPU reads can be very slow to write.
5. A turned Android screen keeps its window, and a window holds one GPU surface: keep the surface, change its size.
6. A device can be lost inside any call. Treat a failed call as a possible loss before treating it as a fault.
7. After loading, drop the copies that only loading needed.

### Licences

All free and permissive: WebGPUSharp, SharpGLTF, Jolt and its binding (MIT), Dawn (BSD 3-Clause),
SwiftShader (Apache 2.0, never shipped inside a game). Their notices go into
[`THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md) and into release packages.

## 2. Pictures without a GPU

[SwiftShader](https://github.com/google/swiftshader) is a Vulkan driver that runs on the processor. It is on
NuGet as [Silk.NET.Vulkan.SwiftShader.Native](https://www.nuget.org/packages/Silk.NET.Vulkan.SwiftShader.Native).
Dawn opens `libvulkan.so.1` by name, so the drawing process is started with that name pointing at
SwiftShader when the machine has no driver of its own. The play worker is a separate process already.

**Tested** on a 2015 four-core Xeon E3-1220 v5, in Docker with `--network none --cap-drop ALL` and an ordinary user:

| | Container, 4 cores | Container, 1 core | M4 Mac, its GPU |
|---|---|---|---|
| Start to first use | 0.1 s | 0.1 s | 0.1 to 0.9 s |
| 640x360, shadows, 4x multisampling, 39,000 triangles | 35 ms | 103 ms | 4 ms |
| The same at 1280x720 | 72 ms | 206 ms | 7 to 28 ms |
| First sheet of six views, with shader compilation | 0.7 s | 0.8 s | 0.5 s |
| Later sheets | 0.09 s | 0.2 s | 0.06 s |
| 640x360 with 2.3 million triangles | 0.9 s | not run | 0.03 s |
| Peak memory | 290 to 340 MB | 307 MB | not measured |

The Mac was shared with other work, so its times are rough.

**What quality is lost: almost none in the picture.** It is the same code and the same shaders. In played
frames 0.6 % of pixels differed from the Mac's by more than 8 of 255, mostly on edges. What is lost is speed.
A picture says nothing about frame rate on a real device, and faults of a particular GPU driver do not show.
Heavy scenes stay usable for stills, not for watching.

**What it needs:** 24 MB for the driver (71 MB to download, for all platforms at once), and on Linux `libc++1` and `libunwind-18`, because WebGPUSharp's Dawn depends on them and
plain .NET images lack them. On Ubuntu 24.04 the first brings the second, on 26.04 it does not. The 2D engine already needs `libfontconfig1`. `doctor` should name
what is missing, or the package should carry a Dawn that has them built in. A machine where none can be installed has not been
tested, nor has Windows without a GPU.

## 3. The server

`GameEngine.Editor.Mcp3D`. Eight tools. Every one that makes something returns
a picture and findings, so making and looking are one call.

| Tool | Purpose | Arguments |
|---|---|---|
| `guide_3d` | How 3D games are written here, one full example, exact types | `topics` |
| `scene3d_create` | Add the package and a playable starter scene to a project | `project`, `scene` |
| `model_make` | Describe models from shapes | `models`, `replace` |
| `model_import` | Bring in a `.glb` | `name`, `file`, `height`, `facing`, `credit`, `replace` |
| `world_make` | Ground, sky, sun, haze, lamps, and walls from rows of text | `name`, `sky`, `sun`, `fog`, `ground`, `lamps`, `rows`, `legend`, `cell`, `replace` |
| `world_place` | Put, move or remove things in a world file | `world`, `things`, `remove` |
| `look` | See a model, a world or a running scene from anywhere, several views at once | `model` or `world` or `scene` or `lastPlay`, `seed`, `views`, `style`, `size` |
| `measure` | Sizes, distances, reachability, mistakes and cost | the same subject, `between`, `reach`, `things` |

Every tool also takes `project`. One example each:

```json
guide_3d       { "topics": ["overview", "camera", "World3D"] }

scene3d_create { "project": "PaperGlider", "scene": "PlayScene" }

model_make     { "models": [ { "name": "tree", "parts": [
                 { "shape": "cylinder", "size": [0.8, 3, 0.8], "at": [0, 1.5, 0], "color": "#6b4a32" },
                 { "shape": "cone", "size": [5, 5, 5], "at": [0, 4.5, 0], "color": "#3f7a45" } ] } ] }

model_import   { "name": "fox", "file": "downloads/fox.glb", "height": 0.7, "facing": "+z",
                 "credit": "A. Maker, example.org, CC0" }

world_make     { "name": "yard", "sky": "night", "fog": { "start": 3, "end": 16 },
                 "ground": { "size": 40, "color": "#6d6a62" },
                 "lamps": [ { "at": [0, 3, 0], "reach": 9, "color": "#ffd9a0" } ],
                 "rows": ["#####", "#k..#", "#.@.#", "#####"], "cell": 2,
                 "legend": { "#": "wall", "k": "key", "@": "start" } }

world_place    { "world": "yard", "things": [
                 { "name": "bench", "model": "bench", "at": [2, 0, -3], "turn": 90, "solid": true } ],
                 "remove": ["key 2"] }

look           { "scene": "PlayScene", "seed": 5,
                 "views": ["game", "top", { "from": [4, 3, 6], "at": "ring 1" }] }

measure        { "scene": "FogScene", "seed": 5, "between": [["player", "key 1"]],
                 "reach": { "from": "player", "to": ["key 1", "key 2", "gate"], "radius": 0.4 } }
```

- **Views** are words (`game`, `front`, `back`, `left`, `right`, `top`, `corner`, `around` for six) or a camera
  with `from`, `at` and optional `angle`. `at` takes a point or a thing's name.
- **Styles** are `lit`, `things`, `depth`, `wire` and `faces`.
- **Common guesses are accepted**, as the 2D server found it must: `position` for `at`, `rotation` for `turn`,
  `colour` for `color`, `cube` for `box`, `torus` for `ring`. The answer uses the proper word.
- **A refusal lists every problem at once** and ends with the caller's own arguments, corrected.
- **Nested arguments always come with an example** in the tool's description.

### Together with the 2D server

| Question | Answer |
|---|---|
| Whose code? | The same operations library and host, with another list of tools. A fix reaches both. |
| Which project? | Both start with the same `--projects` folder. `scene3d_create` takes the project's name and remembers it. With several projects and no name given, a tool refuses and lists them. |
| Who saves files? | Both write through the same journal and locks, so `history` and `undo` of the 2D server cover 3D files. Undoing across two servers needs its own test. |
| How is it played? | With `play_start`, `play_step`, `play_save` and `tests_run`. Their pictures include 3D. |
| How does `look` see a moment of play? | Every play leaves a recording, and one session can [continue another's](https://github.com/JoshuaPeddle/UnscriptedEngine/pull/113). `lastPlay` runs it again in the 3D server's own process and stops at the same tick. The state's hash is compared, and a difference is reported with the picture. |
| Only one of them connected? | The 3D server says in its instructions which tools belong to the other. The 2D server mentions 3D in one line of its `overview`. |

`scene3d_create` also points all four platform projects at the new scene and removes the template's own scene and
test. That alone was 10 or 11 calls in each trial. The 2D server should offer the same for a named scene.

## 4. How an agent judges 3D

One flat picture hides size, distance and what is behind things. So a look is several views and some numbers.

- **One sheet, fixed angles.** Views share one picture with labels. For a model: corner, front, right, back, top,
  faces. The same angles every time make two versions comparable.
- **Scale.** The ground has one-metre squares and a 1.75 m person stands beside a model.
- **Styles.** `things` gives each thing its own colour, `depth` shows distance, `faces` shows inside-out
  surfaces in red, `wire` shows triangles.
- **Numbers from the picture.** For each thing in view: pixels, box on screen and distance. The spike printed
  `ring 1 379 px at 72 m`. "In view but 9 pixels" and "hidden behind the house" are facts, not guesses.
- **Numbers from the world.** `between` answers in the first thing's own terms: "ring 1 is 90 m ahead and 17 m
  above". `reach` answers "key 2 cannot be reached, the way ends at (4, 0, -6)".

Findings, with how to fix each. The spike planted the first four and found them all:

```
crate part 0 (mesh): faces point inwards; list each face's points counterclockwise as seen from outside.
crate floats 1.4 m above the ground; lower it or set "floats": true.
rock is buried: its top is 3.55 m below the ground.
wall a and wall b overlap by 1.04 m.
```

Also: open edges, pictures that are nearly black or one flat colour, a camera inside something, two surfaces in
the same place, a thing much larger or smaller than a person when its name suggests otherwise, and cost.

Looking at the spike's own sheets taught three more rules:

1. A view from above must drop the haze. The first one was a plain blue rectangle.
2. The person must step aside when it hides the model. It covers the plane in the side view.
3. `faces` must treat thin sheets separately. It coloured a correct paper plane red.

False alarms cost trust, so each finding needs a test on scenes that are right.

## The design tested on paper

The calls an agent would make, with **3D server calls in bold**. Both include two rounds of repair and
two of improvement.

**Flying game, 26 calls.**

1. `project_create { "name": "PaperGlider" }`
2. **`scene3d_create { "project": "PaperGlider", "scene": "PlayScene" }`**
3. **`guide_3d { "topics": ["overview", "ground", "camera"] }`**
4. **`model_make { "models": [plane, tree, house, hoop] }`**, returning four sheets
5. to 9. `files_write`: `Valley.cs`, `Flight.cs`, `PlayScene.cs` and two test files
10. to 14. `tests_run`, `files_edit`, `tests_run`, `files_edit`, `tests_run`
15. **`look { "scene": "PlayScene", "seed": 1, "views": ["game", "top", { "from": [40, 60, 240], "at": "ring 1" }] }`**
16. **`measure { "scene": "PlayScene", "seed": 1, "between": [["plane", "ring 1"], ["ring 1", "ring 2"]] }`**
17. `files_edit`: start level with the ring
18. `play_start { "scene": "PlayScene", "seed": 1, "steps": [{ "ticks": 300, "screenshot": true }] }`
19. `play_step { "steps": [{ "hold": ["Right"], "ticks": 50 }] }`
20. **`look { "lastPlay": true, "views": ["game", { "from": [15, 45, 200], "at": "plane" }] }`**
21. to 26. twice `files_edit`, `tests_run`, `play_start`

**Maze, 24 calls.**

1. `project_create { "name": "FogMaze" }`
2. **`scene3d_create { "project": "FogMaze", "scene": "FogScene" }`**
3. **`guide_3d { "topics": ["overview", "lamps", "walking"] }`**
4. **`model_make { "models": [wall, key, gate, pursuer] }`**
5. to 8. `files_write`: `Maze.cs`, `FogScene.cs` and two test files
9. to 13. `tests_run`, `files_edit`, `tests_run`, `files_edit`, `tests_run`
14. **`look { "scene": "FogScene", "seed": 7, "views": ["game", "top", { "from": "player", "at": "key 1" }, { "from": "player", "at": "pursuer" }] }`**
15. **`measure { "scene": "FogScene", "seed": 7, "reach": { "from": "player", "to": ["key 1", "key 2", "key 3", "gate"], "radius": 0.4 } }`**
16. `play_start { "scene": "FogScene", "seed": 7, "steps": [{ "hold": ["W"], "ticks": 90 }, { "hold": ["Right"], "ticks": 30 }] }`
17. `play_step { "steps": [{ "hold": ["W"], "ticks": 60 }] }`
18. **`look { "lastPlay": true, "views": ["game", "top"] }`**
19. to 24. twice `files_edit`, `tests_run`, `play_start`

| | Needed then | On paper | If its other work stayed the same |
|---|---|---|---|
| Flying game | 90 | 26 | about 68 |
| Maze | 118 | 24 | about 52 |

**The first two columns cannot be compared directly.** The script on paper makes no mistakes beyond four planned
repairs, and the real runs contain every mistake, refused call and change of mind. The script shows that the tools suffice,
not how many calls an agent will need.

The last column is the cautious one. It takes away only calls that this design makes unnecessary (28 and 72) and
adds the six 3D calls. By it, the maze meets [our own rule for announcing](#before-it-is-announced) of less than half the calls (59).
**The flying game does not: 68 against 45.** Much of its other work was refused calls, repairs and flight rules, which 3D
tools do not touch. These are two runs by one assistant, so only the repeated trials in the plan can decide.

The test changed the design four times: `look` and `measure` accept a running scene, `from` takes a
thing's name, several models fit in one call, and `scene3d_create` replaces the start scene everywhere.

## 5. Plan

A session is as in [the exploration](18-3d-graphics.md#tiers): one focused agent session ending in a reviewable
pull request. Effort is judgement. Waiting for review and devices will take longer than the work.

| Step | What it delivers | Sessions | Stop and choose again if |
|---|---|---|---|
| 1. Phone | 3D and the 2D layer together on Android phones. Left: the proof on a weaker phone | 1 to 2 | The layers disagree, or a phone of 2019 with Vulkan 1.1 cannot run the scene at 30 pictures a second at the low level |
| 2. First pictures | The core drawing into a picture, with shapes and its own GPU handles, picture tests in CI on SwiftShader, and three tools: `scene3d_create`, `model_make` and `look`. Then **one trial game by an outside assistant** | 4 to 5 | The agent writes drawing code or needs as many calls as the first run of that game, or a change to the engine's own classes turns out to be needed that breaks 2D games |
| 3. Rest of the server | World files with schemas, `guide_3d`, `world_make`, `world_place` and `measure`, the start-up check on SwiftShader, then **both trial games** | 3 to 4 | Either game needs more than half the calls of its first run, or its agent writes drawing code |
| 4. Physics | Jolt behind our words, walking, touching, rays, falling, then **a trial game with physics by an agent** | 2 to 4 | The agent cannot finish it |
| 5. Import | glTF, textures, skins and clips, then **a trial with imported, animated models by an agent** | 3 to 5 | More than one in five ordinary free models fails to import |
| 6. Android host | **Waits for a weaker phone.** Dawn for Android built in CI from the binding's own commit, with a check that fails when the two differ. The start-up check on phones. A 3D game from the template: sound, lifecycle, Back, rotation, 2D touch, the 2D budget, packaging | 3 to 4 | A game cannot use the engine's sound and lifecycle without Avalonia, or the weaker phone fails [its proof](23-3d-on-android.md#the-four-proofs) |
| 7. Devices | Windows and Linux windows, quality levels, level of detail, budgets from both phones | 3 to 4 | On the weaker phone the sample game cannot hold 30 pictures a second at the low level, or falling bodies cost more than 4 ms a tick |
| 8. Ready | Guide, template, notices, release packages, a sample game | 1 to 2 | The list below is not met |
| | **Total** | **20 to 30** | |
| iPhone | Our own Jolt build, a Metal surface with the 2D layer, a real device | 3 to 6 more | |

**Step 2 is the smallest step that proves something, and it needs no phone.** It answers whether an agent makes a 3D game
with these tools and without drawing code of its own. Steps 2 to 5 run on a desktop and in a container. The Android host comes after them,
because its first question, whether Dawn runs on an ordinary phone, has no answer without one.

**Before step 6** one run of [proof c](23-3d-on-android.md#proof-c-a-full-frame-on-a-warm-phone-without-a-charger) with Android's power saving
off. On a warmed phone it takes about five minutes for the pictures, and it shows how much of the 2D problem that mode caused.

The first version of this plan said 15 to 22 sessions. It left out the Android host, level of detail and trials of physics, import and
animation by agents, and it had no rule for stopping after step 1. The second said 18 to 28. This one adds the package's own GPU handles,
the 2D budget, the start-up check and Dawn's build in CI. The iPhone was named as out and not counted.

**What step 1 asked for and what was done.** The rules set in this document before the test were:

- the median frame is 16.7 ms for ten minutes at the medium level,
- the 2D layer costs at most 2 ms a frame **on the processor** when all of it changes,
- touch, rotation, switching apps and locking the screen work **20 times** in a row, **in the normal app**, and memory does not grow.

The first is met on one phone, which stayed cool. On a warm one with a full frame it is met only with 2D at half size. **The second failed as designed**: painting takes 7 to 8 ms of processor
time. It was met only for the game's own thread, after changing the approach to a second thread. The third was done 10
times at first, then 20 times with locking the screen, but in a small app of its own without Avalonia.
[The results](23-3d-on-android.md) say what that means and what is still to prove.

### Risks

| Risk | What we do |
|---|---|
| Painting 2D on the processor is too slow on weaker phones | Already true on a strong one: [7 to 8 ms](23-3d-on-android.md) for a light layer, hidden by a second thread, and 18 ms for a heavy one, which is not. Paint only when something changed, and otherwise [by a budget](#the-2d-layer-has-a-budget). Next would be painting 2D on the GPU, which is not tried |
| One person maintains the WebGPU binding | All use of it sits in one internal layer, which [owns its handles](#gpu-objects-belong-to-the-package). Dawn for Android is built in our CI from the binding's commit, because Google publishes only other ones |
| The driver package for headless pictures falls behind | Pin it. The system's own software driver is the second choice |
| Pictures look right and the game runs badly | `measure` warns by budget. A phone test before every release |
| Two servers confuse an agent | Step 3 counts wrong calls. If they are common, one server with two sets of tools |
| Scope grows towards tier 2 | The "out" column above. Changing it is a decision, not a pull request |

### Before it is announced

1. A new agent, given one paragraph, makes both trial games with fewer than half the calls of the first runs
   and no drawing code of its own.
2. The sample game runs for 30 minutes on one Android phone, macOS, Windows and Linux.
3. The headless tests pass in CI in a container without a network.
4. Installing takes one command per server, and `doctor` names every missing piece.
5. Limits are written down: which phones, which formats, no iPhone or browser if that is still so.

## The browser

Not in the first version, and nothing in it may rule the browser out. **The package's own code already draws there.**

### What was tried, 30 December 2026

A small scene (a house, trees, a ball, sun, shadows, haze) was drawn by `Painter3D`, compiled with today's .NET 10 for the browser,
in headless Chromium 161 on a Linux server without a GPU. The picture was read back and compared: **0.14 % of its pixels differ
visibly** from the native one.

- **One GPU layer is enough.** Dawn has [a build for browsers](https://dawn.googlesource.com/dawn/+/refs/heads/main/src/emdawnwebgpu/pkg/README.md)
  with the same C functions, and the package calls nothing else. A second binding, which this document asked for before, is not needed.
- The page's code is 1.0 MB compressed, and 1.8 MB with the 2D engine and its drawing library. The first picture took 0.4 s and later ones 0.06 to
  0.12 s on that server's processor, which says nothing about a real GPU.
- What it needed, all of it small:
  - Dawn's browser package from the days of the binding's commit, compiled with the Emscripten that belongs to .NET.
  - **A patch of two words in one of its scripts.** .NET 10 brings Emscripten 3.1.56, and the package is made for 4.0.10 or newer, where
    two functions got another name.
  - A second entry point for each callback, because .NET 10 loses a text that C hands over by value. Without it everything seems to
    work until the first error message.
- Not tried: the page's own canvas, a real GPU, Safari and Firefox, a phone's browser, sound, and .NET 11.

**How the patch survives updates.** The build makes it on the fly from a package pinned by version and checksum, and stops when it
does not find exactly the two places. The package and the binding change together, and a check compares the sizes of the structures on
both sides. .NET 11 brings a much newer Emscripten, so the patch should go away there. That was not tried.

### Proposal: a first trial right after step 2

It can come much earlier than after step 7, because it no longer waits for a binding. **One to two sessions**, one scene from step 2:

1. Draw into the page's canvas, without reading back, at the screen's own rate.
2. Run it on a Mac's own GPU in Chrome and in Safari. Safari has WebGPU from version 26.
3. Write down the first numbers: size of the download, time to the first picture, memory at the start and after ten minutes, and the time
   between pictures with 1,000 and with 20,000 things, with and without
   [compiling ahead of time](https://learn.microsoft.com/en-us/aspnet/core/blazor/webassembly-build-tools-and-aot).

It stops, and the browser goes back to after step 7, if one of these is true:

- Safari does not start, or draws something else than Chrome, and one session does not find out why.
- With 1,000 things and compiled ahead of time, the median is over 16.7 ms on that Mac.
- The download is over 10 MB compressed, or memory grows over the ten minutes.
- The patch turns out to be more than these two words once the canvas is used.

### What is still open for a whole game

| Need | Today | What it takes |
|---|---|---|
| Streaming | The browser app embeds every asset and opens it at once | Models as separate files, fetched before the scene that names them |
| Memory | Desktop code can keep copies freely | One heap, whose limit [may have to be lowered for phones](https://learn.microsoft.com/en-us/aspnet/core/blazor/performance/webassembly-runtime-performance). Free meshes and pictures after upload, keep only collision shapes, set a budget per scene |
| Older devices | The renderer uses vertex buffers and no storage buffers, and a test keeps it so | Browsers' compatibility mode [allows no storage buffers in the vertex stage by default](https://github.com/gpuweb/gpuweb/blob/main/proposals/compatibility-mode.md) |
| Physics | No binary | Build the binding's C library with the Emscripten version of the .NET SDK. Jolt itself [runs in browsers](https://github.com/jrouwe/JoltPhysics.js) |
| The page | | HTTPS, and a clear message where WebGPU is missing. No WebGL version |

Seven rules keep this possible. The build or a test checks those marked with a star:

1. No type of the WebGPU binding in the public API. All use of it is in one internal layer.*
2. Building a world never touches the GPU.*
3. The host starts the GPU, and that call is async on every platform. No game code waits for it.*
4. Nothing in play reads back from the GPU. Picking a thing uses a ray in ordinary memory.
5. A scene names the models it needs, so that a host can fetch them first. `Load` only finds what is already there.
6. No compute shaders and no storage buffers in the vertex stage.* A second thread may help but is never needed:* Android paints 2D on
   one, and with a single thread the same code paints before 3D is recorded. Physics must also run on one.
7. The vector rule applies there too:* the browser keeps the Mono runtime, which has not been tested for that fault.

CI compiles a 3D scene for the browser and runs its rules on that runtime
([`tools/Browser3DCheck`](../tools/Browser3DCheck)), so a broken rule shows at once.

## 6. Rejected

| Idea | Why not |
|---|---|
| Godot or Stride for 3D | The best choice for a large 3D game. Here it would mean a second project format, loop, input, tests and headless play beside ours, and none of the 2D tools would work on it. See [the comparison](18-3d-graphics.md#options) |
| Our own software renderer for agents | A second renderer to maintain, and agents would judge a picture that players never see. SwiftShader runs the real one |
| Mesa's software driver | Should work too, but must be installed as root. Kept as the fallback, untested |
| 3D tools inside the 2D server | Decided: many clients load tool families only when needed |
| Play tools in the 3D server | Two ways to play one game would drift apart |
| One "run this code" tool | Flexible, but each call is a guess, and undo and checks are lost |
| One tool per shape or per property | Dozens of names to choose from and many small calls |
| 3D entities and level files | The 2D components, systems and editor would all need a second meaning |
| BepuPhysics | All C#, so it would run everywhere, and the first thing to try if building Jolt for iOS or the browser fails. It has no ready character controller in the library, and leans on .NET's vector code, where the Android fault was |
| Finding or generating models online | Licences and network access. An agent's own tools can fetch a file, and `model_import` records its credit |

## Decisions needed

1. **Go on to step 2 without a weaker phone?** Decided on 30 December 2026: yes. Steps 2 to 5 need no phone. The Android host waits for
   one, and 3D on Android stays [experimental](18-3d-graphics.md#which-phones) until it has passed.
2. **First phone platform.** Default: Android. An iPhone needs our own Jolt build and a separate way to draw.
3. **.NET 11 on Android** before 3D ships, for its runtime? Default: yes, after checking on a phone. [It builds](23-3d-on-android.md#not-tested).
4. **When to try the browser.** Default: [a first trial right after step 2](#proposal-a-first-trial-right-after-step-2), a whole game after step 7.
5. **How long from a touch to the screen?** [84 ms were measured](23-3d-on-android.md#from-a-touch-to-the-screen), most of it the queue of finished
   pictures that hides late ones. To be decided before step 6:

   | | Delay | Price |
   |---|---|---|
   | Queue as now, 2D started early | 84 ms | None |
   | Queue as now, 2D started after the wait | 74 ms | The game's thread waits 3 to 4 ms for 2D at the median |
   | A queue shorter by one picture | About 17 ms less, by calculation | More late pictures. Not tried, and whether Dawn allows it is not known |

   Default: the first for most games, the second as a setting for games that need quick hands, and the third measured in step 6.

## Running the test

```bash
dotnet run -c Release --project spikes/graphics-3d-headless -- all out
```

The [Dockerfile](../spikes/graphics-3d-headless/Dockerfile) holds the container commands. Other modes: `sheet`,
`valley`, `play`, `bench`, `physics` and `compare`. The spike has no textures, patterns, opacity, import or
animation, and its checks compare boxes, not exact shapes.
