#!/bin/bash
# endure.sh NAME TIMES: touch, pause, rotation, leaving, locking, device loss in six places of a frame, and other faults
. "$(dirname "$0")/phone.sh"; begin; L=$OUT/endure-$1.txt; : > "$L"; N=${2:-20}
say() { echo "== $*" | tee -a "$L"; }
order collect; sleep 3; say "memory before $(memory) MB, battery $(heat) tenths C"
read -r W H < <(phone shell wm size | tail -1 | tr -d '\r' | sed -E 's/.* ([0-9]+)x([0-9]+)/\2 \1/')
# The 2D layer is 1280 by 720 of its own units, in the middle of a screen that is wider.
at() { echo $(((W * 720 - H * 1280) / 1440 + $1 * H / 720)) $(($2 * H / 720)); }
for i in $(seq 1 "$N"); do phone shell input tap $(at $((1050 + i * 8)) $((310 + i * 3))); sleep 0.4; phone shell input tap $(at $((440 + i * 12)) $((420 + i * 3))); sleep 0.4; done; say "touches done"
for i in $(seq 1 "$N"); do order pause; sleep 1; order resume; sleep 1; done; say "pauses done"
for i in $(seq 1 "$N"); do order rotate; sleep 2.5; done; sleep 2; say "rotations done"
for i in $(seq 1 "$N"); do phone shell input keyevent KEYCODE_HOME; sleep 2; open; sleep 2.5; front || { say "did not come back"; exit 5; }; done; say "leaving done"
for i in $(seq 1 "$N"); do phone shell input keyevent KEYCODE_SLEEP; sleep 2; phone shell input keyevent KEYCODE_WAKEUP; phone shell wm dismiss-keyguard; sleep 2.5; front || { say "locked screen did not open"; exit 5; }; done; say "locking done"
order collect; sleep 3; say "memory so far $(memory) MB"
for i in $(seq 1 "$N"); do p=$((i % 6)); [ $p = 0 ] && order loss || order loss=$p; sleep 3; done; say "losses done"
for i in 1 2 3 4 5; do order fail=$i; sleep 13; done; say "other faults done"
order collect; sleep 4; order collect; sleep 4; say "memory after $(memory) MB, battery $(heat) tenths C"; sleep 12; front && say "still in front"
log >> "$L"; python3 "$HERE/endured.py" "$L" "$N"
