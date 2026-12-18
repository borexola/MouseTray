#!/usr/bin/env bash
# Builds the Windows programs on Linux into artifacts/windows/, for a quick try of a change on a Windows PC.
# This is not what a release holds: the release's installer (.msi) is built on Windows by CI, where the programs
# can be compiled ahead of time. Built here they carry the .NET runtime inside them and use more memory.
set -euo pipefail
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo"
out="$repo/artifacts/windows"
rm -rf "$out"
dotnet test tests/MouseTray.Core.Tests -c Release --nologo -v q
for project in MouseTray.Daemon MouseTray.Gui; do
    dotnet publish "src/$project" -c Release -r win-x64 --self-contained -p:PublishAot=false -p:PublishSingleFile=true \
        -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$out" --nologo -v q
done
rm -f "$out"/*.pdb
ls -la "$out"
