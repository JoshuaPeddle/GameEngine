# 3D with the 2D layer on top, on a phone

Step 1 of [the 3D plan](22-3d-package-and-mcp.md#5-plan): one Android app that shows a 3D world with the
engine's ordinary 2D drawing over it. The code is in [`spikes/graphics-3d-android`](../spikes/graphics-3d-android).

## Verdict

**The two layers work together on one strong phone, reliably. That is not yet enough to build on.**
Three of [four proofs](#the-four-proofs) are done, one of them with a change. A weaker phone is missing, and none is at hand, so
[3D on Android can only be called experimental](18-3d-graphics.md#which-phones).

- Both layers show the same tick, touches reach the right one, and the app survives rotation, leaving, locking the screen
  and a forced loss of the GPU, 20 times each. Three faults had to be repaired for that.
- **The cost of 2D failed as designed and was met after changing the approach.** Painting the full layer takes 7 to 8 ms of
  processor time, not 2 ms. A second thread now does it while the game waits for the screen, which was not one of the
  changes allowed beforehand. The price is part of a second core, and in the slowest 1 % of frames the game's thread still
  waits 10 to 12 ms.
- **A full game must paint its 2D layer smaller or less often.** With 3D filling most of each frame on a warm phone, 28 % of
  pictures came late with a heavy 2D layer at full size, 1.8 % at three quarters and none at half size. That is one count of 40
  seconds under one kind of load, so [the size has to follow what the screen reports](#what-follows-for-the-package).

**Android's power saving mode was on for every measurement on the phone.** The phone's settings history shows it on since
21 December 2026, before the first of these tests. During proof c it held the processor at 70 to 79 % of its top speed. So frame
times may be better in the normal mode, and battery use may be higher. Neither was measured.

![The proof on the phone](graphics-3d/phone.jpg)

| | Measured | Against the limit |
|---|---|---|
| Together | The same tick in all 1,193 frames of a recording, at the top and bottom of 2D and in 3D | Met |
| Smooth | 16.6 ms at the median. The app counts 3 to 5 late frames a minute (0.1 %), Android's compositor none | Met |
| After 10 minutes | The same, but the phone stayed at 30 C | Met. For a warm phone see [proof c](#proof-c-a-full-frame-on-a-warm-phone-without-a-charger) |
| Cost of 2D, limit 2 ms | 8.5 ms as designed. 0 ms at the median on the game's thread and 7 to 8 ms on a second one after the change | **Failed as designed**, met after changing the approach |
| Touch, one finger | 40 of 40 reached the right layer, none reached both | Met |
| Interruptions | 20 of 20 pauses, rotations, returns and screen locks, with the same tick | Met after a repair |
| Device loss, forced by a test call | 20 of 20 recovered in at most 0.2 s, 17 of them inside a frame, state kept | Met after a repair |
| Memory | 279 MB before all of that, 289 MB after. 281 MB throughout the 11 minutes | Met after a repair |
| Full frame, warm phone, 2D at full size | 588 of 2,071 pictures late, 28 % | **Failed**, met at half size |
| Heat | 37.1 C and thermal status 1 at most, in 16 minutes without a charger | Met |
| Battery, power saving on | 12.1 % of a full battery an hour | Met |

Two more limits of these results:

- The app is **a bare Android activity**. The plan asked for our normal app, which uses Avalonia. That is not done, and a 3D
  game on a phone would need a host of its own with sound and lifecycle.
- The 2D layer covers the screen but is **light**: one screen of text, 20 sprites and a button. 3D leaves about half of
  each frame free. Only proof c used a heavier scene and layer.

## The four proofs

| | What | Limit, set before | State |
|---|---|---|---|
| a | Recording, touch, rotation, leaving, locking the screen and device loss on the final build | 20 of 20 each. A loss in the middle of a frame, and any other fault, must recover too | **Passed** |
| b | A second, weaker phone. Whether Dawn starts there comes first | The layers agree, nothing crashes, and at the low level at least 30 pictures a second | **Open.** No such phone at hand. [Ways to get one](18-3d-graphics.md#which-phones) |
| c | A scene that needs most of each frame under a heavy full-screen 2D layer, on a warm phone without its charger | It is known at which load and at which 2D size pictures begin to come late, and what an hour costs in battery | **Passed with a change:** 2D at half size |
| d | The binding and Dawn's Android library from the same version | Built from the same commit, and a passes with it | **Passed** |

### Proof c: what counts, written before the run

The run takes 17 minutes without the charger, on a phone that another game has just warmed. 3D is increased until it alone fills about
four fifths of what makes pictures late, which is found beforehand on the charger. The 2D layer over it blends every pixel of
the screen and has 140 sprites and 25 lines of text.

| | Pass | Fail |
|---|---|---|
| 2D over a full frame | At full size, at most 1 % of pictures late on the screen, on a phone of at least 34 C | More |
| Heat | Under 42 C, and no thermal status above 1 | Worse |
| Battery, ordinary scene | At most 25 % of a full battery an hour, the limit set at first | More |
| Battery, full frame | Reported. No limit was set at first, so none is added now | |

**Pass with a change** if full size fails and three quarters or half size stays within 1 %. That size, and the load it was measured at,
then become the package's rule. **If half size fails too**, painting 2D on the processor is not good enough for a full game, and the next
thing to try is painting it on the GPU.

If the phone does not reach 34 C, heat stays untested and the document says so.

### Proof c: a full frame on a warm phone without a charger

**Passed with a change**, with power saving on. 3D drew 2.2 million triangles. The battery was at 36.7 to 37.1 C during the counts,
which are Android's own, 40 seconds each:

| 2D layer | Late on the screen | Median between frames | Painting 2D, second thread | |
|---|---|---|---|---|
| Full size, changing in every frame | 588 of 2,071 (28 %) | 21.9 ms | 18.5 ms | Failed |
| Three quarters | 47 of 2,621 (1.8 %) | 16.7 ms | 11.1 ms | Failed |
| **Half size** | **0 of 2,659** | 16.6 ms | 6.1 ms | **Passed** |
| Full size, changing once a second | 0 of 2,669 | 16.6 ms | | Passed |
| None | 0 of 2,655 | 16.6 ms | | |

| Heat and battery | Measured | Limit |
|---|---|---|
| Battery temperature | 37.1 C at most | 42 C |
| Thermal status | 1 at most, 0 after a minute of the ordinary scene | 1 |
| An hour of the ordinary scene | 601 mA, 12.1 % of a full battery | 25 % |
| An hour of the full frame with 2D at full size | 1,147 mA, 23.3 % | None set |

- The text above, written before the run, makes the passing size the package's rule. **Half size is only where the package starts,
  not a fixed rule.** It passed once, in one count of 40 seconds, under one kind of load. See
  [what follows](#what-follows-for-the-package).
- Painting the heavy layer at full size takes longer than a whole frame, so a second thread cannot hide it. Three quarters fits on
  average and still misses. The app's own count showed no late frame there, so only Android's count can be trusted for this.
- In a trial on the charger three quarters had 0 late. It is on the edge, which is one more reason for half size.
- Whether full size passes with power saving off is not known.
- The battery gauge moves in steps of 4.9 mAh, and the ordinary scene used ten of them, so its figure is good to about a tenth.
  The full frame drew about 50 pictures a second and not 60. The screen was at brightness 72 of 255.

### What follows for the package

The size of the 2D layer is [chosen by a budget](22-3d-package-and-mcp.md#the-2d-layer-has-a-budget) and corrected by what the screen
reports, because the app's own timing did not see the late pictures. 2D that did not change is not painted again.

### Proof a: the final build, 20 times

**Passed on the third try**, on a build that names itself in the log and with the matching Dawn:

| | Result |
|---|---|
| Recording | The same tick in all 1,196 frames, at the top and bottom of 2D and in 3D |
| Touch | 40 of 40 reached the right layer, 20 each |
| Pause, rotation | 20 of 20 each, and the tick stood still in every pause |
| Leaving, locking the screen | 20 of 20 each, with the same tick |
| Device loss | 20 of 20, a picture from the new device after 0.12 to 0.2 s. 17 of them inside a frame, at five places from before 3D is recorded to after the frame is sent. **All were forced by Dawn's own test call.** A loss that comes from a real driver was never seen and is not tested |
| Other faults | 5 of 5, after 0.17 to 0.2 s. These are errors of a kind the app does not expect. It starts again up to twice in a row and then says that it stopped |
| Memory | 279 MB before, 289 MB after. The limit was 20 more |

The first two tries are worth knowing:

1. **33 MB more after 25 new devices.** Ten losses had not shown it. The binding takes two references to most of what it creates and
   gives one back, and the app had not returned the other for the adapter, the shader and the layouts. The same test
   without a phone, 120 new devices on a Linux server, grew from the 20th on by 0.9 MB for each device before the repair and by
   0.1 to 0.2 MB after it. The device itself is the one type with a single reference. The first repair released it twice, which
   Linux did not notice.
2. **The phone was running an older app.** One built with .NET 11 and signed with another key had stayed on it, the new one could
   not be installed over it, and the test did not check. The tests now stop unless the phone runs the build that was compiled last.

### Proof d: one version of Dawn

Done. Both sides come from commit `42d0e90`, and proof a ran with it. See [below](#one-version-of-dawn).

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

In the app yes, on the screen not in this scene. In the slowest 1 % of frames the game's thread waits 10 to 12 ms for the
painting, but one finished picture is always queued ahead, which covers it. Android's compositor counts when each
picture really appears. The commands and raw output are in
[`measured`](../spikes/graphics-3d-android/measured):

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

A game that uses much more of its 16.7 ms has less room to hide this. [Proof c](#proof-c-a-full-frame-on-a-warm-phone-without-a-charger) shows how much.

## From a touch to the screen

Measured 25 times each, from the time Android gives the touch to the time its compositor shows the first picture made after it:

| | Median | Range |
|---|---|---|
| 2D started before the wait for the screen, as now | **84 ms** | 77 to 94 |
| 2D started after it | 74 ms | 64 to 82 |
| Started before it, without a 2D layer | 86 ms | 75 to 93 |

The 2D layer itself adds nothing. Starting early costs 10 ms, because the game then reads its input 10 ms sooner. Most of the
rest is the queue of finished pictures. A game that needs the shortest delay can start 2D later and accept that the game's
thread waits for it, 3 to 4 ms at the median. A shorter queue was not tried.
[Which of these the package does](22-3d-package-and-mcp.md#decisions-needed) is still to be decided.

## Which phones can share a picture

- **Vulkan 1.1 is needed, and Android does not promise it.** It is
  [strongly recommended](https://source.android.com/docs/compatibility/15/android-15-cdd) for Android 10
  to 15. Only [from Android 16](https://source.android.com/docs/compatibility/16/android-16-cdd) must new 64-bit phones
  that are not low-memory ones have it. How many phones in use lack it was not looked up.
- A phone that has it, with Android 10 or later,
  [must also support](https://source.android.com/docs/compatibility/10/android-10-cdd#7_1_4_2_vulkan) importing these
  pictures into Vulkan, and fences as files. On Android 9 the import is only recommended.
- The [functions themselves](https://developer.android.com/ndk/reference/group/a-hardware-buffer) exist from Android 8.
- The app asks the driver at the start. Only one phone was tested, so all this is Android's word, not ours.

**Without it**, 2D is painted into ordinary memory and copied on the game's thread:

| | Copying, on the game's thread | Late on the screen |
|---|---|---|
| Full size, 2340x1080 | 8.4 ms | 0 of 3,708 |
| **Half size** | **0.6 ms** | 0 of 3,715 |

Text at half size is a little softer. On a weaker phone both take longer, which is not measured.

The package should need Android 10 and Vulkan 1.1, and copy at half size where sharing is missing.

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
What it saves in power was not measured.

## One version of Dawn

The binding, WebGPUSharp 0.6.0, was made from Dawn commit `42d0e90` (Chrome 155). Its Linux library is the same file, byte for
byte, as the [published build](https://github.com/EmilSV/webgpu-dawn-build/releases/tag/dawn-m155-42d0e90) of that commit. The
first phone tests used Google's Android build of a commit a few weeks newer, because Google publishes none of this one.

Of 350 definitions 8 differ between the two. **Ten feature numbers mean something else**, so asking for one feature would have
turned on another without an error. This app uses none of them, and the six numbers it writes by hand are the same in both.
[`build-dawn.sh`](../spikes/graphics-3d-android/build-dawn.sh) now builds the library from the binding's own commit, in half an
hour on two old cores. The package needs that build in its own CI, and a check that both sides name the same commit.

## Faults found by trying

1. **Rotation lost the device.** Android keeps the window when the screen turns, and a window can hold one GPU surface. The
   app now keeps the surface and changes its size.
2. **A device lost in the middle of a frame looked like a program fault.** The failing call comes back before the news of
   the loss. The app now waits a moment for that news and then recovers.
3. **Two frames of 1,196 seemed to disagree.** A tree passed in front of the camera and covered the 3D marks. The visible
   ones matched. The scene was cleared there and the test repeated, with marks at the top and bottom of the 2D layer.
4. **Each new device left 1 MB behind.** Found by 25 in a row, not by 10.
5. **The binding's private field could be read on the Mono runtime and not on CoreCLR** with the first version of the code
   that frees GPU objects. The generic form works on both.

## Not tested

- Any other phone, and Android versions other than 17.
- The phone without its power saving mode, and more than 16 minutes without a charger.
- **Sound.** The app has none, so nothing is known about sound next to this loop, or after a pause or a screen lock.
- **A host with Avalonia**, which our normal apps use, and Avalonia's controls over 3D on a phone.
- A loss of the GPU that comes from the driver. All were forced by a test call.
- Two fingers at once: `adb` sends one.
- .NET 11 with the final code. An earlier build of this app ran on it for 17 minutes: 40 touches, 20 pauses, rotations, returns
  and screen locks, and a recording of 1,200 frames, all right. It builds with nothing changed but the target, needs Java 21, and the package grows
  from 12.8 to 17.7 MB. [The vector fault is gone there](18-3d-graphics.md#vector-arithmetic-on-android) in the two forms tried.

## Running it

```bash
export ANDROID_NDK_ROOT=...
spikes/graphics-3d-android/build-dawn.sh
dotnet build -c Release spikes/graphics-3d-android
INSTALL=1 spikes/graphics-3d-android/test/record.sh mine
```

[`test`](../spikes/graphics-3d-android/test) also has `endure.sh`, `late.sh`, `ten.sh`, `delay.sh` and `full.sh`. The app takes single orders
too: `adb shell am broadcast -a proof3d.do -p dev.gameengine.proof3d --es do loss`.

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
