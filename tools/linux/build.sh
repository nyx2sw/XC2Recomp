#!/usr/bin/env bash
# Xenoblade PC Edition for Linux, from the sources to the .tar.gz. Run it from the root of the repository, on Ubuntu 24.04.
#   ENGINE   the engine built for Linux (scarletnx), see BUILDING.md
#   SNX      the source tree of the engine, for its headers
#   HOST     a folder with electron/ (the Chromium host) of Electron for linux-x64
#   DATA     runtime/ of a release: localization, licenses, pc_ui/original_menu, xenoblade2.hints, lib/, libzstd.so.1, snx_dlss.so
#   VERSION  the version in the names
set -euo pipefail
: "${ENGINE:?}" "${SNX:?}" "${HOST:?}" "${DATA:?}" "${VERSION:?}"
root=$PWD; out=${OUT:-$root/release/linux}; name=XC2Recomp-v$VERSION-linux-x64; p=$out/$name
rm -rf "$out"; mkdir -p "$p/runtime/pc_ui" "$p/linux-host" "$out/ext"
flags=(-O2 -Wall -Wextra -Werror -fPIC -shared -pthread -I "$SNX/src/nx" -I "$SNX/src/common" -ffile-prefix-map="$root"=/src)

echo '==> extensions'
clang -std=gnu23 "${flags[@]}" extensions/native_ui/native_menu.c -o "$p/runtime/pc_ui/native_ui.so"
clang -std=gnu23 "${flags[@]}" extensions/presence/presence.c -ldl -o "$p/runtime/pc_ui/presence.so"
python3 - extensions/presence_xc3/artwork.json "$out/ext/artwork.h" <<'P'
import json, sys
art = json.load(open(sys.argv[1], encoding='utf8'))
open(sys.argv[2], 'w').write(''.join(f'#define ART_{k} "{a["image"]}"\n' for k, a in zip(['XC1', 'FC', 'XC2', 'TORNA', 'XC3', 'FR'], art)))
P
mkdir -p launcher/support/xc3-linux/pc_ui
clang -std=gnu11 "${flags[@]}" -Wno-unused-function -I "$out/ext" extensions/presence_xc3/{marine,xc3,discord}.c -ldl -o launcher/support/xc3-linux/pc_ui/presence.so
strip -s "$p"/runtime/pc_ui/*.so launcher/support/xc3-linux/pc_ui/presence.so

echo '==> launcher'
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
node --check launcher/ui/app.js; node --check launcher/linux-host/main.cjs
dotnet run --project launcher/Tests/XC2.Core.Tests.csproj -c Release
dotnet publish launcher/App/XC2.Launcher.csproj -c Release -r linux-x64 --self-contained true \
  -p:PublishReadyToRun=false -p:OriginalMenuOverlayDir="$DATA/pc_ui/original_menu" -o "$out/launcher"
install -m 755 "$out/launcher/Xenoblade2Launcher" "$p/"

echo '==> package'
cp -r "$HOST/electron" "$p/linux-host/"; cp launcher/linux-host/*.cjs "$p/linux-host/"
cp -r "$DATA"/{lib,licenses,localization} "$p/runtime/"; cp "$DATA"/{libzstd.so.1,snx_dlss.so,xenoblade2.hints} "$p/runtime/"
cp -r "$DATA/pc_ui/original_menu" extensions/presence/presence_names.tsv "$p/runtime/pc_ui/"
install -m 755 "$ENGINE" "$p/runtime/xenoblade2"; strip -s "$p/runtime/xenoblade2"
patchelf --set-rpath '$ORIGIN/lib:$ORIGIN' "$p/runtime/xenoblade2"
cp LICENSE LICENSE.apache NOTICE "$p/"
find "$p" -type f \( -name '*.so*' -o -name electron -o -name chrome-sandbox -o -name chrome_crashpad_handler \) -exec chmod 755 {} +
[ -z "$(find "$p" -type l -print -quit)" ] # the updater refuses links
glibc=$(find "$p/runtime" "$p/Xenoblade2Launcher" -type f -print0 | xargs -0 readelf -V 2>/dev/null | grep -oE 'GLIBC_[0-9.]+' | sort -Vu | tail -1)
sed "s/@GLIBC@/${glibc#GLIBC_}/g" tools/linux/README.md > "$p/README.md"
(cd "$out"; tar --format=posix --owner=0 --group=0 --numeric-owner -cf - "$name" | gzip -n -6 > "$name.tar.gz"; sha256sum "$name.tar.gz")
