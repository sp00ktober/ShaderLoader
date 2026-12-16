#!/usr/bin/env bash
# Rebuilds shaderloader-template.bundle with the game's Unity version (UNITY, default Hub's 2022.3.62f3): a bundle of
# Assets/ShaderLoader/Template.shader for D3D11 Windows. Only its Shader type tree and layout matter to the loader, so
# it is rebuilt only when the game's Unity version changes. Commit the result.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
unity="${UNITY:-/Applications/Unity/Hub/Editor/2022.3.62f3/Unity.app/Contents/MacOS/Unity}"
rm -rf "$here/Bundles"
"$unity" -batchmode -nographics -projectPath "$here" -buildTarget Win64 -executeMethod BuildTemplate.Build -logFile "$here/Logs/build.log" \
  || { echo "Unity failed, see $here/Logs/build.log" >&2; exit 1; }
cp "$here/Bundles/shaderloader/template" "$here/shaderloader-template.bundle"
