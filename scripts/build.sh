#!/usr/bin/env bash
# Fetches the decompiler, builds the plugin (dist/ShaderLoader), the sample mod (dist/ShaderLoaderSample), the tools and runs the tests.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
"$root/decompiler/fetch.sh"
dotnet build "$root/ShaderLoader.slnx" -c Release -nologo -v q
dotnet test "$root/tests/ShaderLoader.Tests" -c Release -nologo --no-build
