# Runs in the Windows test VM (see build/vm/run.sh). Tries the installer as a user would get it, saves
# pictures of what shows, and removes everything again. There is no Logitech device in the VM.
$ErrorActionPreference = 'Continue'
$src = '__STAGE__'
$t = 'C:\Temp\mousetray-test'
$out = "$src\out"
$app = Join-Path $env:LOCALAPPDATA 'Programs\MouseTray'
Remove-Item $t -Recurse -Force -ErrorAction SilentlyContinue
New-Item $t, $out -ItemType Directory -Force | Out-Null
Copy-Item "$src\MouseTray.msi" $t
function Msi($arguments) { $p = Start-Process msiexec -ArgumentList $arguments -Wait -PassThru; "  msiexec exit $($p.ExitCode)" }
function Listed { @(Get-Package -Name MouseTray -ProviderName msi -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name) $($_.Version)" }) -join '; ' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y); [DllImport("user32.dll")] public static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid); [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr w, int how); [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr w);'
# A real click of a mouse button at a place on the screen (2/4: left down/up, 8/16: right).
function Click($x, $y, $down, $up) { [W.U]::SetCursorPos($x, $y) | Out-Null; Start-Sleep -Milliseconds 200; [W.U]::mouse_event($down, 0, 0, 0, [UIntPtr]::Zero); [W.U]::mouse_event($up, 0, 0, 0, [UIntPtr]::Zero) }
function Shot($name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0, 0, 0, 0, $bmp.Size)
    $bmp.Save("$t\$name.png"); Copy-Item "$t\$name.png" $out -Force; $g.Dispose(); $bmp.Dispose()
}
function Say($exe, $arguments) {
    $p = Start-Process $exe -ArgumentList $arguments -NoNewWindow -Wait -PassThru -RedirectStandardOutput "$t\o.txt" -RedirectStandardError "$t\e.txt"
    "  exit $($p.ExitCode)"; Get-Content "$t\o.txt", "$t\e.txt" | ForEach-Object { "  | $_" }
}
function Mine($name) { @(Get-Process $name -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" -or $_.Path -like "$t\*" }) }
function RunValue { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -ErrorAction SilentlyContinue).MouseTray }

"windows: $((Get-CimInstance Win32_OperatingSystem).Caption), user $env:USERNAME, session $((Get-Process -Id $PID).SessionId)"
if (Test-Path "$src\MouseTray-old.msi") {
    Copy-Item "$src\MouseTray-old.msi" $t
    "--- an older version first, then the update over it while it runs"
    Msi "/i `"$t\MouseTray-old.msi`" /qn /norestart"
    Start-Sleep 3
    "old one: listed '$(Listed)', tray app running $((Mine mousetray).Count)"
    Say "$app\mousetray.exe" '--version'
    "  waiting for its own first look for a newer release (45 s after it starts)"
    Start-Sleep 58; Shot 'update-notice'
    "  kept by the tray app's own check: $((Get-Content "$env:APPDATA\MouseTray\update.txt" -ErrorAction SilentlyContinue) -join ' | ')"
    "  what the old version learns from GitHub when asked by hand:"
    Say "$app\mousetray-gui.exe" '--check-update'
    "  kept: $((Get-Content "$env:APPDATA\MouseTray\update.txt" -ErrorAction SilentlyContinue) -join ' | ')"
    '{"LowPercent":33}' | Set-Content "$env:APPDATA\MouseTray\settings.json" -Encoding ASCII
}
"--- install (quiet, as this user, no elevation asked for by the installer)"
Msi "/i `"$t\MouseTray.msi`" /qn /norestart /l*v `"$t\install.log`""
Start-Sleep 4
"files: $((Get-ChildItem $app -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) -join ', ')"
"start menu entry: $(Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) 'MouseTray.lnk'))"
"run key: $(RunValue)"
"settings folder: $(Test-Path "$env:APPDATA\MouseTray")"
"listed in Installed apps: $(Listed)"
if (Test-Path "$t\MouseTray-old.msi") { "settings kept through the update: $((Get-Content "$env:APPDATA\MouseTray\settings.json" -ErrorAction SilentlyContinue) -join '')" }
"--- version";  Say "$app\mousetray.exe" '--version'
"--- hid";      Say "$app\mousetray.exe" '--hid'
"--- status";   Say "$app\mousetray.exe" '--status --paths'
"--- update check, as if this were version 0.0.1, then as the version it is"
Say "$app\mousetray-gui.exe" '--check-update 0.0.1'
"  kept: $((Get-Content "$env:APPDATA\MouseTray\update.txt" -ErrorAction SilentlyContinue) -join ' | ')"
Say "$app\mousetray-gui.exe" '--check-update'
"  kept: $((Get-Content "$env:APPDATA\MouseTray\update.txt" -ErrorAction SilentlyContinue) -join ' | ')"
$p = Mine mousetray
"tray app running: $($p.Count), memory $([int]($p[0].WorkingSet64 / 1MB)) MB (private $([int]($p[0].PrivateMemorySize64 / 1MB)) MB)"
Start-Process "$app\mousetray.exe"; Start-Sleep 2
"after starting it a second time: $((Mine mousetray).Count) running"

$cpu = (Mine mousetray)[0].TotalProcessorTime.TotalMilliseconds
'{"LowPercent":25,"TrayIcon":"outline"}' | Set-Content "$env:APPDATA\MouseTray\settings.json" -Encoding ASCII
Start-Sleep 5
$p = Mine mousetray
"after a settings change and 5 s idle: running $($p.Count), processor time used $([int]($p[0].TotalProcessorTime.TotalMilliseconds - $cpu)) ms"
Shot 'tray-no-device'

"--- autostart switch"
Say "$app\mousetray.exe" '--autostart off'; "run key: $(RunValue)"
Say "$app\mousetray.exe" '--autostart on';  "run key: $(RunValue)"
"--- watch (no device here: it must still run and save its file)"
Say "$app\mousetray.exe" '--watch 5' | ForEach-Object { $_ -replace 'Users\\[^\\]+', 'Users\<user>' }
"watch file saved: $(Test-Path "$env:TEMP\mousetray-watch.txt")"; Remove-Item "$env:TEMP\mousetray-watch.txt" -Force -ErrorAction SilentlyContinue

"--- demo (made-up mouse at 15%)"
Mine mousetray | Stop-Process -Force; Start-Sleep 1
Remove-Item "$env:APPDATA\MouseTray\settings.json" -Force
$before = [W.U]::GetForegroundWindow()
Start-Process "$app\mousetray.exe" '--demo'
Start-Sleep -Milliseconds 3600; Shot 'demo-prompt'
Start-Sleep -Milliseconds 2700; Shot 'demo-pill'
"pill processes while it shows: $(@(Mine mousetray-gui).Count); the window in front changed: $($before -ne [W.U]::GetForegroundWindow())"
Start-Sleep -Milliseconds 2700
"pill processes afterwards: $(@(Mine mousetray-gui).Count)"
# Right-click the tray icon the way a person does. Windows keeps a new icon in the overflow: open that (the arrow
# left of the network icon), where ours is the first one. The places are those of this VM's 1280x800 screen.
$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
Click ($b.Width - 194) ($b.Height - 24) 2 4
Start-Sleep -Milliseconds 1200
Click ($b.Width - 234) ($b.Height - 85) 8 16
Start-Sleep -Milliseconds 1200; Shot 'demo-menu'
Click 300 300 2 4
Mine mousetray | Stop-Process -Force

"--- window"
$p = Start-Process "$app\mousetray-gui.exe" -ArgumentList '--screenshots', "$t\shots" -PassThru
if (-not $p.WaitForExit(60000)) { "  the picture run did not end"; $p | Stop-Process -Force } else { "  picture run exit $($p.ExitCode)" }
Copy-Item "$t\shots\*.png" $out -Force -ErrorAction SilentlyContinue
"  pictures: $((Get-ChildItem "$t\shots" -ErrorAction SilentlyContinue | ForEach-Object { $_.Name }) -join ', ')"
Start-Process "$app\mousetray-gui.exe"; Start-Sleep 5
Start-Process "$app\mousetray-gui.exe"; Start-Sleep 2
$p = Mine mousetray-gui
"window processes after starting it twice: $($p.Count), memory $([int]($p[0].WorkingSet64 / 1MB)) MB"
Shot 'window'
# Starting it again must bring the open window to the front: minimised first, then behind another window.
function FrontName { $id = 0; [W.U]::GetWindowThreadProcessId([W.U]::GetForegroundWindow(), [ref]$id) | Out-Null; (Get-Process -Id $id -ErrorAction SilentlyContinue).ProcessName }
[W.U]::ShowWindow($p[0].MainWindowHandle, 6) | Out-Null; Start-Sleep 2
Start-Process "$app\mousetray-gui.exe"; Start-Sleep 4
"minimised, then started again: still minimised $([W.U]::IsIconic($p[0].MainWindowHandle)), in front: $(FrontName)"
$other = Start-Process notepad -PassThru; Start-Sleep 4
"another window opened, in front: $(FrontName)"
Start-Process "$app\mousetray-gui.exe"; Start-Sleep 4
"started again: in front: $(FrontName), window processes $(@(Mine mousetray-gui).Count)"
$other | Stop-Process -Force
$p | Stop-Process -Force

"--- install again over itself, with the tray app running (what an update does)"
Start-Process "$app\mousetray.exe"; Start-Sleep 2
Msi "/i `"$t\MouseTray.msi`" /qn /norestart"
Start-Sleep 3
"after it: tray app running $((Mine mousetray).Count), listed: $(Listed)"

"--- remove, with the tray app and the window running"
Start-Process "$app\mousetray-gui.exe"; Start-Sleep 4
Msi "/x `"$t\MouseTray.msi`" /qn /norestart"
Start-Sleep 2
Get-ChildItem 'HKCU:\Control Panel\NotifyIconSettings' -ErrorAction SilentlyContinue | Where-Object { (Get-ItemProperty $_.PSPath).ExecutablePath -like '*mousetray.exe' } | Remove-Item -Recurse -Force
Remove-Item "$env:APPDATA\MouseTray" -Recurse -Force -ErrorAction SilentlyContinue
Set-Location C:\; Remove-Item $t -Recurse -Force -ErrorAction SilentlyContinue
"left behind: listed '$(Listed)', programs $(Test-Path $app), start menu entry $(Test-Path (Join-Path ([Environment]::GetFolderPath('Programs')) 'MouseTray.lnk')), run key '$(RunValue)', settings $(Test-Path "$env:APPDATA\MouseTray"), test folder $(Test-Path $t), processes $(@(Get-Process mousetray, mousetray-gui -ErrorAction SilentlyContinue).Count)"
