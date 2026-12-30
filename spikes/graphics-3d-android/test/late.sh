#!/bin/bash
# late.sh NAME "label:order order|label:order ..." SECONDS
# Counts late pictures under each setting: by the app, and by Android's compositor with
#   adb shell dumpsys SurfaceFlinger --timestats -clear    before, and
#   adb shell dumpsys SurfaceFlinger --timestats -dump     after.
# Only the part of the dump about this app is kept.
. "$(dirname "$0")/phone.sh"; begin; L=$OUT/late-$1.txt; : > "$L"
IFS='|' read -ra sets <<< "$2"
for set in "${sets[@]}"; do for o in ${set#*:}; do order "$o"; sleep 0.6; done; late "${set%%:*}" "$3"; done
echo "== the app's own step times" >> "$L"; log | grep -E "DO |STEPS|FAULT" >> "$L"
