#!/usr/bin/env bash
# Builds the .NET runtime and the libraries that mods use, and puts them next to the modded game. See README.md.
# Mods are not part of this: they are added in the browser.
set -euo pipefail
cd "$(dirname "$0")"
game=$(realpath "${GAME_BUILD:-../Builds/WebGL-ModdedTest}")
[ -f "$game/index.html" ] || { echo "Build the modded game first: Build > WebGL (modded test)"; exit 1; }

# Building a mod also makes the Android libraries that mods are built with.
dotnet build TestMod -c Release -v quiet --nologo

rm -rf "$game/mods"
# The changed libraries are kept between builds, but not if the changes are different now.
[ Tool/Program.cs -nt Runtime/obj/changed/System.Private.CoreLib.dll ] && rm -rf Runtime/obj/changed
mkdir -p "$game/mods/libraries" "$game/mods/core"
dotnet run --project Tool -c Release -- libraries "$game/mods/libraries"
GameLibraries="$game/mods/libraries" dotnet publish Runtime -c Release -v quiet --nologo
cp -r Runtime/bin/Release/net10.0/publish/wwwroot/{_framework,*.js,index.html} "$game/mods/"
packages=$(dotnet nuget locals global-packages --list | sed 's/^global-packages: //')
cp "$packages"/bepinex.core/6.0.0-be.735/lib/netstandard2.0/BepInEx.Core.dll "$packages"/bepinex.unity.il2cpp/6.0.0-be.735/lib/net6.0/BepInEx.Unity.IL2CPP.dll "$game/mods/core/"

# Lists file names as JSON.
list() { local separator=""; printf '['; for file in "$@"; do printf '%s"%s"' "$separator" "$file"; separator=','; done; printf ']\n'; }
core=("$game"/mods/core/*.dll); list "${core[@]##*/}" > "$game/mods/core/list.json"
libraries=("$game"/mods/libraries/*.dll); libraries=("${libraries[@]##*/}"); list "${libraries[@]%.dll}" > "$game/mods/libraries/list.json"

# These never change in a folder with this name, so browsers and CDNs can keep them for long.
version=$(cd "$game/mods" && find _framework core libraries -type f | sort | xargs -d '\n' sha256sum | sha256sum | head -c 16)
mkdir "$game/mods/files-$version"
mv "$game"/mods/{_framework,core,libraries} "$game/mods/files-$version/"
echo "export const folder = './files-$version/';" > "$game/mods/version.js"
echo "Ready. Drop mods on the game, or add them at /mods/."
