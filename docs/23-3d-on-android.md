# 3D with the 2D layer on top, on a phone

Step 1 of [the 3D plan](22-3d-package-and-mcp.md#5-plan): one Android app that shows a 3D world with the
engine's ordinary 2D drawing over it. The code is in [`spikes/graphics-3d-android`](../spikes/graphics-3d-android).

## Verdict

**It works on this phone: go on with the plan.** Both layers always belong together, nothing came late on the screen, and
the app survives rotation, leaving and the loss of the GPU. One limit written down beforehand is still open: battery use.
The 2D layer meets its limit only because a second thread paints it. That is a change to the design, and it costs part of
a second processor core.

![The proof on the phone](graphics-3d/phone.jpg)

| | Result | |
|---|---|---|
| Together | The same tick in all 1,193 frames of a recording, at the top and bottom of 2D and in 3D | Pass |
| Smooth | 16.6 ms at the median, at most 5 late frames a minute in the app (0.1 %), none on the screen | Pass |
| After 10 minutes | 39,483 pictures in 11 minutes, none late on the screen, 29.9 C, no thermal warning | Pass |
| Cost of 2D | 0 ms at the median on the frame's thread, with a second thread painting for 7 to 8 ms | Pass with a change |
| Touch | 20 of 20 reached the right layer, none reached both | Pass |
| Interruptions | 10 of 10 pauses, rotations and returns. Same tick, picture back in about 40 ms after leaving | Pass, rotation after a repair |
| Device loss | 10 of 10 recovered in under 0.2 s, game state kept | Pass after a repair |
| Memory | 280 MB before all of that and 286 MB after. No growth in 10 minutes | Pass |
| Battery | Needs the phone without its charger | Open |

Touch, interruptions, device loss and the recording ran on a build made before the last change to how the 2D pictures
are handed over. They will be repeated on the final one.

## How it works

One thread runs one loop: tick the engine, start painting 2D, wait for the screen, record 3D, add the finished 2D
picture, show both. Both layers read the same tick, so neither can be a frame behind the other.

- **The engine is unchanged.** The scene derives from its `Scene`, and its own renderer paints the 2D layer.
- **The app is a plain Android activity without Avalonia.** The plan said "in the normal app". A 3D game on a phone
  would use this small host instead, so Avalonia's controls are not available over 3D there. That was not tried.
- **2D is painted straight into memory that the GPU reads** (`AHardwareBuffer`). Four pictures take turns, and a
  fence from the GPU says when one may be painted again.

### Three ways to bring 2D to the GPU

| At 2340x1080, all of it changing | On the game's thread | On a second thread |
|---|---|---|
| Upload through WebGPU | 8.5 ms, and 1.2 ms waiting for the painting | 2 to 3 ms |
| Second thread copies into the GPU's mapped memory | 20 ms, spent waiting | 2.5 ms painting, 19 ms copying |
| **Paint into a shared picture**, started before the wait for the screen | 0 ms at the median | 7 to 8 ms painting, 1.6 ms handing over |

The second way was meant to be the cheap one. Writing to that memory ran at about 0.5 GB a second.

Milliseconds of different rows cannot be compared closely. When there is less to do, the phone lowers its clock and
every step takes longer: recording 3D took 1.6 ms in the second row and 5 ms in the third. The shared
picture also saves memory: 233 MB for the whole app in place of 304 MB.

## Does the 2D layer make frames late?

Not on the screen. In the slowest 1 % of frames the game's thread waits 10 to 12 ms for the painting, but one finished
picture is always queued ahead, which covers it. Android's compositor counts when each picture really appears:

| One minute each | Late on the screen | Late in the app |
|---|---|---|
| With 2D, all of it changing, three times | 0 of 11,134 | 5, 4 and 3 a minute |
| 2D changing once a second, painted only then | 0 of 3,720 | 0 |
| 2D at half size | 0 of 3,706 | 3 |
| Without 2D, twice | 0 of 7,432 | 0 |

"Late in the app" means more than 25 ms, one and a half screen intervals, between two pictures handed over.

Skipping the painting when nothing in 2D changed removes even those, and most games change 2D rarely. It belongs in
the package. Showing the last 2D picture when a new one is not ready was considered as a last resort and dropped: it
is not needed, and it would give up the agreement between the layers.

A game that uses much more of its 16.7 ms has less room to hide this. A test scene with a full frame is part of step 6.

## Which phones can share a picture

- The [functions exist from Android 8](https://developer.android.com/ndk/reference/group/a-hardware-buffer), and the
  test for support from Android 10.
- **From Android 10, every phone that has Vulkan 1.1
  [must support this](https://source.android.com/docs/compatibility/10/android-10-cdd#7_1_4_2_vulkan)**: the
  import of these pictures into Vulkan, and fences as files. On Android 9 the import is only recommended.
- The app asks the driver at the start. Only one phone was tested, so the rule is Android's word, not ours.

**Without it**, 2D is painted into ordinary memory and copied on the game's thread:

| | Copying, on the game's thread | Late on the screen |
|---|---|---|
| Full size, 2340x1080 | 8.4 ms | 0 of 3,708 |
| **Half size** | **0.6 ms** | 0 of 3,715 |

Text at half size is a little softer. On a weaker phone both take longer, which is not measured.

The package should therefore need Android 10 and Vulkan 1.1, and copy at half size where sharing is missing.

## Ten minutes

Eleven minutes at full resolution, with all of the 2D layer changing in every frame:

| | Start | End |
|---|---|---|
| Median and slowest 1 % between frames | 16.6 and 20.1 ms | 16.7 and 19.1 ms |
| Battery temperature | 30.6 C | 29.9 C |
| Memory | 281 MB | 281 MB |
| Late on the screen | | 0 of 39,483 |

The phone did not get warm, so this says nothing about a warm one. It was connected to a charger that was not
charging. Drawing 3D at 0.75 or 0.6 of the resolution changed no frame time, because the screen's 60 Hz is the limit.
What it saves in power is part of the battery test.

## Faults found by trying

1. **Rotation lost the device.** Android keeps the window when the screen turns, and a window can hold one GPU surface. The
   app now keeps the surface and changes its size.
2. **A device lost in the middle of a frame looked like a program fault.** The failing call comes back before the news of
   the loss. The app now waits a moment for that news and then recovers.
3. **Two frames of 1,196 seemed to disagree.** A tree passed in front of the camera and covered the 3D marks. The visible
   ones matched. The scene was cleared there and the test repeated, with marks at the top and bottom of the 2D layer.
4. **The binding's private field could be read on the Mono runtime and not on CoreCLR** with the first version of the code
   that frees GPU objects. The generic form works on both.

## Not tested

- Any other phone, weaker GPUs above all, and Android versions other than 17.
- Two fingers at once: `adb` sends one.
- Battery use without a charger, and a phone that is warm.
- A scene that needs most of the frame.
- .NET 11. Its tools for Android did not fit on the disk of the build machine.

## Running it

```bash
export ANDROID_NDK_ROOT=...
spikes/graphics-3d-android/fetch-dawn.sh
dotnet build -c Release spikes/graphics-3d-android
adb shell am broadcast -a proof3d.do -p dev.gameengine.proof3d --es do loss
```

Other orders: `rotate`, `pause`, `resume`, `marks`, `scale=0.75`, `layer=0.5`, `2d=0`, `skip=1`, `calm=1`, `shared=0`, `early=0`,
`zero` and `count`.

## What counts, written before the first measurement

Phone: Galaxy S24 Ultra at its set resolution of 2340x1080 and 60 Hz. The scene has a sun with shadows, lamps, haze,
4x multisampling and at least 200,000 triangles. The 2D layer covers the screen and has text, 20 moving
sprites, a button and a ring that follows a 3D ball.

| | Pass | Fail |
|---|---|---|
| Together | The 2D and the 3D part carry the number of the tick that made them. In a recording of the screen, every frame that can be read shows the same number twice, at least 600 frames | Any frame with two numbers |
| Smooth | Median 16.7 ms between frames, and at most 1 % of frames late by a refresh or more, over 60 s | More |
| After 10 minutes | The same numbers, battery below 42 C, no thermal warning above "light" | Worse |
| Cost of 2D | At most 2 ms a frame on the frame's thread, at the median, when all of it changes | More |
| Touch | 20 of 20 touches reach the right layer, and none reaches both | Any miss |
| Interruptions | 10 times each: pause, rotate, leave and return. No crash, the game carries on where it was, a picture within 1 s | Any failure |
| Device loss | 10 forced losses, each recovered within 2 s with the game's state kept | Any failure |
| Memory | After all of that, within 20 MB of where it was. Over 10 minutes, less than 1 MB a minute | More |
| Battery | At most 25 % an hour without a charger | More |

**Pass with a change** if the frame times are met only at a render scale of 0.75 or below, or the 2D cost only with a
smaller 2D picture or by repainting only what changed. The design then takes that change.

**Stop and choose again** if, after one session of repairs, any of these is true:

- the two layers still show different ticks,
- frames are late more than 1 % of the time even at a render scale of 0.6,
- the 2D layer costs the frame's thread more than 6 ms with every saving in place,
- the app crashes, cannot recover the device, or grows by more than 5 MB a minute without an explanation.

The next choice would be a transparent 2D surface above a separate 3D one.
