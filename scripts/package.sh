#!/usr/bin/env bash
# Builds the plugin and packs it for Thunderstore into dist/package. The version is the plugin project's.
set -euo pipefail
cd "$(dirname "$0")/.."
decompiler/fetch.sh
rm -rf dist/ShaderLoader
dotnet build src/ShaderLoader -c Release -nologo -v q --no-incremental -p:ContinuousIntegrationBuild=true "$@"
rm -f dist/ShaderLoader/*.pdb
dotnet tool restore
dotnet tool run tcli build --package-version "$(dotnet msbuild src/ShaderLoader -getProperty:Version)"
