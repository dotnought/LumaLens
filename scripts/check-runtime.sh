#!/usr/bin/env bash
set -euo pipefail

root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT

archive=${1:-"$scratch/BepInEx_win_x64_5.4.23.6.zip"}
if [[ $# == 0 ]]; then
    curl -fsSL --retry 3 \
        https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x64_5.4.23.6.zip \
        -o "$archive"
fi

printf '%s  %s\n' '6c57a714a892efb4e9e1fef63d608a3391f30ec984031c465404e4ee381a0755' "$archive" | sha256sum --check --strict
unzip -q "$archive" 'BepInEx/core/*.dll' -d "$scratch"
core="$scratch/BepInEx/core"
project="$root/tests/LumaLens.MonoSmoke"
output="$project/bin/Release/net472"

dotnet build "$project/LumaLens.MonoSmoke.csproj" -c Release -p:RestoreLockedMode=true -p:BepInExCore="$core" \
    -p:UseSharedCompilation=false -nodeReuse:false
verify() {
    MONO_PATH="$core:$output/unity-references${MONO_PATH:+:$MONO_PATH}" \
        mono "$output/LumaLens.MonoSmoke.exe" "$1" "$core" "$2"
}

if [[ $# -ge 2 ]]; then
    verify "$2" "${3:-Release}"
else
    for flavor in Release Development; do
        verify "$root/src/LumaLens/bin/$flavor/net472/LumaLens.dll" "$flavor"
    done
fi
