#!/usr/bin/env bash
# Builds the plugin and assembles the ready-to-install zip in release/.
# Developer tool only; players just extract the zip into the game folder.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
BEPINEX_VER="5.4.23.4"
WORK="$ROOT/build"
OUT="$WORK/VRoidSisyphus"
rm -rf "$OUT" && mkdir -p "$OUT" "$ROOT/release"

dotnet build "$ROOT/src/VRoidSisyphus" -c Release -o "$WORK/bin" >/dev/null

if [ ! -f "$WORK/BepInEx_$BEPINEX_VER.zip" ]; then
  curl -fsSL -o "$WORK/BepInEx_$BEPINEX_VER.zip" \
    "https://github.com/BepInEx/BepInEx/releases/download/v$BEPINEX_VER/BepInEx_win_x64_$BEPINEX_VER.zip"
fi
unzip -q "$WORK/BepInEx_$BEPINEX_VER.zip" -d "$OUT"
rm -f "$OUT/changelog.txt"
# keep .doorstop_version next to winhttp.dll like the official BepInEx zip

mkdir -p "$OUT/BepInEx/plugins/VRoidSisyphus" "$OUT/BepInEx/config" "$OUT/VRoidAvatars" "$OUT/licenses"
cp "$WORK/bin/VRoidSisyphus.dll" "$OUT/BepInEx/plugins/VRoidSisyphus/"
cp "$ROOT/package/BepInEx.cfg" "$OUT/BepInEx/config/BepInEx.cfg"
cp "$ROOT/package/PUT_YOUR_VRM_FILE_HERE.txt" "$OUT/VRoidAvatars/"
cp "$ROOT/package/README.txt" "$OUT/VRoidSisyphus-README.txt"
cp "$ROOT/package/BepInEx-LICENSE.txt" "$OUT/licenses/BepInEx-LGPL-2.1.txt"
cp "$ROOT/LICENSE" "$OUT/licenses/VRoidSisyphus-MIT.txt"

# CRLF line endings for Notepad
for f in "$OUT/VRoidSisyphus-README.txt" "$OUT/VRoidAvatars/PUT_YOUR_VRM_FILE_HERE.txt"; do sed -i 's/$/\r/' "$f"; done

rm -f "$ROOT/release/VRoidSisyphus-v1.0.1.zip"
(cd "$OUT" && zip -qr -X "$ROOT/release/VRoidSisyphus-v1.0.1.zip" .)
echo "Built $ROOT/release/VRoidSisyphus-v1.0.1.zip"
