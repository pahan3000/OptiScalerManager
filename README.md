# OptiScaler Manager

A [Playnite](https://playnite.link) extension that installs [OptiScaler](https://github.com/optiscaler/OptiScaler) into your games and manages it per game.

**Do not use it in online games with anti-cheat.**

## Features

- **Inject and remove** from the game menu. Removing restores the original game files from a backup.
- **Auto-inject** newly installed or added games, with DLSS / FSR / XeSS detection.
- **Upscaling:** default upscaler, FSR 4 modes and custom DLLs, HelixSR, sharpness and preset ratios.
- **Frame generation** input and output, plus Apex Neural Rendering (upscaling and frame generation).
- **Latency and FPS:** FPS limit, V-Sync, low latency and Reflex options.
- **Per game:** proxy DLL name, a settings panel, hotkeys. ReShade is handled only by ReShade Manager.
- **Downloads and updates:** OptiScaler stable and nightly, HelixSR and FSR 4 files.
- **Looks:** Follow Playnite (default), Steam, Steam Dark or Windows 11, with an optional glass effect.

## Install

1. Download the `.pext` file from [Releases](https://github.com/pahan3000/OptiScalerManager/releases/latest).
2. Drag it onto Playnite and restart Playnite.

The extension checks for new versions itself. Set how often under **Updates** in its settings.

## Use

1. Open the extension settings and download a build under **Downloads**.
2. Right-click a game > **OptiScaler** > **Inject OptiScaler**.
3. In the game, press **Insert** for the OptiScaler menu (default key).

If a game does not load it, change the proxy DLL from `dxgi.dll` to `winmm.dll`, `version.dll` or `dbghelp.dll`.

## Build

Needs Windows and the .NET SDK. Run `build-extension.bat`: it builds into `dist\`, installs and restarts Playnite.
To build without installing, run `.\pack.ps1 -NoInstall`.

## Credits

OptiScaler, HelixSR, FSR and DLSS belong to their authors. 7-Zip is included under its own license (`Tools\7-Zip-License.txt`).

## My other projects

- [Playnite Overlay 3000](https://github.com/pahan3000/PlayniteGameOverlay): in-game overlay for keyboard and controller
- [ReShade Manager](https://github.com/pahan3000/ReShadeManager): installs and manages ReShade per game
- [DXVK Manager](https://github.com/pahan3000/Playnite-DXVK-Manager): adds or removes DXVK per game
- [FPS Limiter 3000](https://github.com/pahan3000/fps-limiter-3000): per-game and global FPS limits
- [Darker Helium](https://github.com/pahan3000/Darker-Helium): dark desktop theme for Playnite
- [Morpheus](https://github.com/pahan3000/Morpheus): game launcher for Linux
