#!/bin/bash
# Installs the packed tool from one folder, as a user would, and makes a game with nothing else.
# usage: tools/try-tool.sh <folder with packages of two versions> <package id> <command> <older> <newer>
set -euo pipefail
feed=$(cd "$1" && pwd) id=$2 command=$3 older=$4 newer=$5
home=$(mktemp -d) && trap 'rm -rf "$home"' EXIT
export DOTNET_CLI_HOME="$home" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
tool=$home/bin
here=$(cd "$(dirname "$0")" && pwd)
say() { echo "== $*"; }

say "install $older from $feed and nowhere else"
dotnet tool install "$id" --version "$older" --source "$feed" --tool-path "$tool"
test "$("$tool/$command" --version)" = "$older"

say "connect, create, build, test and play over MCP"
python3 "$here/try-tool.py" make "$tool/$command" "$home/games" "$home/state" "$older"

say "update to $newer; the game keeps its engine until asked"
dotnet tool update "$id" --version "$newer" --source "$feed" --tool-path "$tool"
test "$("$tool/$command" --version)" = "$newer"
python3 "$here/try-tool.py" move "$tool/$command" "$home/games" "$home/state" "$older" "$newer"

say "run once without installing"
(cd "$home" && dotnet tool exec "$id@$newer" --source "$feed" ${DNX_YES:---yes} -- --version)

say "uninstall"
dotnet tool uninstall "$id" --tool-path "$tool"
test ! -e "$tool/$command"
test -d "$home/games/Tried"
say "done: the game is still there"
