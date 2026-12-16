#!/usr/bin/env bash
# Compiles the CLI's dump folders under Wine with both compilers players have: Microsoft's d3dcompiler_47
# (MS_D3DCOMPILER, default Steam's CEF copy, under another name) as tag "ms", and vkd3d's D3DCompile2VKD3D from
# wined3d.dll, which Wine's builtin d3dcompiler_47 calls, as tag "wine". The builtin itself can't be loaded here: for
# d3dcompiler_47 this Wine hands out DXMT's copy of Microsoft's. Each folder gets compile-<tag>.tsv and the compiled
# <blob>.<tag>.dxbc. Usage: compile.sh <dump dir>...
# compile.sh --source <target> <out dir> <file.hlsl>...: with Microsoft's only, each file's main to <out dir>/<name>.dxbc.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=../../../scripts/env.sh
source "$here/../../../scripts/env.sh"
tools="$here/../runs/tools"
ms="${MS_D3DCOMPILER:-$DRIVE_C/Program Files (x86)/Steam/bin/cef/cef.win64/d3dcompiler_47.dll}"
dotnet publish "$here/compile" -c Release -o "$tools/compile" -nologo -v q >/dev/null
cp "$ms" "$tools/d3dcompiler_47_ms.dll"
win() { echo "Z:${1//\//\\}"; }
if [[ "${1:-}" == --source ]]; then
  files=(); for f in "${@:4}"; do files+=("$(win "$(cd "$(dirname "$f")" && pwd)/$(basename "$f")")"); done
  exec "$WINE" "$(win "$tools/compile/Compile.exe")" "$(win "$tools/d3dcompiler_47_ms.dll")" --source "$2" "$(win "$(cd "$3" && pwd)")" "${files[@]}"
fi
dirs=()
for d in "$@"; do dirs+=("$(win "$(cd "$d" && pwd)")"); done
"$WINE" "$(win "$tools/compile/Compile.exe")" "$(win "$tools/d3dcompiler_47_ms.dll")" ms "${dirs[@]}"
"$WINE" "$(win "$tools/compile/Compile.exe")" wined3d.dll wine "${dirs[@]}"
