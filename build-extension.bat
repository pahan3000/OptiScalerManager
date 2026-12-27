@echo off
rem Builds the extension, packs dist\optiscaler_injector_<version>.pext and installs it into Playnite (needs the .NET SDK).
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0pack.ps1"
if errorlevel 1 (echo. & echo BUILD FAILED - send me the error above. & pause & exit /b 1)
echo.
echo Build and install completed. See above for Playnite launch status.
