#!/usr/bin/env bash
# Usage: open-published-editor.sh <folder> <picture.png>
# Opens a published editor on a screen that exists only in memory, as somebody who has never used
# it, and takes a picture. Needs xvfb, x11-utils and imagemagick.
set -euo pipefail

if [ -z "${DISPLAY_IS_VIRTUAL:-}" ]; then
  DISPLAY_IS_VIRTUAL=1 exec xvfb-run -a -s "-screen 0 1440x900x24" "$0" "$@"
fi

home=$(mktemp -d)
log=$home/output.txt
mkdir -p "$home/.config" "$home/.local/share"
HOME=$home XDG_CONFIG_HOME=$home/.config XDG_DATA_HOME=$home/.local/share "$1/GameEngine.Editor.Desktop" > "$log" 2>&1 &
editor=$!
trap 'kill $editor 2>/dev/null || true' EXIT

for _ in $(seq 1 60); do
  if ! kill -0 $editor 2>/dev/null; then echo "The editor closed by itself:" >&2; cat "$log" >&2; exit 1; fi
  if xwininfo -root -tree | grep -q '"GameEngine"'; then break; fi
  sleep 1
done
xwininfo -root -tree | grep '"GameEngine"' || { echo "No window after a minute" >&2; cat "$log" >&2; exit 1; }

sleep 8
kill -0 $editor || { echo "The editor closed after its window opened:" >&2; cat "$log" >&2; exit 1; }
import -window root "$2"
colours=$(identify -format %k "$2")
if [ "$colours" -lt 200 ]; then echo "The window is empty: $colours colours" >&2; exit 1; fi
# The screen in memory has no graphics chip, so the editor has to have found that out and said so.
if ! grep "Drawing on the processor" "$log"; then echo "It does not say how it draws:" >&2; cat "$log" >&2; exit 1; fi
echo "The window opens and is drawn ($colours colours)"
