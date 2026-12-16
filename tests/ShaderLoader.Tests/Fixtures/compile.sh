#!/usr/bin/env bash
# Compiles the fixtures' HLSL (each main as a ps_5_0 program, or the target of its "// target: " line) under Wine with both compilers players have: Microsoft's
# d3dcompiler_47 (MS_D3DCOMPILER, default Steam's CEF copy) as <name>.ms.dxbc, and vkd3d's from wined3d.dll, which Wine's
# builtin d3dcompiler_47 calls, as <name>.wine.dxbc. Usage: compile.sh [file.hlsl...] (default all)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=../../../../../scripts/env.sh
source "$here/../../../../../scripts/env.sh"
root="$here/../../.."
tools="$root/runs/tools"
ms="${MS_D3DCOMPILER:-$DRIVE_C/Program Files (x86)/Steam/bin/cef/cef.win64/d3dcompiler_47.dll}"
dotnet publish "$root/tools/compile" -c Release -o "$tools/compile" -nologo -v q >/dev/null
cp "$ms" "$tools/d3dcompiler_47_ms.dll"
win() { echo "Z:${1//\//\\}"; }
files=("$@"); [[ $# -gt 0 ]] || files=("$here"/*.hlsl)
work="$(mktemp -d "$root/runs/fixtures.XXXXXX")"
for tag in ms wine; do
  dll="$(win "$tools/d3dcompiler_47_ms.dll")"; [[ $tag == ms ]] || dll=wined3d.dll
  mkdir -p "$work/$tag"
  for f in "${files[@]}"; do
    n="$(basename "$f" .hlsl)"
    target="$(sed -n 's|^// target: ||p' "$f")"
    # vkd3d does not compile every program (e.g. a store to a structured buffer): that file has no .wine.dxbc.
    "$WINE" "$(win "$tools/compile/Compile.exe")" "$dll" --source "${target:-ps_5_0}" "$(win "$work/$tag")" "$(win "$(cd "$(dirname "$f")" && pwd)/$(basename "$f")")" || [[ $tag == wine ]]
    [[ ! -f "$work/$tag/$n.dxbc" ]] || mv "$work/$tag/$n.dxbc" "$here/$n.$tag.dxbc"
  done
done
rm -rf "$work"
