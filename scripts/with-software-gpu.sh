#!/bin/bash
# Runs a command with a Vulkan driver that draws on the processor, for Linux machines without a GPU:
#   scripts/with-software-gpu.sh dotnet test GameEngine.Graphics3D.Tests -c Release
# Dawn opens "libvulkan.so.1" by name, so that name is pointed at SwiftShader, which comes from a NuGet package.
set -e
cd "$(dirname "$0")/.."
case "$(uname -m)" in aarch64) id=linux-arm64 ;; *) id=linux-x64 ;; esac
packages=${NUGET_PACKAGES:-$HOME/.nuget/packages}
driver=$(ls "$packages"/silk.net.vulkan.swiftshader.native/*/runtimes/$id/native/libvk_swiftshader.so 2>/dev/null | tail -1)
[ -n "$driver" ] || { echo "SwiftShader is missing. Run: dotnet restore GameEngine.Graphics3D.Tests" >&2; exit 1; }
folder=$(mktemp -d); trap 'rm -rf "$folder"' EXIT
ln -s "$driver" "$folder/libvulkan.so.1"
LD_LIBRARY_PATH="$folder${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" "$@"
