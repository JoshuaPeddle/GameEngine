# 3D graphics: what simulator quality would take

Exploration, December 2026. Nothing here is part of the engine yet. The spike is in
[`spikes/graphics-3d`](../spikes/graphics-3d), outside `GameEngine.sln`.

## Recommendation

**Extend GameEngine with a separate, opt-in 3D package built on WebGPU, commit to tier 1 only, and
make one thing the gate for finishing tier 1: 3D and Avalonia composed together on a real phone. Decide
on tier 2 after that. Do not build tier 3 here.** `GameEngine.Core` stays
2D and unchanged. If a tier 3 simulator is the actual product, use an existing engine for it.

Why:

- The riskiest part works on macOS. C# renders a lit outdoor scene through WebGPU inside an Avalonia
  window at the display's 60 Hz, with no CPU copy and with a 2D GameEngine scene on top.
- The same renderer runs on a real Android phone through Google's own Android build of Dawn.
- WebGPU is the only route examined that has one shader language and one API design for desktop,
  phones and browsers. It is thin: the spike is about 2,500 lines, including shaders.
- Tier 3 is mostly content, streaming and tools. Owning that for one reviewer is a poor use of time
  when Godot and Stride are MIT licensed and already have much of it.

"Simulator quality" was not defined, so this document reads it as visuals in the class of a modern
flight, driving or marine simulator: physically based materials and light, large outdoor worlds, sky,
weather, water, long views without precision faults, and steady frame pacing.

## Tiers

Sizes are judgement, not measurement. A session is one focused agent work session ending in a
reviewable pull request. Elapsed time depends on review and on access to devices, not on typing.

| Tier | What a player sees | Agent sessions | What a person must do | Risk |
|---|---|---|---|---|
| 0. Today | 2D | 0 | Nothing | None |
| 1. Solid 3D | Small lit worlds, imported models, shadows, sky, physics | 12 to 25 | Review; test on one iPhone and one Android phone | Medium: mobile native builds |
| 2. Outdoor world | Kilometres of terrain, water, weather, vegetation, day and night | 40 to 80 more | Review; judge the look; choose assets; test several GPUs | High: performance and tooling |
| 3. Simulator class | Real places, volumetric weather, detailed vehicles, long sessions | 150 or more, open ended | Fund data and art; domain experts; hardware lab | Very high |

### What is missing

"Spike" means a first version exists in the spike, not that it is production ready.

