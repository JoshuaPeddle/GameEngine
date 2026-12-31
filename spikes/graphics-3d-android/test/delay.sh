#!/bin/bash
# delay.sh NAME: from a touch to the picture on the screen that first shows it, with 2D started early, late, and without 2D.
# The times on the screen come from: adb shell dumpsys SurfaceFlinger --latency LAYER
. "$(dirname "$0")/phone.sh"; begin; L=$OUT/delay-$1.txt; : > "$L"
layer=$(phone shell dumpsys SurfaceFlinger --list | tr -d '\r' | grep "SurfaceView.*$APP.*BLAST" | sed -E 's/^RequestedLayerState\{//; s/ parentId.*//' | head -1); echo "layer $layer"
for mode in "early=1" "early=0" "early=1 2d=0"; do
  for o in $mode; do order "$o"; sleep 0.6; done; sleep 2; echo "== $mode" >> "$L"
  # In one command, because the compositor remembers only the last 128 pictures, about two seconds.
  for i in $(seq 1 25); do
    phone shell "input tap $((700 + i * 20)) $((620 + i % 7 * 11)); sleep 0.$((3 + i % 4))$i; dumpsys SurfaceFlinger --latency '$layer'" | tr -d '\r' | sed 's/^/L /' > "$OUT/.rows"
    sleep 0.4; log | grep TOUCH | tail -1 >> "$L"; cat "$OUT/.rows" >> "$L"
  done
done
rm -f "$OUT/.rows"; python3 "$HERE/delayed.py" "$L"
