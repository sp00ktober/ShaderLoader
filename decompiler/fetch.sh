#!/usr/bin/env bash
# Clones USCSandbox at the pinned commit into decompiler/usc and applies patches/*.patch. Does nothing when the
# checkout already has that commit and these patches. The URL and commit are pinned here and nowhere else.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo=https://github.com/nesrak1/USCSandbox.git
commit=044bc319866ca2f7a570942cb55d74458de7e2c0
usc="$here/usc"
stamp="$commit $(cat "$here"/patches/*.patch | shasum -a 256 | cut -d' ' -f1)"
[[ "$(cat "$usc/.fetched" 2>/dev/null)" == "$stamp" ]] && exit 0
rm -rf "$usc"
git clone -q "$repo" "$usc"
git -C "$usc" checkout -q "$commit"
git -C "$usc" apply "$here"/patches/*.patch
echo "$stamp" >"$usc/.fetched"
