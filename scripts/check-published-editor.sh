#!/usr/bin/env bash
# Usage: check-published-editor.sh <folder> <platform>
# The library that draws everything has to be there for that platform. Every worker program is
# started without arguments: one that starts answers with its usage and exit code 2, one with a
# file missing fails in the .NET host instead.
set -euo pipefail

case "$2" in
  linux-*) library=libSkiaSharp.so ;;
  win-*) library=libSkiaSharp.dll ;;
  osx-*) library=libSkiaSharp.dylib ;;
  *) echo "Unknown platform $2" >&2; exit 1 ;;
esac
if [ ! -f "$1/$library" ]; then
  echo "$library is missing from $1" >&2
  exit 1
fi

shopt -s nullglob
workers=("$1"/GameEngine.Editor.*Worker.dll)
if [ ${#workers[@]} -eq 0 ]; then
  echo "No worker program in $1" >&2
  exit 1
fi

for worker in "${workers[@]}"; do
  status=0
  answer=$(dotnet "$worker" 2>&1) || status=$?
  if [ "$status" -ne 2 ] || [[ "$answer" != usage:* ]]; then
    echo "$(basename "$worker") did not start (exit code $status): $answer" >&2
    exit 1
  fi
  echo "$(basename "$worker") starts"
done
