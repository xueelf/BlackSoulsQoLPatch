#!/usr/bin/env bash
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

mkdir -p release
dotnet publish src/options.csproj -c Release -o artifacts/publish
mv -f artifacts/publish/BlackSoulsQoLPatch.exe release/
