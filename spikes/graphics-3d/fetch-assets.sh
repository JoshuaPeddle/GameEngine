#!/bin/sh
set -eu
cd "$(dirname "$0")/assets"
COMMIT=6927e3f720516e33929f0361d564a2c075f4b3d2
SHA=01a60862de55cd4b9f3acfab0b0def86451800f9c42467fcd61052c16cb9838c
curl -sfL -o ToyCar.glb "https://raw.githubusercontent.com/KhronosGroup/glTF-Sample-Assets/$COMMIT/Models/ToyCar/glTF-Binary/ToyCar.glb"
echo "$SHA  ToyCar.glb" | shasum -a 256 -c -
