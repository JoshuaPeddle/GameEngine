#!/usr/bin/env bash
# Usage: check-published-editor.sh <folder> <platform>
# The library that draws everything has to be there for that platform, and so have the engine
# packages that new games and the samples are made from, all of one version. Every worker program is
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
packages=("$1"/engine-packages/GameEngine.*.nupkg)
templates=("$1"/engine-packages/GameEngine.Templates.*.nupkg)
version=$(basename "${templates[0]:-none}" .nupkg); version=${version#GameEngine.Templates.}
same=("$1"/engine-packages/GameEngine.*."$version".nupkg)
if [ ${#packages[@]} -ne 5 ] || [ ${#templates[@]} -ne 1 ] || [ ${#same[@]} -ne 5 ]; then
  echo "Expected five engine packages of one version in $1/engine-packages, found: ${packages[*]##*/}" >&2
  exit 1
fi
echo "Engine $version is there for new games"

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
