#!/usr/bin/env bash
# Builds UniversalChat (and any add-on mods that are present) for Mono and IL2CPP and packs MelonLoader-ready
# zips into bin/dist. Same script locally and in CI:  ./build.sh
#
# Every zip extracts straight into the game folder:
#   Mods/       <- the mod dll
#   UserLibs/   <- its runtime dependencies (Brigadier.NET.dll + whatever it needs, e.g. System.Memory on Mono)
#
# Needs: .NET SDK 6+ (8 recommended), zip, and UniversalChat/libs/UnityEngine.UI.dll committed to the repo.
set -euo pipefail
cd "$(dirname "$0")"

CONFIG=${CONFIG:-Release}
ADDONS=${ADDONS:-"PrefsCommands BindCommands"}   # folders next to UniversalChat; missing ones are skipped
ROOT=$PWD
OUT=bin/ci            # inside a git-ignored "bin/" so nothing needs adding to .gitignore
DIST=$ROOT/bin/dist

rm -rf "$OUT" "$DIST"
mkdir -p "$OUT" "$DIST"

need() { [ -f "$1" ] || { echo "ERROR: expected build output '$1' is missing" >&2; exit 1; }; }

# zip_stage <stage dir> <zip name>
zip_stage() {
  ( cd "$1" && zip -qr "$DIST/$2.zip" . )
  echo "packed bin/dist/$2.zip:"
  unzip -Z1 "$DIST/$2.zip" | sed 's/^/    /'
}

build_runtime() {   # <Mono|IL2CPP> <target framework>
  local rt=$1 tfm=$2
  echo "::group::UniversalChat ($rt, $tfm)"
  # CopyLocalLockFileAssemblies: a net6.0 class library does not copy its NuGet dependencies (Brigadier.NET)
  # to the output by default, net472 does. Compile-only packages are ExcludeAssets=runtime, so still not copied.
  dotnet build UniversalChat/UniversalChat.csproj -c "$CONFIG" -f "$tfm" -o "$OUT/$rt/UniversalChat" \
    -p:CopyLocalLockFileAssemblies=true
  echo "::endgroup::"

  local bin="$OUT/$rt/UniversalChat" stage="$OUT/stage/UniversalChat.MelonLoader.$rt"
  need "$bin/UniversalChat.dll"
  mkdir -p "$stage/Mods" "$stage/UserLibs"
  cp "$bin/UniversalChat.dll" "$stage/Mods/"
  # everything else the build copied next to the mod is a runtime dependency (game/Unity/MelonLoader DLLs
  # are compile-only references and never get copied)
  find "$bin" -maxdepth 1 -name '*.dll' ! -name 'UniversalChat.dll' -exec cp {} "$stage/UserLibs/" \;
  need "$stage/UserLibs/Brigadier.NET.dll"
  zip_stage "$stage" "UniversalChat.MelonLoader.$rt"

  local a
  for a in $ADDONS; do
    if [ ! -f "$a/$a.csproj" ]; then echo "skipping $a (no $a/$a.csproj)"; continue; fi
    echo "::group::$a ($rt, $tfm)"
    dotnet build "$a/$a.csproj" -c "$CONFIG" -p:TargetFramework="$tfm" -o "$OUT/$rt/$a"
    echo "::endgroup::"

    need "$OUT/$rt/$a/$a.dll"
    local astage="$OUT/stage/$a.MelonLoader.$rt"
    mkdir -p "$astage/Mods"
    cp "$OUT/$rt/$a/$a.dll" "$astage/Mods/"     # needs UniversalChat installed (its own zip)
    zip_stage "$astage" "$a.MelonLoader.$rt"
  done
}

build_runtime Mono   net472     # Mono games
build_runtime IL2CPP net6.0     # IL2CPP games

echo; echo "done:"; ls -1 "$DIST"
