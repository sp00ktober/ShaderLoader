#!/usr/bin/env bash
# Times the loader's run under Wine on a list of game shaders, with Microsoft's d3dcompiler_47 (MS_D3DCOMPILER, default
# Steam's CEF copy, under another name) or Wine's own (second argument: wine). One process per thread count, as the cache
# is cleared in between.
#   loadtime.sh <shader list> ms|wine <threads>...
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=../../../scripts/env.sh
source "$here/../../../scripts/env.sh"
tools="$here/../runs/tools"
ms="${MS_D3DCOMPILER:-$DRIVE_C/Program Files (x86)/Steam/bin/cef/cef.win64/d3dcompiler_47.dll}"
list="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
which="$2"
shift 2
dotnet publish "$here/loadtime" -c Release -o "$tools/loadtime" -nologo -v q >/dev/null
cp "$ms" "$tools/d3dcompiler_47_ms.dll"
cp "$here/../template/shaderloader-template.bundle" "$tools/loadtime/"
win() { echo "Z:${1//\//\\}"; }
dll="$(win "$tools/d3dcompiler_47_ms.dll")"
[[ "$which" == ms ]] || dll=wined3d.dll
"$WINE" "$(win "$tools/loadtime/LoadTime.exe")" "$(printf 'C:\\Program Files (x86)\\Steam\\steamapps\\common\\Dyson Sphere Program\\DSPGAME_Data')" \
  "$(win "$tools/loadtime/shaderloader-template.bundle")" "$(win "$list")" "$dll" "$(win "$tools/cache")" "$@"
