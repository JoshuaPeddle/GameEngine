#!/bin/bash
# ten.sh NAME MINUTES "orders": the same settings for a long time
. "$(dirname "$0")/phone.sh"; begin; L=$OUT/ten-$1.txt; : > "$L"
for o in $3; do order "$o"; sleep 1; done
sample() { echo "$(($(phone shell date +%s | tr -d '\r') - SINCE)) s, battery $(heat) tenths C, $(phone shell dumpsys battery | tr -d '\r' | awk '/^  Charge counter/{c=$3} /^  level/{l=$2} /powered: true/{p=1} END{print "charge " c " uAh, level " l ", charger " (p?"yes":"no")}'), thermal status $(phone shell dumpsys thermalservice | tr -d '\r' | awk '/Thermal Status/{print $3; exit}')$1" | tee -a "$L"; }
sample ", memory $(memory) MB"; phone shell dumpsys SurfaceFlinger --timestats -clear > /dev/null; order zero
for i in $(seq 1 $(($2 * 2))); do
  sleep 28; front || { echo "the app is not in front" | tee -a "$L"; break; }
  m=""; [ $((i % 4)) = 0 ] && m=", memory $(memory) MB"; sample "$m"; [ "$(heat)" -lt 420 ] || { echo "too hot" | tee -a "$L"; break; }
done
order count; sleep 1; phone shell dumpsys SurfaceFlinger --timestats -dump | python3 "$HERE/shown.py" | tee -a "$L"; log >> "$L"; grep -E "TOTAL|FAULT" "$L" | cut -c1-300
