#!/usr/bin/env bash
# Builds the .NET runtime, the libraries and the test mod, and puts them next to the modded game. See README.md.
# build.sh [mod.dll ...]   with no mods given, uses the test mod
set -euo pipefail

mods=()
for mod in "$@"; do mods+=("$(realpath "$mod")"); done
cd "$(dirname "$0")"
game=../Builds/WebGL-ModdedTest
[ -f "$game/index.html" ] || { echo "Build the modded game first: Build > WebGL (modded test)"; exit 1; }

dotnet publish Runtime -c Release -v quiet --nologo
# Building the test mod also makes the Android libraries that mods are built with.
dotnet build TestMod -c Release -v quiet --nologo
[ ${#mods[@]} -gt 0 ] || mods=("$PWD/TestMod/bin/Release/net10.0/TestMod.dll")

android=${GAME_LIBRARIES:-$(ls -d "${XDG_CACHE_HOME:-$HOME/.cache}"/bepinex/game-libs/HybridAnimals.GameLibs.Android/2026.3.4/interop/*/ 2>/dev/null | head -1 || true)}
[ -n "$android" ] || { echo "Can't find the Android libraries. Set GAME_LIBRARIES to their folder."; exit 1; }

rm -rf "$game/mods"
mkdir -p "$game/mods/libraries"
dotnet run --project Tool -c Release -- libraries "$android" "$game/mods/libraries"
cp -r Runtime/bin/Release/net10.0/publish/wwwroot/{_framework,mods.js} "$game/mods/"
cp "${mods[@]}" "$game/mods/"

# Lists file names as JSON.
list() { local separator=""; printf '['; for file in "$@"; do printf '%s"%s"' "$separator" "$file"; separator=','; done; printf ']\n'; }
names=(); for mod in "${mods[@]}"; do names+=("$(basename "$mod")"); done
libraries=(); for library in "$game"/mods/libraries/*.dll; do libraries+=("$(basename "$library" .dll)"); done
list "${names[@]}" > "$game/mods/mods.json"
list "${libraries[@]}" > "$game/mods/libraries/list.json"
echo "Ready: ${names[*]}"
