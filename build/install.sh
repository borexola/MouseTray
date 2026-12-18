#!/usr/bin/env bash
# Builds MouseTray and installs it for the current user. No sudo.
#   build/install.sh            build, test, install, (re)start the tray app
#   build/install.sh --remove   stop it and remove everything it installed (settings and profile backups stay)
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
app="$HOME/.local/share/mousetray"
bin="$HOME/.local/bin"
desktop="$HOME/.local/share/applications/mousetray.desktop"
icons="$HOME/.local/share/icons/hicolor"
autostart="${XDG_CONFIG_HOME:-$HOME/.config}/autostart/mousetray.desktop"

stop() {
    pkill -TERM -x mousetray 2>/dev/null || true
    for _ in 1 2 3 4 5 6 7 8 9 10; do pgrep -x mousetray >/dev/null || return 0; sleep 0.2; done
}

if [[ "${1:-}" == "--remove" ]]; then
    stop
    pkill -TERM -x mousetray-gui 2>/dev/null || true
    rm -rf "$app"
    rm -f "$bin/mousetray" "$desktop" "$autostart" "$icons"/*/apps/mousetray.png
    echo "Removed. Settings and profile backups are still in ${XDG_CONFIG_HOME:-$HOME/.config}/MouseTray."
    exit 0
fi

cd "$repo"
out="$repo/artifacts/app"
rm -rf "$out"
dotnet test tests/MouseTray.Core.Tests -c Release --nologo -v q
dotnet publish src/MouseTray.Daemon -c Release -r linux-x64 -o "$out" --nologo -v q
dotnet publish src/MouseTray.Gui -c Release -r linux-x64 -o "$out" --nologo -v q
rm -f "$out"/*.pdb "$out"/*.dbg

stop
mkdir -p "$app" "$bin" "$(dirname "$desktop")" "$(dirname "$autostart")"
cp -f "$out"/* "$app"/
ln -sf "$app/mousetray" "$bin/mousetray"
for png in "$repo"/assets/icons/mousetray-*.png; do
    size="$(basename "$png" .png)"; size="${size#mousetray-}"
    mkdir -p "$icons/${size}x${size}/apps"
    cp -f "$png" "$icons/${size}x${size}/apps/mousetray.png"
done
gtk-update-icon-cache -q -t -f "$icons" 2>/dev/null || true

cat > "$desktop" <<ENTRY
[Desktop Entry]
Type=Application
Name=MouseTray
Comment=Mouse battery, DPI and buttons
Exec="$app/mousetray-gui"
Icon=mousetray
StartupWMClass=mousetray
Terminal=false
Categories=Settings;HardwareSettings;
ENTRY

cat > "$autostart" <<ENTRY
[Desktop Entry]
Type=Application
Name=MouseTray
Comment=Mouse battery in the tray
Exec="$app/mousetray"
Icon=mousetray
Terminal=false
NoDisplay=true
X-GNOME-Autostart-enabled=true
X-GNOME-Autostart-Delay=3
ENTRY

setsid "$app/mousetray" >/dev/null 2>&1 &
sleep 1
"$app/mousetray" --status || true
echo "Installed in $app; the tray app is running and starts at login."
