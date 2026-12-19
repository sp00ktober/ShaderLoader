#!/usr/bin/env bash
# Fetches the decompiler, builds the plugin (dist/ShaderLoader), the sample mod (dist/ShaderLoaderSample), the tools and runs the tests.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
"$root/decompiler/fetch.sh"
for project in "$root"/src/*/*.csproj "$root"/sample/*/*.csproj "$root"/tools/*/*.csproj; do
  dotnet build "$project" -c Release -nologo -v q
done
dotnet test "$root/tests/ShaderLoader.Tests" -c Release -nologo
