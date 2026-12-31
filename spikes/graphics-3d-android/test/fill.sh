#!/bin/bash
# fill.sh NAME [STEP] [MOST]: adds things without a 2D layer until pictures come late, to learn how much 3D fills a frame
. "$(dirname "$0")/phone.sh"; begin; L=$OUT/fill-$1.txt; : > "$L"; step=${2:-2000}; n=0
order 2d=0; sleep 1
while [ $n -le "${3:-40000}" ]; do
  late "$n more things, no 2D" 12
  tail -8 "$L" | grep -oE "screen: .*" | tail -1 | grep -qE ", 0 more" || { slow=$((slow + 1)); [ $slow -ge 2 ] && break; }
  order more="$step"; n=$((n + step))
done
log | grep -E "FRAMES" | sed -E 's/.*(interval.*triangles, [0-9]+ draws).*/\1/' >> "$L"
