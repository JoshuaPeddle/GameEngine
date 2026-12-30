#!/bin/bash
# late.sh NAME "label:order order|label:order ..." SECONDS
# Counts late pictures under each setting: by the app, and by Android's compositor with
#   adb shell dumpsys SurfaceFlinger --timestats -clear    before, and
#   adb shell dumpsys SurfaceFlinger --timestats -dump     after.
# Only the part of the dump about this app is kept.
. "$(dirname "$0")/phone.sh"; begin; L=$OUT/late-$1.txt; : > "$L"
IFS='|' read -ra sets <<< "$2"
for set in "${sets[@]}"; do
  front || { echo "the app is not in front" | tee -a "$L"; break; }
  t=$(heat); [ "$t" -lt 420 ] || { echo "too hot: $t" | tee -a "$L"; break; }
  for o in ${set#*:}; do order "$o"; sleep 0.6; done; sleep 4
  phone shell dumpsys SurfaceFlinger --timestats -clear > /dev/null; order zero; sleep "$3"; order count; sleep 1
  echo "== ${set%%:*}, battery $t tenths C" >> "$L"; log | grep TOTAL | tail -1 >> "$L"
  phone shell dumpsys SurfaceFlinger --timestats -dump | python3 "$HERE/shown.py" >> "$L"
done
echo "== the app's own step times" >> "$L"; log | grep -E "DO |STEPS|FAULT" >> "$L"
grep -E "^==|TOTAL|screen:" "$L" | cut -c1-300
