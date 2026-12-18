#!/usr/bin/env bash
# Builds the Windows programs on Linux and packs them with their installer:
#   artifacts/windows/                the two programs, the icon and install.ps1
#   artifacts/MouseTray-windows.zip   the same, to carry to a Windows PC
# On the Windows PC: unpack, then in PowerShell:  powershell -ExecutionPolicy Bypass -File install.ps1
#
# Built here they carry the .NET runtime inside them, since compiling ahead of time for Windows needs Windows.
set -euo pipefail
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo"
out="$repo/artifacts/windows"
rm -rf "$out" "$repo/artifacts/MouseTray-windows.zip"
dotnet test tests/MouseTray.Core.Tests -c Release --nologo -v q
for project in MouseTray.Daemon MouseTray.Gui; do
    dotnet publish "src/$project" -c Release -r win-x64 --self-contained -p:PublishAot=false -p:PublishSingleFile=true \
        -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$out" --nologo -v q
done
rm -f "$out"/*.pdb
cp build/install.ps1 "$out/"
cp assets/icons/mousetray.ico "$out/"
(cd "$out" && python3 -I -m zipfile -c "$repo/artifacts/MouseTray-windows.zip" ./*)
ls -la "$out" "$repo/artifacts/MouseTray-windows.zip"
