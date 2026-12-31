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

# What an assistant is told to start, which has to be there after an update as well.
starts() { "$tool/$command" setup json --projects "$home/games" 2>/dev/null | python3 -c 'import json, sys; print(next(iter(json.load(sys.stdin)["mcpServers"].values()))["command"])'; }
told=$(starts)
test "$("$told" --version)" = "$older"

say "connect, create, build, test and play over MCP"
python3 "$here/try-tool.py" make "$tool/$command" "$home/games" "$home/state" "$older"

say "make and test a game as an app from the Dock would, without the PATH of a terminal"
bare() { env -i HOME="$home" TMPDIR="${TMPDIR:-/tmp}" PATH=/nowhere ${DOTNET_ROOT:+DOTNET_ROOT="$DOTNET_ROOT"} "$tool/$command" "$@" --projects "$home/bare" --state "$home/bare-state" > "$home/bare.txt" 2>&1 || { cat "$home/bare.txt" >&2; exit 1; }; }
bare project_create '{"name":"Bare"}'
bare tests_run '{"waitSeconds":240}' --project Bare
grep -q 'tests passed' "$home/bare.txt" || { cat "$home/bare.txt" >&2; exit 1; }

say "update to $newer; the game keeps its engine until asked"
dotnet tool update "$id" --version "$newer" --source "$feed" --tool-path "$tool"
test "$("$tool/$command" --version)" = "$newer"
test "$("$told" --version)" = "$newer" || { echo "An assistant was told to start $told, which the update took away." >&2; exit 1; }
python3 "$here/try-tool.py" move "$tool/$command" "$home/games" "$home/state" "$older" "$newer"

say "run once without installing"
(cd "$home" && dotnet tool exec "$id@$newer" --source "$feed" ${DNX_YES:---yes} -- --version)

say "uninstall"
dotnet tool uninstall "$id" --tool-path "$tool"
test ! -e "$tool/$command"
test -d "$home/games/Tried"
say "done: the game is still there"
