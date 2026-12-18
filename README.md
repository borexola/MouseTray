# MouseTray

A small tray app for Logitech mice on Linux and Windows. It shows the battery level in the tray, prompts you to
charge, and sets DPI steps and button bindings. Written in C# on .NET 10.

[![CI](https://github.com/borexola/MouseTray/actions/workflows/ci.yml/badge.svg)](https://github.com/borexola/MouseTray/actions/workflows/ci.yml) [Download the latest release](https://github.com/borexola/MouseTray/releases/latest)

![The MouseTray window on Linux: battery at 82%, DPI, report rate and the DPI step switcher](docs/screenshots/overview.png)

| DPI steps and report rate | Button bindings | Settings |
|---|---|---|
| ![DPI page with five DPI steps and the report rate](docs/screenshots/dpi.png) | ![Buttons page with the binding of each button](docs/screenshots/buttons.png) | ![Settings page with charge prompt levels and tray icon style](docs/screenshots/settings.png) |

| Pill when the DPI changes | Tray menu on Windows | Charge prompt on Windows |
|---|---|---|
| ![Pill showing 1600 DPI, the current step and 82% battery](docs/screenshots/pill.png) | ![Tray menu on Windows with a made-up mouse at 15%](docs/screenshots/windows-menu.png) | ![Windows notification: mouse battery low, 15%](docs/screenshots/windows-prompt.png) |

## What it does

- The tray icon is a mouse that fills with the charge level: green, amber at the low mark, red at the critical
  one, and a bolt while charging.
- The tray menu shows the device, the battery level with a dot in the same colour and a level bar, and the DPI
  steps to switch between.
- Charge prompts at 20% and 10% by default, repeated while the mouse keeps running down. Plugging it in takes the
  prompt away.
- A pill on the desktop when the DPI changes.
- A window for DPI steps, report rate and button bindings. They are stored in the mouse's onboard profile, so
  they work with no software running. Every write saves the old profile to a backup first, then reads the new
  one back to verify it.
- Two programs: `mousetray`, the tray app, is always on and uses about 9 MB of memory on Linux and about 12 MB
  on Windows. `mousetray-gui`, the window, runs only while it is open.

## Which devices

Logitech devices that speak HID++ 2.0, on a Lightspeed, Unifying or Bolt receiver, on a cable, or on Bluetooth.
What you get depends on the device:

| The device has | MouseTray gives |
|---|---|
| A battery report | Level in the tray and charge prompts ("about" if worked out from a voltage or coarse steps) |
| Adjustable DPI | The current DPI, and a slider to set it |
| Onboard profiles, formats 1 to 3 | DPI steps, report rate and button bindings |
| Newer onboard profiles, or none | Battery and DPI only; the profile is never touched |

## Install on Linux

Needs the kernel's `hid-logitech-dj` and `hid-logitech-hidpp` drivers (on stock kernels), read and write access
to the device's `hidraw` node (desktop distributions grant this to the logged-in user), and a tray that shows
StatusNotifierItem icons (on GNOME, the AppIndicator extension).

From a [release](https://github.com/borexola/MouseTray/releases) (x64, glibc 2.35 or newer, which is Ubuntu 22.04
and later), download `MouseTray-<version>-linux-x64.tar.gz` and run:

```bash
tar -xzf MouseTray-*-linux-x64.tar.gz
cd MouseTray-*-linux-x64
./install.sh
```

From source (needs the .NET 10 SDK and `gcc`), run `build/install.sh`; it runs the tests and builds first.

Both install into `~/.local/share/mousetray` with a `mousetray` link in `~/.local/bin`, and add an app list entry
and a login autostart entry. No sudo. `install.sh --remove` undoes it.

## Install on Windows

Windows 10 or 11, 64-bit. Download `MouseTray-<version>-win-x64.msi` from the
[latest release](https://github.com/borexola/MouseTray/releases/latest) and open it. It installs for the current
user only, with no administrator rights, adds a Start menu entry, starts at login and starts the tray app.

The installer is not signed, so Windows shows "Windows protected your PC": choose "More info", then "Run anyway".

To remove it: Settings, Apps, Installed apps, MouseTray, Uninstall. Settings and profile backups stay.

On Windows 11 a new tray icon goes into the overflow (the `^`); drag it onto the taskbar to keep it in view.
Logitech G HUB can run next to it, but both write to the same mouse, so change DPI steps and buttons in only one.

## Updating

The app asks GitHub once a day for the newest release. When there is one it shows a notification, a line in the
tray menu and a button in the window; each opens the release page. It can be turned off in Settings. Nothing but
the app's name and version is sent.

To update, install the newer version over the old one: open the new .msi on Windows, run the new `install.sh` on
Linux. Settings are kept.

## What has been tried

- Real hardware: one mouse, a G502 X LIGHTSPEED on its receiver, on Linux (Ubuntu 26.04, GNOME, Wayland).
- Windows: the installer from CI, in a Windows Server 2025 VM with no Logitech device. Tried there: install,
  install again over a running copy, removal with both programs open, start at login, one copy only, tray icon,
  prompt, pill, menu (with the made-up mouse of `mousetray --demo`) and the window. Talking to a real mouse on
  Windows has not been tried.
- Other mice, cable, Bluetooth, Unifying and Bolt receivers: written from the published protocol and checked
  only against made-up devices in the tests.

## Commands

| Command | What it does |
|---|---|
| `mousetray --status` | Prints each device's battery, DPI and profile state and exits. Run it first with a new device |
| `mousetray --autostart on\|off` | Sets starting at login |
| `mousetray --hid` | Windows: lists what Windows shows of each HID device, for a mouse that is not found |
| `mousetray --demo` | Windows: runs the tray with a made-up mouse |

## Limits

- Mice without onboard profiles get battery and DPI only.
- Profiles with per-axis DPI (newer formats) are shown as not editable.
- Macros and lighting are left as they are; they cannot be edited here.
- The window works on one device at a time: the first one that answers.

## License

Free for personal and other noncommercial use, under the [PolyForm Noncommercial License 1.0.0](LICENSE.md).
Commercial use needs a license from the author: ask by [opening an issue](https://github.com/borexola/MouseTray/issues).
