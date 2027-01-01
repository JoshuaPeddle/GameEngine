#!/usr/bin/env bash
# Builds the game in showcase/coin-dash for the browser, with the engine of this checkout:
#   scripts/build-coin-dash.sh <folder>
# Its code is compiled ahead of time. It paints every pixel itself, and interpreted that is too slow
# to keep up with the screen.
set -euo pipefail
out=$(mkdir -p "$1" && cd "$1" && pwd)
cd "$(dirname "$0")/.."
game=showcase/coin-dash
version=$(sed -nE 's/.*"GameEngine\.Core" Version="([^"]+)".*/\1/p' $game/Directory.Packages.props)
# A package of this version from an earlier build would be used instead of the new one.
rm -rf $game/engine-packages "${NUGET_PACKAGES:-$HOME/.nuget/packages}"/gameengine.*/"$version"
for project in GameEngine.Core GameEngine.Audio.Sdl GameEngine.UI.Avalonia GameEngine.Runner.Avalonia/GameEngine.Runner.Avalonia; do
  dotnet pack $project -c Release -p:Version="$version" -o $game/engine-packages -v quiet -nologo
done
dotnet publish $game/src/CoinDash.Browser -c Release -p:RunAOTCompilation=true -p:WasmStripILAfterAOT=true -o "$out" -nologo
test -f "$out/wwwroot/index.html"
