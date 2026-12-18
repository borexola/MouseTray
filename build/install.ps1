# Installs MouseTray for the current Windows user. No administrator rights needed.
#   install.ps1            copy the two programs, add a Start menu entry, start at login, start the tray app
#   install.ps1 -Remove    stop it and remove all of that (settings and profile backups stay)
# Run it from the folder that holds mousetray.exe and mousetray-gui.exe (the folder package-windows.sh makes).
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:LOCALAPPDATA 'Programs\MouseTray'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'MouseTray.lnk'

function Stop-MouseTray {
    Get-Process mousetray, mousetray-gui -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" } | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}

if ($Remove) {
    if (Test-Path "$app\mousetray.exe") { & "$app\mousetray.exe" --autostart off | Out-Null }
    Stop-MouseTray
    Remove-Item $app -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $shortcut -Force -ErrorAction SilentlyContinue
    "Removed. Settings and profile backups are still in $env:APPDATA\MouseTray."
    exit 0
}

foreach ($file in 'mousetray.exe', 'mousetray-gui.exe') {
    if (-not (Test-Path (Join-Path $PSScriptRoot $file))) { throw "$file is not next to this script" }
}
Stop-MouseTray
New-Item $app -ItemType Directory -Force | Out-Null
Copy-Item (Join-Path $PSScriptRoot 'mousetray.exe'), (Join-Path $PSScriptRoot 'mousetray-gui.exe') $app -Force
if (Test-Path (Join-Path $PSScriptRoot 'mousetray.ico')) { Copy-Item (Join-Path $PSScriptRoot 'mousetray.ico') $app -Force }

$link = (New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
$link.TargetPath = "$app\mousetray-gui.exe"
$link.WorkingDirectory = $app
$link.Description = 'Mouse battery, DPI and buttons'
if (Test-Path "$app\mousetray.ico") { $link.IconLocation = "$app\mousetray.ico" }
$link.Save()

& "$app\mousetray.exe" --autostart on | Out-Null
Start-Process "$app\mousetray.exe"
"Installed in $app. The tray app is running and starts at login; open the window from its icon or the Start menu."
