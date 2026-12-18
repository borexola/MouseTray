#!/usr/bin/env bash
# Tries a Windows installer in a Windows test VM and brings back a report and pictures.
#   build/vm/run.sh <MouseTray-...-win-x64.msi> [timeout seconds]
# The installer comes from CI: gh run download <run> -n windows, or gh release download <tag> -p '*.msi'.
# Three things say where the VM is; set them in build/vm/local.env (not kept in git), one NAME=value a line:
#   VMJOB       a program that runs a PowerShell file in the VM's desktop session and prints its output:
#               VMJOB <file.ps1> <timeout seconds>
#   STAGE_DIR   a folder on this computer that the VM can see
#   STAGE_UNC   the same folder as the VM sees it, such as \\host\share\mousetray
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
[[ -f "$here/local.env" ]] && source "$here/local.env"
: "${VMJOB:?set VMJOB (see the top of this file)}" "${STAGE_DIR:?set STAGE_DIR}" "${STAGE_UNC:?set STAGE_UNC}"
msi="${1:?give the installer file}"
stage="s$(date +%H%M%S)" # a new name each time: a Windows client caches folder listings
mkdir -p "$STAGE_DIR/$stage/out"
cp "$msi" "$STAGE_DIR/$stage/MouseTray.msi"
# OLD_MSI=<file>: install that older version first, so the run shows a real update.
[[ -n "${OLD_MSI:-}" ]] && cp "$OLD_MSI" "$STAGE_DIR/$stage/MouseTray-old.msi"
job="$(mktemp --suffix=.ps1)"
STAGE="$STAGE_UNC\\$stage" python3 -I -c 'import os,sys; sys.stdout.write(open(sys.argv[1]).read().replace("__STAGE__", os.environ["STAGE"]))' "$here/test.ps1" > "$job"
"$VMJOB" "$job" "${2:-600}"
rm -f "$job"
echo "pictures: $STAGE_DIR/$stage/out"
ls "$STAGE_DIR/$stage/out"
