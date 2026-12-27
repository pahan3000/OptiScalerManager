# OptiScaler Injector

A [Playnite](https://playnite.link) extension that installs [OptiScaler](https://github.com/optiscaler/OptiScaler) into your games and manages it per game.

## Features

- Detects DLSS / FSR / XeSS support from the files a game ships, with optional auto-inject after install
- Per-game proxy DLL name, upscaler, FSR 4 mode, sharpness and hotkeys
- Downloads and updates OptiScaler (stable and nightly), HelixSR and FSR 4 DLLs
- Removal restores the original game files from a backup taken at the first injection
- Works alongside ReShade Manager and DXVK Manager

Do not inject into online games with anti-cheat.

## Usage

1. In the extension settings, set the OptiScaler folder or download a build under **Downloads**.
2. Right-click a game > **OptiScaler** > **Inject OptiScaler**.

`dxgi.dll` is the default proxy name. Some games need `winmm.dll`, `version.dll` or `dbghelp.dll`; set that per game.

## Building

Needs Windows and the .NET SDK. Run `build-extension.bat`: it builds, packs the extension into `dist\`,
installs it and restarts Playnite. To only build and pack, run `.\pack.ps1 -NoInstall`.

## Third-party

`Tools\7za.exe` is 7-Zip, under its own license (`Tools\7-Zip-License.txt`).
OptiScaler, HelixSR, FSR and DLSS belong to their authors.