| Area | Tier 1 | Tier 2 adds | Tier 3 adds | Risk |
|---|---|---|---|---|
| GPU layer | Thin interface over Dawn, wgpu-native and browser WebGPU; device loss | Pipeline cache, memory budgets | Ray tracing where present | Medium |
| Render graph | Fixed pass list (spike) | Real graph with transient textures | Async compute | Low |
| Materials | glTF metal and roughness, clear coat (spike) | Decals, blending, wetness | Measured materials | Low |
| Shadows | Three cascades (spike) | Point and spot, caching | Very long range | Medium |
| Global light | Sky lighting (spike) | Probes, screen-space occlusion | Dynamic bounce light | High |
| Atmosphere | Physical sky (spike) | Time of day, fog, rain, 2D clouds (spike) | Volumetric clouds, real weather | High |
| Terrain and water | None | Nested grid terrain and lake (spike), erosion, rivers | Real elevation and imagery, coast and swell | High |
| Detail and streaming | Per-model levels | Culling on the GPU, tiles loaded in background | Planet scale | High |
| Large worlds | One content origin with a 64-bit camera (spike) | An origin per tile, for physics and audio too | Curved earth | Medium |
| Animation | Skinning and blending | State graphs, foot placement | Motion matching | Medium |
| Physics | Jolt through [JoltPhysicsSharp](https://github.com/amerkoleci/JoltPhysicsSharp), MIT | Vehicles, terrain colliders | Validated flight or tyre models | Medium |
| Audio | Position and falloff | Occlusion, reverb, Doppler | Full engine and cabin sound | Low |
| Import | glTF through [SharpGLTF](https://github.com/vpenades/SharpGLTF), MIT | Texture compression, model levels | Map data pipeline | Medium |
| Editor | 3D view, move and rotate handles | Terrain and foliage tools | World building tools | High |
| Tests | Rendered-image comparison, shader checks in CI | Frame-time budgets per scene | Device lab | Medium |

An agent team can realistically do tiers 1 and 2: the techniques are published, and an agent can
render a frame, look at it and correct it. Agents are weak at judging feel, fixing faults that occur
on one GPU model, and making a coherent set of art. Those set the pace from tier 2 on.

## The spike

An outdoor scene drawn from .NET 10 on an Apple M4 MacBook Air (10 GPU cores, no fan).

![A 2D GameEngine scene drawn over the 3D surface](graphics-3d/2d-over-3d.jpg)
![Lake and mountains from the air](graphics-3d/aerial.jpg)

It includes PBR with clear coat, a computed atmosphere, image-based light from that sky, three shadow
cascades, terrain out to 32 km, a lake with reflections, 28,540 trees, grass, 4x MSAA and filmic tone
mapping. It loads in about 0.4 s once shaders are cached; the slowest uncached start was 5.6 s.

### Measured

**In a live Avalonia window** at 2560x1600, on AC power, with the scene and a 2D `GameView` on top,
the compositor asked for a new frame every 16.67 ms (median), 17.59 ms (95th percentile), 17.68 ms
(99th) and 17.83 ms (worst) over 766 frames, and a free image was ready every time. UI thread work was
1.3 ms a frame at the median. This measures how evenly frames were requested, not when they reached the
screen, in one 14 second run with a chase camera and the first second left out. The spike's clean-up and error handling were
corrected afterwards; the offscreen tests were repeated, the window run was not.

![The live window](graphics-3d/window.jpg)

**GPU time offscreen**, from timestamp queries over 200 frames per row, one frame in flight, 4x MSAA.
Only the total per frame is given: the GPU overlaps passes, so the benchmark's per-pass figures cannot
be added up. Median, then 99th percentile, in milliseconds:

| Resolution | Camera | AC power | Battery, Low Power Mode |
|---|---|---|---|
| 1920x1080 | Chase | 7.8 / 7.9 | 10.7 / 13.3 |
| 1920x1080 | Aerial | 9.6 / 9.7 | 13.4 / 14.5 |
| 2560x1664 | Chase | 9.6 / 9.8 | 14.2 / 15.6 |
| 2560x1664 | Aerial | 12.2 / 12.5 | 19.1 / 26.5 |
| 3840x2160 | Chase | 13.0 / 13.5 | 21.2 / 26.4 |
| 3840x2160 | Aerial | 17.0 / 17.4 | 28.5 / 32.1 |

- 60 fps allows 16.7 ms. On AC everything fits except 4K from the air. In Low Power Mode it fits at
  1080p only: at 2560x1664 the road view takes 17.9 ms once it is composed with the 2D scene. A real
  view needs a render-scale setting.
- Longer runs on AC at 2560x1664, 3,000 frames each: 9.0 ms median and 11.3 ms at the 99th percentile
  from the road; 12.4 ms and 14.0 ms from the air, where forest and lake fill most of the picture.
- Memory: 798 MB in total for the benchmark at 2560x1664, of which 537 MB is graphics.
- CPU time to record a frame: median under 1 ms, 99th percentile under 1.4 ms, for 385 to 506 draws
  and 3.2 to 3.5 million triangles submitted.
- Without MSAA, the 1080p chase view takes 6.7 ms on AC and 8.1 ms in Low Power Mode.
- Sharing the frame with Skia and drawing the 2D scene on top, without waiting for a display, takes
  9.4 ms a frame at 2560x1664 on AC and 17.9 ms in Low Power Mode (medians of three-frame averages).
- A NativeAOT build runs and its image is byte-identical to the normal build. iOS requires
  ahead-of-time compilation, so this matters, but it was tested on macOS only.

### Distance from the origin

Positions are kept relative to a content origin in 32 bits, with that origin and the camera in 64 bits.
This removes the usual fault when the whole scene is far from the world's zero point. The pictures show
the scene 5,000 km out: on the left as built, on the right with ordinary 32-bit world coordinates.

![The scene 5,000 km from zero](graphics-3d/precision.jpg)

It does not by itself give a large world, because content far from its own origin still loses precision.
Repeating the vertex shader's arithmetic in 32 and 64 bits for points on the car gives this error at
1920x1080, with the camera about 6 m away:

| Car and camera from the content origin | Worst error | RMS error |
|---|---|---|
| 4 km | 0.05 px | 0.02 px |
| 20 km | 0.67 px | 0.29 px |
| 100 km | 2.9 px | 1.3 px |
| 1,000 km | 20 px | 8.6 px |

One origin is therefore enough for a map up to about 20 km across from its centre. Anything larger needs
an origin per tile, which is tier 2 work. An earlier version of this section compared pictures while
moving the origin and camera together. That could not have shown a difference and has been removed.

### On a phone

The renderer was also run on a Galaxy S24 Ultra (Adreno 750, Vulkan) as a plain Android app, using
Dawn's October 2026 Android release from its GitHub page. Results from one short run at the phone's
2340x1080, desktop quality and 4x MSAA: 19.5 ms median and 41 ms at the 95th percentile between frames,
the battery at 25 C. That is about 50 fps and visibly uneven, so phones need lower quality levels. Android's
power saving mode was most likely on, as in the later tests.

### Which phones

**3D is proven on one strong phone and on no other.** That phone is a Galaxy S24 Ultra (Adreno 750, Android 17),
with Android's [power saving mode on](23-3d-on-android.md#verdict), which held its processor at 70 to 79 % of its top speed.

| | One strong phone | An older or cheaper phone |
|---|---|---|
| Dawn starts and draws | Yes | Not run |
| 3D with the engine's 2D layer on top, [on the same tick](23-3d-on-android.md) | Yes | Not run |
| Touch, rotation, leaving, locking, a forced loss of the GPU | 20 times each | Not run |
| Sound, and a host with Avalonia | [Not tested](23-3d-on-android.md#not-tested) | Not run |
| A frame full of 3D, on battery at 37 C | [Yes, with 2D at half size](23-3d-on-android.md#proof-c-a-full-frame-on-a-warm-phone-without-a-charger), in one count of 40 seconds. At full size 28 % of pictures were late | Not run |
| Heat and battery | 37.1 C at most in 16 minutes, 12 % of a battery an hour for an ordinary scene | Not run |
| The [vector fault](#vector-arithmetic-on-android) | Known, with rules against it | Not run |

No Adreno 640 class phone (2019), no phone with a Mali chip of any age and no Samsung Xclipse chip has run it. The binding and
Dawn being right on one driver says little about another, because phone drivers differ in what they offer and in their faults.
Public guidance leaves room for hope and no more: the WebGPU group's
[notes on hardware](https://github.com/gpuweb/gpuweb/wiki/System-Requirements) name Adreno 500 and newer and say no minimum
is chosen for Mali. Chrome first turned WebGPU on for
[Adreno and Mali with Android 12](https://groups.google.com/a/chromium.org/g/blink-dev/c/YFWuDlCKTP4) or newer.

What follows from that:

1. **On Android, 3D is offered as experimental** until a weaker phone has passed. No list of supported phones and no promised
   frame rate, except for the phone that was measured.
2. **A check at the start, before the first 3D screen.** None of it exists yet:
   - Is there a Vulkan 1.1 device with the features and limits the renderer needs? It needs neither compute shaders nor storage
     buffers.
   - Can the 2D layer be shared with the GPU? If not, it is [copied at half size](23-3d-on-android.md#which-phones-can-share-a-picture).
   - Does a small hidden picture come out right when it is read back? This finds drivers that promise and draw wrongly.
   - How long do a few heavy frames take? That picks the quality level, or says that the phone is too slow.
3. **A clear message where it fails**, with the reason in the log: "This phone's graphics chip cannot show this game." The game
   closes or goes on without 3D. It never shows a black screen and never crashes. The game's author can test this with a setting
   that makes the check fail.
4. **2D games are not affected.** They do not load the 3D package.
5. [The plan's steps](22-3d-package-and-mcp.md#5-plan) for the Android host and for quality levels wait for a weaker phone. The budgets for "low" stay guesses.

Ways to get the proof later without that phone. Prices were read on 30 December 2026. Nothing was signed up for, and whether a
catalogue has a phone of the right kind can mostly be seen only with an account.

| Way | Cost | What it can show | What it sends out |
|---|---|---|---|
| A used phone, such as a Galaxy S10 or A52 or a Pixel 6a | About CA$130 to 200 ([S10](https://www.bestmobilecanada.com/en/products/samsung-galaxy-s10), [A52](https://www.bestmobilecanada.com/en/products/samsung-galaxy-a52), [6a](https://www.flipifyapp.com/ca/price-tracker/google-pixel-6a)), once | Everything, heat and battery too, and every later release. Check the chip first: it differs by region, and a Pixel 6a has a Mali | Nothing |
| [Android Device Streaming](https://developer.android.com/studio/run/android-device-streaming), from Google with labs of Samsung, Xiaomi and others | [30 minutes a month free, then US$0.15 a minute](https://firebase.google.com/docs/test-lab/usage-quotas-pricing) | Starting, correct pictures, touch and frame times through `adb`, so our scripts should run. Not heat or battery | The app, what it logs and shows, a Google account and a Firebase project. The phone is wiped afterwards |
| [Firebase Test Lab](https://firebase.google.com/docs/test-lab/usage-quotas-pricing) | 5 runs a day free. On the paid plan 30 minutes a day free, then US$5 an hour | Starting, pictures and logs on many models in one go. No live `adb`, so the app must test itself | The same. What it keeps, and how long, was not found |
| [Samsung's Remote Test Lab](https://developer.samsung.com/remote-test-lab) | Free for members, [20 credits a day](https://developer.samsung.com/remotetestlab/docs/2/faq) of 15 minutes each | Samsung phones only, by hand or with development tools. It shows off new models, so an old one may be missing | The app and a Samsung account. What stays on the phone was not found |
| [AWS Device Farm](https://aws.amazon.com/device-farm/faqs/) | 1,000 minutes free once, then US$0.17 a minute | Like the first two services | The app, kept 30 days, logs and video, kept 400 days unless deleted, and an AWS account |
| Volunteers who run the test app and send its log | Free | Many chips, no control. The app needs the check above and a log a person can read before sending | The app goes to them. Their phone model and log come back, so ask only for that |

The app holds only this repository's public code and models, so what leaves is mainly an account's identity. A used phone is
the best proof for the money, because heat and battery cannot be judged on a phone in a rack. Device Streaming is the
quickest first answer to whether Dawn starts at all.

An emulator is no substitute: it draws with the computer's GPU or in software, not with a phone's driver.

### Vector arithmetic on Android

A later driving test on the same phone found that `System.Numerics` can return a wrong answer there. A
`Vector3` sits in a register with room for four numbers. Dividing one `Vector3` by another leaves 0 / 0 in
the unused place, and some later operations include it. The same code is right on macOS.

28 forms were compared with plain arithmetic on a Galaxy S24 Ultra (Android 17, .NET 10.0.10, Release
build). 9 were wrong:

| Form, where `b` and `c` are `Vector3` | On the phone |
|---|---|
| `Vector3.Dot(a, b / c)`, `Dot(b / c, a)`, `Dot(a, b / c * 2)` | NaN |
| `var q = b / c;` then `Vector3.Dot(a, q)` | NaN |
| `Vector3.Dot(a, Vector3.Min(b / c, b))` | NaN |
| `Vector3.Distance(a, b / c)`, `DistanceSquared(a, b / c)` | NaN |
| `Vector3.Normalize(b / c)` | NaN |
| `b / c == q`, for equal values | `false` |

`Length`, `Cross`, `Transform`, division by a single number and every `Vector2` form tested were right.

| Build of a minimal test app | `Vector3.Dot(a, b / c)` |
|---|---|
| Release, compiled ahead of time (the default) | NaN |
| Release, compiled on the device | NaN |
| Release, interpreter | Right |
| Release, CoreCLR runtime | Right |
| Debug | Right |
| **.NET 11.0.1, Release, the default there (CoreCLR)** | **Right** |

The first five rows are .NET 10. The last was added on 30 December 2026: the same app with only its target changed to
`net11.0-android`, built with SDK 11.0.101 and Android workload 37.2.65, on the same phone. `Vector3.Dot(a, b / c)` and
`Vector3.Dot(a, q)` with the division in a method of its own both gave 8. The other 26 forms were not repeated on it.

Only one phone was tested. The 2D engine is not affected: it has its own `Vec2` in 64 bits.

Rules for a 3D package:

1. Never divide one vector by another. Store the inverse and multiply, or work on the components. Putting
   the result in a variable first is not enough. Enforce this at build time with
   `Microsoft.CodeAnalysis.BannedApiAnalyzers`, by banning `op_Division(Vector3, Vector3)` and
   `Vector3.Divide(Vector3, Vector3)`.
2. Keep a self-test that runs the table above and a fixed physics drive, and run it on an Android device
   from a Release build before each release. A pass on a desktop or in a Debug build proves nothing here.
3. When a device finds a fault, record the state bit for bit and replay it on every platform as a test.
4. Keep the first rule on .NET 11 too, until the whole table has been run there. It costs nothing, and browsers still use
   the Mono runtime.

### Known faults in the spike

- MSAA is resolved before tone mapping, so very bright edges still look jagged.
- Shadow offsets are tuned for one field of view and picture shape.
- WebGPUSharp 0.6.0 takes one native reference too many for every object it creates, so objects made each
  frame or each time a window changes are never freed. An application must release them itself.

### Not proven

- **3D inside Avalonia on Android.** The phone run used its own full-screen surface. Sharing the frame with
  Avalonia there needs a different handle type and has not been tried.
- No iPhone, browser, Windows or Linux run, and [no older or cheaper Android phone](#which-phones).
- No sustained-heat test of this scene: every run here lasted a few minutes at most.
- Avalonia on macOS cannot start at all while the display is asleep, so automated tests of the window
  need the offscreen path (`compose` mode).

## Options

| | Own renderer on WebGPU | Own on Vulkan or Metal | Filament | Stride 4.4 | Godot 4.8 |
|---|---|---|---|---|---|
| Windows, macOS, Linux | Yes | Vulkan yes, Metal Apple only | Yes | Yes | Yes |
| iOS and Android | Yes, native library needed | Yes | Yes | Yes | C# support is experimental |
| Browser | Yes, separate binding | No | WebGL 2 | Not listed | Not for C# |
| .NET 10, AOT | Yes, tested on macOS | Yes | No .NET binding found | Yes, "NativeAOT and trimming-friendly" | .NET 10 required |
| Licence | MIT and BSD | MIT and Apache 2.0 | Apache 2.0 | MIT | MIT |
| Sharing with Avalonia | Proven on macOS | Avalonia has samples | Would need a C shim | Not examined | Through 2dog |
| Upkeep for us | Renderer, bindings | Renderer, more per platform | C shim, native builds | Engine upgrades | Engine upgrades |
| Quality ceiling | What we build | What we build | High for models, no terrain or water | High | High |

Not examined, and worth a look before tier 2: OpenGL ES 3 or WebGL 2 through Avalonia's own
[OpenGL control](https://github.com/AvaloniaUI/Avalonia/blob/12.2.2/src/Avalonia.OpenGL/Controls/OpenGlControlBase.cs),
which would reach old phones and every browser with a lower ceiling; Silk.NET's Vulkan and WebGPU
bindings; and Evergine's own engine.

Notes and sources:

- **WebGPU.** The spike uses [WebGPUSharp](https://github.com/EmilSV/WebGPUSharp) 0.6.0, which ships
  Google's Dawn for six desktop targets and supports AOT. It is a small project (45 stars), but much of
  it is generated from Dawn's API, so it can be replaced. It does not bind Dawn's shared-texture
  functions; the spike adds them. For phones,
  [Dawn's releases](https://github.com/google/dawn/releases) include Android and Apple builds with
  checksums; the Android one is a static library that must be linked once with the Android NDK.
  [wgpu-native](https://github.com/gfx-rs/wgpu-native/releases) publishes them too. For browsers on .NET 10, [Evergine's binding](https://github.com/EvergineTeam/WebGPU.NET)
  says to use its March 2026 version. [Can I use](https://caniuse.com/webgpu) lists current Chrome,
  Chrome for Android, iOS Safari and Samsung Internet as supported, desktop Safari as partial
  (macOS 26 or later), desktop Firefox as on by default only on Windows and on Apple silicon with macOS
  26 or later, and Firefox for Android as off.
- **Avalonia.** Version 12.2.2 imports
  [IOSurface and MTLSharedEvent on macOS](https://github.com/AvaloniaUI/Avalonia/blob/12.2.2/src/Avalonia.Native/Metal.cs).
  Its [iOS Metal device](https://github.com/AvaloniaUI/Avalonia/blob/12.2.2/src/iOS/Avalonia.iOS/Metal/MetalDevice.cs)
  exposes no such feature, so on iOS the 3D view would be a native layer below a transparent Avalonia
  view. Browsers would likewise use a second canvas. Neither has been tried.
- **Vulkan.** [MoltenVK](https://github.com/KhronosGroup/MoltenVK) covers iOS. Its README now
  recommends KosmicKrisp on Apple silicon Macs, so the Mac path is moving.
- **Filament.** [Google's renderer](https://github.com/google/filament) has the strongest ready-made
  material and shadow set, and is built for phones. Its feature list has no terrain, water or physical
  sky, which are the parts a simulator needs.
- **Stride.** [Version 4.4](https://doc.stride3d.net/latest/en/releasenotes/) (October 2026) is a full
  C# engine and the closest cultural fit. Its
  [editor does not run on macOS](https://doc.stride3d.net/latest/en/manual/platforms/index.html).
- **Godot.** [Version 4.8](https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/index.html)
  is the most widely used of these. Large worlds need
  [a custom double-precision build](https://docs.godotengine.org/en/stable/tutorials/physics/large_world_coordinates.html).
  [2dog](https://github.com/outfox/2dog) packages Godot for .NET with an Avalonia control, a browser
  target and double-precision packages. It is MIT licensed, but nearly all commits are one person's, it
  uses a modified Godot, and its docs say
  [physical iOS devices have not been tested](https://github.com/outfox/2dog/blob/main/docs/content/hosts/ios.md).

Stride, Godot and 2dog were assessed from documentation and package contents only. Trying one means
installing another game engine, which was left for a decision.

## Phones: estimates only

Apart from the one phone above, none was measured for this table. It scales from 3DMark Wild Life
Extreme results: about 9,100 for the
[M4](https://www.notebookcheck.net/Apple-M4-10-core-GPU-Benchmarks-and-Specs.835807.0.html), 5,304 for the
[iPhone 17 Pro](https://benchmarks.ul.com/en-sc/hardware/phone/Apple+iPhone+17+Pro+review), 4,489 for a
[Snapdragon 8 Gen 3 phone](https://benchmarks.ul.com/hardware/phone/Samsung+Galaxy+S24+Ultra+review) with
59 % stability, and 874 for a [Snapdragon 855 phone](https://benchmarks.ul.com/hardware/phone/Samsung+Galaxy+S10+(SDM855)+review).
The M4 figure is from the Unlimited variant, so the ratios are rough.

| Phone class | Tier 1 | Tier 2 | Tier 3 |
|---|---|---|---|
| 2025 flagship | 60 fps | 60 fps at reduced resolution and vegetation, 30 fps when hot | Cut-down scenes at 30 fps |
| 2024 flagship | 60 fps | 30 fps sustained; 60 fps in short bursts | No |
| 2019 flagship | 30 fps, simple scenes | No | No |
| Phone browser | 30 to 60 fps, small scenes | Not advised | No |

## Main risks

1. **Phones.** [One Android phone](#which-phones) has run the renderer. Composition with Avalonia, iOS, other Android GPUs
   and their driver faults are untested. This is the first thing tier 1 should do. The runtime can also
   compute differently there: see [Vector arithmetic on Android](#vector-arithmetic-on-android).
2. **Upkeep.** A renderer needs care with every OS, driver, Dawn and Avalonia release. Pin versions
   and keep rendered-image tests.
3. **Two native libraries.** Dawn and wgpu-native share a C API but differ in extensions, and browser
   bindings are tied to .NET's Emscripten version.
4. **Scope.** Good first pictures come early. Tools, content and performance on weak devices do not.
5. **Heat.** The M4 has no fan and neither do phones. Budgets need sustained tests.

## Decisions needed

1. Extend this engine to tier 1, or use an existing engine for 3D games? Default: extend to tier 1.
2. Which platforms must 3D reach first? Default: macOS and one phone platform, then the browser.
3. May Stride and Godot (through 2dog) be installed for a short comparison before tier 2? Default: yes,
   before any tier 2 work.
4. Is there a specific simulator in mind? A named product would replace this document's general tiers.

## Running the spike

```bash
spikes/graphics-3d/fetch-assets.sh
dotnet run -c Release --project spikes/graphics-3d -- window
```

Other modes: `shot`, `bench`, `precision`, `share`, `compose` and `record`. Tested on macOS on Apple
silicon only; surface sharing is written for Metal.

The car is [Toy Car](https://github.com/KhronosGroup/glTF-Sample-Assets/tree/main/Models/ToyCar) from the
Khronos sample assets, CC0 1.0, by Guido Odendahl and Eric Chadwick. It is downloaded by the script, not
stored here. The tone curve is Stephen Hill's ACES fit from
[Baking Lab](https://github.com/TheRealMJP/BakingLab), MIT. Dawn is BSD 3-Clause and brings its own
third-party notices, which an app must ship. The sky follows Hillaire,
[A Scalable and Production Ready Sky and Atmosphere Rendering Technique](https://diglib.eg.org/handle/10.1111/cgf14050).
All terrain, trees, grass, water and clouds are generated by the spike's own shaders and code.
