#!/bin/bash
# Builds Dawn for Android from the commit that WebGPUSharp 0.6.0 was made with, so that both agree on every number.
# Google's own Android releases are cut from other commits, where ten feature numbers mean something else.
# Needs git, cmake, ninja, python3 with jinja2 and markupsafe, a C++ compiler and an Android NDK 27. Takes about an hour.
set -euo pipefail
cd "$(dirname "$0")"; HERE=$PWD
COMMIT=42d0e90fe3552a2a8e95ca8e506bc19bbda12729
NDK=${ANDROID_NDK_ROOT:?Set ANDROID_NDK_ROOT to an Android NDK}
WORK=${DAWN_WORK:-$HERE/obj/dawn}; mkdir -p "$WORK" libs/arm64-v8a; cd "$WORK"
[ -d dawn ] || git clone -q --depth 1 -b chromium/8059 https://dawn.googlesource.com/dawn
cd dawn
[ "$(git rev-parse HEAD)" = $COMMIT ] || { git fetch -q --depth 1 origin $COMMIT && git checkout -q $COMMIT; }
python3 tools/fetch_dawn_dependencies.py
cmake -S . -B out/android -G Ninja -DDAWN_MOBILE_BUILD=android -C .github/workflows/dawn-ci.cmake \
  -DCMAKE_TOOLCHAIN_FILE="$NDK/build/cmake/android.toolchain.cmake" -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-26 \
  -DCMAKE_BUILD_TYPE=Release -DDAWN_BUILD_PROTOBUF=OFF -DDAWN_BUILD_TESTS=OFF -DTINT_BUILD_TESTS=OFF -DDAWN_BUILD_SAMPLES=OFF -DTINT_BUILD_CMD_TOOLS=OFF
cmake --build out/android --target webgpu_dawn -j "${JOBS:-2}"
echo '{ global: wgpu*; local: *; };' > exports.map
"$(ls -d "$NDK"/toolchains/llvm/prebuilt/*/bin | head -1)/aarch64-linux-android29-clang++" -shared -o "$HERE/libs/arm64-v8a/libwebgpu_dawn.so" \
  -Wl,--whole-archive "$(find out/android -name libwebgpu_dawn.a | head -1)" -Wl,--no-whole-archive \
  -Wl,--version-script=exports.map -Wl,--gc-sections -Wl,-z,max-page-size=16384 -Wl,-soname,libwebgpu_dawn.so \
  -static-libstdc++ -landroid -lnativewindow -llog -s
