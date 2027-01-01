<p align="center"><img src="assets/logo.svg" width="96" height="96" alt="Sector logo"></p>

<h1 align="center">Sector</h1>

<p align="center"><b>Turn your big screen into several screens: every maximized window stays in its own zone.</b><br>
For Windows 11 (Linux, X11, KDE Plasma 6 or GNOME: <a href="docs/configuration.md#linux">preview</a>). Free, portable, nothing to install.<br>
<b>English</b> · <a href="README.fr.md">Français</a></p>

<p align="center"><a href="https://github.com/GuloLab/Sector/releases/latest"><b>Download the latest version</b></a></p>

![The Sector window: three screens, each split into four numbered zones](assets/screenshot-home-en.png)

## Why Sector?

On a wide screen, maximizing a window makes it spill over the whole screen. You end up resizing everything by
hand, again and again. Sector splits each screen into **zones**, and a maximized window only fills its own.

- Browser on the left, editor on the right: click Maximize and each one stays in its place.
- A full-screen video (`F11`) fills its zone, not the whole screen.
- Several screens? Each one has its own layout, remembered even when you unplug a screen.
- Need the whole screen for a moment? One shortcut, then the same one to go back.

The app speaks English, French, German, Spanish, Portuguese, Italian, Russian, Arabic, Hindi and Chinese. It
follows the Windows display language; you can change it in *Options*.

## Try it in one minute

