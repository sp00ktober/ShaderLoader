#!/usr/bin/env bash
# Compiles HLSL under Wine with the two compilers players have: Microsoft's d3dcompiler_47 (the file MS_D3DCOMPILER names)
# as tag "ms", and vkd3d's, which Wine's builtin d3dcompiler_47 calls, as tag "wine". The builtin itself cannot be loaded
# here, so the Wine compiler is called through wined3d.dll. Microsoft's DLL is copied under another name: Wine loads what it
# holds for a known DLL name even when given a path. A Microsoft failure exits 1; a vkd3d failure is printed and skipped.
#
#   compile.sh [--only ms|wine] <dump dir>...
#       each folder gets <blob>.<tag>.dxbc for every ok row of its variants.tsv, and compile-<tag>.tsv
#   compile.sh [--only ms|wine] --source <out dir> <file.hlsl>...
#       each file's main to <out dir>/<name>.<tag>.dxbc, for the target of its "// target: " line (default ps_5_0)
#
# Environment: WINE (default wine), WINEPREFIX and whatever else Wine needs to start; MS_D3DCOMPILER (without it only vkd3d runs).
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
publish="$here/compile/bin/publish"
wine="${WINE:-wine}"

only=""
if [[ "${1:-}" == --only ]]; then
  only="${2:?--only needs ms or wine}"
  [[ "$only" == ms || "$only" == wine ]] || { echo "--only takes ms or wine, not '$only'" >&2; exit 2; }
  shift 2
fi
usage() {
  echo "usage: compile.sh [--only ms|wine] <dump dir>..." >&2
  echo "       compile.sh [--only ms|wine] --source <out dir> <file.hlsl>..." >&2
  exit 2
}
[[ $# -gt 0 ]] || usage

tags=(ms wine)
[[ -z "$only" ]] || tags=("$only")
if [[ -z "${MS_D3DCOMPILER:-}" ]]; then
  [[ "$only" != ms ]] || { echo "MS_D3DCOMPILER is not set: there is no Microsoft compiler to use" >&2; exit 2; }
  echo "MS_D3DCOMPILER is not set: compiling with vkd3d only" >&2
  tags=(wine)
fi

dotnet publish "$here/compile" -c Release -o "$publish" -nologo -v q >/dev/null
[[ -z "${MS_D3DCOMPILER:-}" ]] || cp "$MS_D3DCOMPILER" "$publish/d3dcompiler_47_ms.dll"

win() { echo "Z:${1//\//\\}"; }
args=()
if [[ "$1" == --source ]]; then
  [[ $# -ge 3 ]] || usage
  mkdir -p "$2"
  args=(--source "$(win "$(cd "$2" && pwd)")")
  for file in "${@:3}"; do args+=("$(win "$(cd "$(dirname "$file")" && pwd)/$(basename "$file")")"); done
else
  for dir in "$@"; do args+=("$(win "$(cd "$dir" && pwd)")"); done
fi

status=0
for tag in "${tags[@]}"; do
  dll=wined3d.dll
  [[ "$tag" != ms ]] || dll="$(win "$publish/d3dcompiler_47_ms.dll")"
  if ! "$wine" "$(win "$publish/Compile.exe")" "$dll" "$tag" "${args[@]}"; then
    [[ "$tag" == wine ]] || status=1
  fi
done
exit $status
