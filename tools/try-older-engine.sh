#!/bin/bash
# Plays a game whose engine really is older: made from the source of a commit of that time, with its
# own template, and played by the tool given. It goes into a new folder, which stays there.
# usage: tools/try-older-engine.sh <the tool's program> <commit> <new folder>
set -euo pipefail
tool=$(cd "$(dirname "$1")" && pwd)/$(basename "$1") commit=$2
cd "$(dirname "$0")/.."
mkdir -p "$3/source" "$3/packages"
place=$(cd "$3" && pwd)
git cat-file -e "$commit^{commit}" 2>/dev/null || git fetch --quiet --depth 1 origin "$commit"
git archive "$commit" | tar -xf - -C "$place/source"
version=0.1.0-local.$(TZ=UTC git log -1 --format=%cd --date=format-local:%Y%m%d%H%M%S "$commit")
for project in GameEngine.Core GameEngine.Audio.Sdl GameEngine.UI.Avalonia GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia templates/GameEngine.Templates.csproj; do
  dotnet pack "$place/source/$project" -c Release -nologo -v quiet -p:Version="$version" -p:IncludeSymbols=false -o "$place/packages"
done
python3 tools/try-tool.py older "$tool" "$place/games" "$place/state" "$version" "$place/packages"
echo "== a game with engine $version plays"
