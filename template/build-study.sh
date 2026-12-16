#!/usr/bin/env bash
# Builds the shaders under Assets/ShaderLoader/Study with the game's Unity version (UNITY, default Hub's 2022.3.62f3) into
# one bundle for D3D11 Windows, and copies it to the test fixtures (tests/ShaderLoader.Tests/Fixtures/study.bundle). The tests
# read Unity's own serialized form of these shaders and compare ShaderBuilder's output with it; rebuild when a shader changes.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
unity="${UNITY:-/Applications/Unity/Hub/Editor/2022.3.62f3/Unity.app/Contents/MacOS/Unity}"
rm -rf "$here/Bundles/studybuild"
"$unity" -batchmode -nographics -projectPath "$here" -buildTarget Win64 -executeMethod BuildTemplate.BuildStudy -logFile "$here/Logs/study.log" \
  || { echo "Unity failed, see $here/Logs/study.log" >&2; exit 1; }
cp "$here/Bundles/studybuild/study" "$here/../tests/ShaderLoader.Tests/Fixtures/study.bundle"
