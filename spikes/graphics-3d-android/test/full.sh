#!/bin/bash
# full.sh NAME THINGS: 17 minutes without a charger. THINGS comes from fill.sh, about four fifths of what fills a frame.
# 1. a full frame under a heavy 2D layer for 7 minutes, 2. late pictures by 2D size while warm, 3. the ordinary scene for 5 minutes
# TRIAL=1 runs everything in short form, with a charger allowed.
. "$(dirname "$0")/phone.sh"; begin; L=$OUT/full-$1.txt; : > "$L"
[ "$(charger)" = 0 ] || [ -n "$TRIAL" ] || { echo "the charger is connected"; exit 6; }
minutes=${TRIAL:+1}
drain() { # LABEL MINUTES
  local c0 t0 c1 t1; c0=$(charge); t0=$(date +%s)
  for i in $(seq 1 $(($2 * 2))); do
    sleep 28; front || { echo "the app is not in front" | tee -a "$L"; exit 5; }
    [ "$(charger)" = 0 ] || [ -n "$TRIAL" ] || echo "the charger was connected again" | tee -a "$L"
    echo "$1: $(($(date +%s) - t0)) s, battery $(heat) tenths C, charge $(charge) uAh, thermal status $(phone shell dumpsys thermalservice | tr -d '\r' | awk '/Thermal Status/{print $3; exit}')" >> "$L"
    [ "$(heat)" -lt 420 ] || { echo "too hot" | tee -a "$L"; break; }
  done
  c1=$(charge); t1=$(date +%s); full=$(phone shell dumpsys battery | tr -d '\r' | awk '/^  level/{print $2}')
  awk -v a="$c0" -v b="$c1" -v s=$((t1 - t0)) -v l="$full" -v n="$1" 'BEGIN{h=(a-b)/1000*3600/s; whole=b/1000/(l/100); printf "== %s: %.0f mA, %.1f %% of a full battery an hour, over %d s\n", n, h, 100*h/whole, s}' | tee -a "$L"
}
order more="$2"; sleep 1; order heavy=1; sleep 2; echo "== memory $(memory) MB, power saving $(saving)" | tee -a "$L"
drain "full frame, heavy 2D" "${minutes:-7}"
S=${TRIAL:+15}; S=${S:-40}
late "warm, 2D at full size" "$S"
order layer=0.75; late "warm, 2D at three quarters" "$S"
order layer=0.5; late "warm, 2D at half size" "$S"
order skip=1; order layer=1; order calm=1; late "warm, full size, 2D changing once a second" "$S"
order 2d=0; late "warm, without 2D" "$S"
order 2d=1; order skip=0; order calm=0; order heavy=0; sleep 1; order less; sleep 2
drain "ordinary scene" "${minutes:-5}"
log | grep -E "DO |FRAMES|STEPS|FAULT" >> "$L"
