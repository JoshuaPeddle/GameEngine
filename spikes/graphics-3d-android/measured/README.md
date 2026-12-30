# Raw output of the phone tests

One Galaxy S24 Ultra, Android 17, 30 December 2026, screen at 2340x1080 and 60 Hz. **Android's power saving mode was on in all of them**
(`adb shell settings get global low_power` gives 1). The scripts are in [`../test`](../test).

| File | What | Made with |
|---|---|---|
| `late-frames-1.txt`, `late-frames-2.txt` | Late pictures under each setting. `TOTAL` is the app's own count, `screen` is Android's | `test/late.sh` |
| `ten-minutes.txt` | Eleven minutes: heat, memory, both counts, step times every 10 s | `test/ten.sh` |
| `endurance.txt` | Touch, pause, rotation, leaving, device loss, before the last changes | an earlier form of `test/endure.sh`, 10 times each |
| `endurance-final.txt`, `recording-final.txt` | The same with locking and other faults, 20 times, and the recording, on the final build | `test/endure.sh`, `test/record.sh` |
| `endurance-leak.txt` | The try before it, which failed on memory. The beginning of its log is lost | `test/endure.sh` |
| `touch-delay.txt` | From a touch to the screen | `test/delay.sh` |
| `filling-a-frame.txt` | How many things fill a frame without 2D | `test/fill.sh` |
| `full-frame-on-battery.txt` | Proof c: 16 minutes without a charger, heat, battery and late pictures by 2D size. The note at its top was added later | `test/full.sh`, 21,000 things |
| `net11.txt` | The vector check and a minute of 3D on .NET 11 | by hand |
| `2d-cost.txt` | Step times of the ways to bring 2D to the GPU | orders sent by hand |

Android's count comes from two commands, before and after a run:

```bash
adb shell dumpsys SurfaceFlinger --timestats -clear
adb shell dumpsys SurfaceFlinger --timestats -dump
```

The dump covers every app on the phone, so only the part about this one is kept. For the runs in `late-frames-1.txt` and
`late-frames-2.txt` only the count was kept and not the histogram behind it. `test/late.sh` now keeps both. The log of the
very first run, with the plain WebGPU upload at 8.5 ms, was overwritten. `late-frames-2.txt` repeats that way as "copied".
