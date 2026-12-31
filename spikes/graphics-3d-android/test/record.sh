#!/bin/bash
# record.sh NAME: records the screen for 20 s and checks that every frame shows the same tick at the top of 2D, at its bottom and in 3D
. "$(dirname "$0")/phone.sh"; begin; L=$OUT/record-$1.txt
order marks; sleep 1; front || exit 5
phone shell screenrecord --bit-rate 24000000 --time-limit 20 /data/local/tmp/proof3d.mp4; front && phone pull /data/local/tmp/proof3d.mp4 "$OUT/record-$1.mp4" > /dev/null; phone shell rm -f /data/local/tmp/proof3d.mp4
log > "$L"; python3 "$HERE/marks.py" "$OUT/record-$1.mp4" "$L" 2>/dev/null | tee -a "$L"