1. [Download the Windows installer](https://github.com/GuloLab/Sector/releases/latest) (`Sector-*-win-x64-setup.exe`, ~3.2 MiB) or the portable zip, then launch `Sector.exe` (standalone native binary, ~4.4 MiB, no .NET runtime required).
2. The Sector window opens, and an icon appears near the clock (under the ^ arrow if it is hidden). Each screen is
   now split into **4 zones**. Closing the window does not stop Sector.
3. Drag a window while holding `Shift`: the zones appear. Drop it on a zone: the window moves there.
4. Use the Sector window to pick another layout and adjust everything; double-click the icon to open it again.

To start it every time: Sector window → *Options* → *Start Sector with Windows*. It then stays near the
clock; to have it open its window too, turn off *Start minimized to the notification area*.

## Everyday use

All shortcuts use **`Ctrl` + `Alt` + `Windows`** held together, followed by a key.

- **Place a window with the mouse**: drag it while holding `Shift`, drop it on a zone. Add `Ctrl` while dragging
  to stretch it over several zones.
- **Maximize in zone**: Sector adds a button to the left of *Minimize*. One click fills the zone, a second
  click gives the window its size back. The Windows *Maximize* button still takes the whole screen.
- **Send a window with the keyboard**: `Ctrl+Alt+Win` + an arrow (neighbouring zone, even on the next screen) or
  a digit (zone number).
- **The whole screen, for a moment**: `Ctrl+Alt+Win+Enter` maximizes the window over the whole screen; the same
  shortcut puts it back in its zone.
- **Change the layout**: `Ctrl+Alt+Win+PgDn`, or click a thumbnail in *Screens and layouts*.

![The Screens and layouts page: a selected screen and eight ready-made layouts](assets/screenshot-layouts-en.png)

## All shortcuts

You can change them in the Sector window, *Shortcuts* page.

| Shortcut | What it does |
|---|---|
| `Ctrl+Alt+Win+Space` | Show the zones and their numbers (or click the icon) |
| `Ctrl+Alt+Win+M` | Maximize the window in its zone, or give it its size back |
| `Ctrl+Alt+Win+Enter` | Put the window on the whole screen, then back in its zone |
| `Ctrl+Alt+Win+Z` | Turn off the zones of the screen, then turn them back on |
| `Ctrl+Alt+Win+←` `→` `↑` `↓` | Send the window to the neighbouring zone |
| `Ctrl+Alt+Win+1` … `9` | Send the window to the zone with that number |
| `Ctrl+Alt+Win+S`, then an arrow | Swap the window with the one in the neighbouring zone |
| `Ctrl+Alt+Win+N` | Switch to the next window in the same zone |
| `Ctrl+Alt+Win+PgDn` / `PgUp` | Next / previous layout |

## And also

- **Your own layouts**: an editor lets you split, resize and merge zones with the mouse.
- **App rules**: always open your mail app in zone 2, or leave an app alone.
- **Workspaces**: save where all your windows are and get it back with one click or a shortcut.
- **Wallpapers** (Windows): one image per screen, per zone, or a single one across several screens, with cropping,
  colours and slideshows, or NASA's picture of the day. Profiles can follow the time, the Windows theme or your screens.
  Your previous wallpaper comes back when you turn this off.
- **Gap between zones**: adjustable; at 0, windows touch each other with no line in between.

## Good to know

- **Full-screen games**: Sector cannot contain them and leaves them alone.
- **Apps run as administrator**: Windows does not allow moving them. Turn on *Options* → *Start as
  administrator* if you use them often; `Sector.exe` must then be in `C:\Program Files\Sector`.
- **Window too big for its zone** (minimum size set by the app): it is centered in the zone.
- **The "Maximize in zone" button hides an icon** in some apps (Discord, Steam, VS Code…): right-click the button
  → *Don't show this button for this app*.
- **Updates**: *Options* → *Check for a new version*. Nothing is downloaded or installed without your click;
  Sector checks the file, replaces itself and reopens with your settings. It can also check once a day at
  startup: this is off until you turn it on. Version 1.4.1 and older do not have this button: download the next
  version by hand.
- **Privacy**: no account, no statistics. Sector only connects to GitHub, for these
  updates, and to the wallpaper site if you choose an online image.
- **Your settings** are in `%APPDATA%\Sector`. To uninstall: turn off starting with Windows (and as
  administrator), quit Sector, then delete the zip folder, `%APPDATA%\Sector` and
  `%LOCALAPPDATA%\Sector`.

## Going further

- [Detailed guide and configuration](docs/configuration.md) (in French): every page of the window, the Maximize
  button in detail, the editor, the `config.json` file, the command line, all known limits.
- [Architecture](ARCHITECTURE.md) (in French): how the code is organized.
- [Changelog](CHANGELOG.md) (in French).

## Building from source

Requirements: Windows 11 x64, Rust stable (`cargo`), and optionally Inno Setup 6 for the installer. Run `.\scripts\build.ps1 -Installer`: it runs `clippy`, unit tests, builds `publish\Sector.exe` (standalone native binary with static CRT), and compiles `target\installer\Sector-2.0.0-win-x64-setup.exe`.

```
crates/sector-core       pure logic (zones, layouts, configuration, i18n, updates, wallpaper math)
crates/sector-engine     engine, hotkeys, drag detector, wallpaper service, platform traits
crates/sector            Windows daemon (windows-rs + ephemeral WRY/WebView2 UI) & Linux daemon (x11rb/zbus + ephemeral X11 UI)
installer/sector.iss     Windows installer (Inno Setup 6)
src/, tests/             legacy .NET 10 implementation (kept until sign-off)
scripts/                 build.ps1, test-vm.ps1, test-linux.ps1, smoke-test.ps1, app-test.ps1, update-test.ps1, wallpaper-test.ps1, junction-test.ps1, startup-test.ps1, caption-test.ps1, installer-test.ps1, x11-test.py, kwin-test.py, gnome-test.py
```

On Linux, with Rust stable:

```
cargo build --release -p sector
./target/release/Sector
```

`python3 scripts/x11-test.py target/release openbox` tests that version in an invisible X server (packages `xvfb`, `dbus`,
`openbox`, `python3-xlib` and `x11-xserver-utils`). `python3 scripts/kwin-test.py publish/linux` does the same in an invisible KDE
Plasma 6 session, and `python3 scripts/gnome-test.py publish/linux` in an invisible GNOME Shell (packages listed at
the top of each script).

Translations live in `src/Sector.Core/i18n/<language>.json` (French text → translation); a unit test checks
that every text of the app is translated in every language.

`scripts\test-vm.ps1` runs the real-desktop tests in an invisible virtual machine (Windows Sandbox, to be enabled in
Windows Features), so you can keep working. Run directly, `scripts\smoke-test.ps1` takes over keyboard and mouse for
about 25 seconds, unless you add `-Silent`; `scripts\app-test.ps1` only sends messages, but opens apps on screen.

## Support

A question or a problem? Write to [sector@gulolab.fr](mailto:sector@gulolab.fr).

## License

[GNU GPL v3](LICENSE) © 2026 GuloLab ([gulolab@gulolab.fr](mailto:gulolab@gulolab.fr)).
