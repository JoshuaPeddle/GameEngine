#!/bin/bash
# Runs the installation exactly as a document gives it, then makes a game with what it installed.
# Everything goes into the folder given, which takes the place of the home folder and stays there.
# usage: tools/try-documented.sh <document> <new folder>
set -euo pipefail
cd "$(dirname "$0")/.."
commands=$(awk '/^```/ { if (inside && text ~ /dotnet (pack GameEngine\.Editor\.Mcp|tool install --global)/) { printf "%s", text; exit } inside = !inside; text = ""; next } inside { text = text $0 "\n" }' "$1")
[ -n "$commands" ] || { echo "$1 has no commands that install the tool." >&2; exit 1; }
mkdir "$2"
place=$(cd "$2" && pwd)
export NUGET_PACKAGES=${NUGET_PACKAGES:-$HOME/.nuget/packages}
export HOME=$place DOTNET_CLI_HOME=$place DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 PATH=$place/.dotnet/tools:$PATH
echo "$commands"
eval "$commands"
command=$(jq -r .command site/product.json)
version=$("$command" --version)
python3 tools/try-tool.py make "$HOME/.dotnet/tools/$command" "$HOME/Tried" "$HOME/state" "$version"
echo "== $1 works as written, with $version"
