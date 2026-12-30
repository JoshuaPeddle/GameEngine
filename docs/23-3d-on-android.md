# 3D with the 2D layer on top, on a phone

Step 1 of [the 3D plan](22-3d-package-and-mcp.md#5-plan): one Android app that shows a 3D world with the
engine's ordinary 2D drawing over it. The code is in [`spikes/graphics-3d-android`](../spikes/graphics-3d-android).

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
