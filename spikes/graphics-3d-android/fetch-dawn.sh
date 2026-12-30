#!/bin/sh
# Google's Android build of Dawn is a static library. This links it once into the shared one .NET loads.
set -eu
cd "$(dirname "$0")"
TAG=v20261015.174706
COMMIT=2193f6584b6d08018cfd01fb8b7a893532003559
SHA=6f559c044a313e0b7a66938597a3c8aee5625e30cc8f3ed4aabc8f25cf7bad26
NDK=${ANDROID_NDK_ROOT:?Set ANDROID_NDK_ROOT to an Android NDK}
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
ARCHIVE=${1:-$WORK/dawn.tar.gz}
[ -f "$ARCHIVE" ] || curl -sfL -o "$ARCHIVE" "https://github.com/google/dawn/releases/download/$TAG/dawn-android-$COMMIT.tar.gz"
echo "$SHA  $ARCHIVE" | shasum -a 256 -c -
tar xzf "$ARCHIVE" -C "$WORK" "dawn-android-$COMMIT/arm64-v8a/libwebgpu_dawn.a"
echo '{ global: wgpu*; local: *; };' > "$WORK/exports.map"
mkdir -p libs/arm64-v8a
"$(ls -d "$NDK"/toolchains/llvm/prebuilt/*/bin | head -1)/aarch64-linux-android29-clang++" -shared -o libs/arm64-v8a/libwebgpu_dawn.so \
  -Wl,--whole-archive "$WORK/dawn-android-$COMMIT/arm64-v8a/libwebgpu_dawn.a" -Wl,--no-whole-archive \
  -Wl,--version-script="$WORK/exports.map" -Wl,--gc-sections -Wl,-z,max-page-size=16384 -Wl,-soname,libwebgpu_dawn.so \
  -static-libstdc++ -landroid -lnativewindow -llog -s
