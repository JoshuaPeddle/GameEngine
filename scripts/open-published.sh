#!/usr/bin/env bash
# Usage: open-published.sh <program> <window title> <picture.png>
# Opens a published program on a screen that exists only in memory, as somebody who has never used
# it, and takes a picture. Needs xvfb, x11-utils and imagemagick.
set -euo pipefail

if [ -z "${DISPLAY_IS_VIRTUAL:-}" ]; then
  DISPLAY_IS_VIRTUAL=1 exec xvfb-run -a -s "-screen 0 1440x900x24" "$0" "$@"
fi

home=$(mktemp -d)
log=$home/output.txt
mkdir -p "$home/.config" "$home/.local/share"
HOME=$home XDG_CONFIG_HOME=$home/.config XDG_DATA_HOME=$home/.local/share "$1" > "$log" 2>&1 &
program=$!
trap 'kill $program 2>/dev/null || true' EXIT

for _ in $(seq 1 60); do
  if ! kill -0 $program 2>/dev/null; then echo "The program closed by itself:" >&2; cat "$log" >&2; exit 1; fi
  if xwininfo -root -tree | grep -qF "\"$2\""; then break; fi
  sleep 1
done
xwininfo -root -tree | grep -F "\"$2\"" || { echo "No window after a minute" >&2; cat "$log" >&2; exit 1; }

sleep 8
kill -0 $program || { echo "The program closed after its window opened:" >&2; cat "$log" >&2; exit 1; }
import -window root "$3"
colours=$(identify -format %k "$3")
# An empty window has a handful. The simplest one checked here has about 185.
if [ "$colours" -lt 100 ]; then echo "The window is empty: $colours colours" >&2; exit 1; fi
# The screen in memory has no graphics chip, so the program has to have found that out and said so.
if ! grep "Drawing on the processor" "$log"; then echo "It does not say how it draws:" >&2; cat "$log" >&2; exit 1; fi
echo "The window opens and is drawn ($colours colours)"
