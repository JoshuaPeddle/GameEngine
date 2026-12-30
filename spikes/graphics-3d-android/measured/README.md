# Raw output of the phone tests

One Galaxy S24 Ultra, Android 17, 30 December 2026, screen at 2340x1080 and 60 Hz. The scripts are in [`../test`](../test).

| File | What | Made with |
|---|---|---|
| `late-frames-1.txt`, `late-frames-2.txt` | Late pictures under each setting. `TOTAL` is the app's own count, `screen` is Android's | `test/late.sh` |
| `ten-minutes.txt` | Eleven minutes: heat, memory, both counts, step times every 10 s | `test/ten.sh` |
| `endurance.txt` | Touch, pause, rotation, leaving, device loss | an earlier form of `test/endure.sh`, 10 times each |
| `2d-cost.txt` | Step times of the ways to bring 2D to the GPU | orders sent by hand |

Android's count comes from two commands, before and after a run:

```bash
adb shell dumpsys SurfaceFlinger --timestats -clear
adb shell dumpsys SurfaceFlinger --timestats -dump
```

The dump covers every app on the phone, so only the part about this one is kept. For the runs in `late-frames-1.txt` and
`late-frames-2.txt` only the count was kept and not the histogram behind it. `test/late.sh` now keeps both. The log of the
very first run, with the plain WebGPU upload at 8.5 ms, was overwritten. `late-frames-2.txt` repeats that way as "copied".
