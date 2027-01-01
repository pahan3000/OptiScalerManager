# Build OptiScalerInjector and pack a Playnite extension (.pext).
# Usage (from the project folder):
#   .\pack.ps1
#   .\pack.ps1 -Configuration Release
#   .\pack.ps1 -NoInstall        (only build the .pext, do not touch Playnite)
#
# By default the new build is also installed into Playnite: Playnite is closed, the extension folder is
# overwritten with the contents of the new .pext, and Playnite is started again. Dragging a .pext onto a
# running Playnite leaves the old OptiScalerInjector.dll in place (the running copy is locked), which is
# why this is done while Playnite is closed.
#
# Requires Tools\7za.exe next to this script (or pass -SevenZipPath).

param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$SevenZipPath = "",
    [switch]$NoInstall
)

$ErrorActionPreference = "Stop"

# Resolve project root even if invoked via absolute path / different cwd
$Root = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = Split-Path -Parent $MyInvocation.MyCommand.Path
}
if ([string]::IsNullOrWhiteSpace($Root)) {
    $Root = (Get-Location).Path
}
$Root = (Resolve-Path $Root).Path

Write-Host "Project root: $Root" -ForegroundColor DarkGray

$Project = Join-Path $Root "OptiScalerInjector.csproj"
$Yaml    = Join-Path $Root "extension.yaml"
$OutDir  = Join-Path $Root "bin\$Configuration"
$DistDir = Join-Path $Root "dist"

if (-not (Test-Path $Project)) {
    throw "OptiScalerInjector.csproj not found in $Root"
}

# ---------- locate 7za.exe ----------
function Find-SevenZa {
    param([string]$Explicit)

    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        $candidates += $Explicit
    }
    $candidates += @(
        (Join-Path $Root "Tools\7za.exe"),
        (Join-Path $Root "7za.exe"),
        (Join-Path $OutDir "Tools\7za.exe"),
        (Join-Path $OutDir "7za.exe"),
        (Join-Path $Root "bin\Debug\Tools\7za.exe"),
        (Join-Path $Root "bin\Release\Tools\7za.exe")
    )

    foreach ($c in $candidates) {
        if ([string]::IsNullOrWhiteSpace($c)) { continue }
        try {
            if (Test-Path -LiteralPath $c) {
                $item = Get-Item -LiteralPath $c
                if ($item.Length -gt 100000) {  # real 7za is ~1.2 MB
                    return $item.FullName
                }
            }
        } catch { }
    }
    return $null
}

$sevenZa = Find-SevenZa -Explicit $SevenZipPath
if (-not $sevenZa) {
    Write-Host ""
    Write-Host "ERROR: 7za.exe not found." -ForegroundColor Red
    Write-Host "Put 7za.exe here:" -ForegroundColor Yellow
    Write-Host "  $(Join-Path $Root 'Tools\7za.exe')" -ForegroundColor Yellow
    Write-Host "Or run:  .\pack.ps1 -SevenZipPath 'C:\path\to\7za.exe'" -ForegroundColor Yellow
    throw "Missing 7za.exe"
}

Write-Host "Using 7za.exe: $sevenZa ($([math]::Round((Get-Item $sevenZa).Length/1KB)) KB)" -ForegroundColor Cyan

# ---------- version / name ----------
$version = "0.0.0"
$id = "optiscaler_injector"
if (Test-Path $Yaml) {
    foreach ($line in Get-Content $Yaml) {
        if ($line -match '^\s*Version:\s*(.+)\s*$') { $version = $Matches[1].Trim() }
        if ($line -match '^\s*Id:\s*(.+)\s*$')      { $id = $Matches[1].Trim() }
    }
}
$versionSafe = $version -replace '[^\w\.\-]', '_'
$pextName = "optiscaler_manager_${versionSafe}.pext"

# ---------- build ----------
# WPF XAML is compiled to BAML under obj. ZIP extraction can preserve an old
# XAML timestamp, making dotnet build incorrectly reuse stale BAML. Clear all
# intermediates so the current XAML is always compiled into the plugin.
$objDir = Join-Path $Root "obj"
if (Test-Path -LiteralPath $objDir) {
    Write-Host "Clearing stale build intermediates (including WPF/BAML)..." -ForegroundColor Yellow
    Remove-Item -LiteralPath $objDir -Recurse -Force
}

Write-Host "Building $Configuration..." -ForegroundColor Cyan
dotnet build $Project -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$dll = Join-Path $OutDir "OptiScalerInjector.dll"
if (-not (Test-Path $dll)) {
    throw "Output DLL not found: $dll"
}

# ---------- stage ----------
$Stage = Join-Path $env:TEMP ("OptiScalerInjector_pack_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $Stage -Force | Out-Null

try {
    Copy-Item -LiteralPath $dll -Destination $Stage -Force
    Copy-Item -LiteralPath $Yaml -Destination (Join-Path $Stage "extension.yaml") -Force

    # Extra dependency DLLs
    Get-ChildItem -LiteralPath $OutDir -Filter "*.dll" -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -notin @("OptiScalerInjector.dll", "Playnite.SDK.dll") } |
        ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $Stage -Force }

    # --- ALWAYS pack 7za in Tools\ AND at root (runtime looks in both places) ---
    $stageTools = Join-Path $Stage "Tools"
    New-Item -ItemType Directory -Path $stageTools -Force | Out-Null
    Copy-Item -LiteralPath $sevenZa -Destination (Join-Path $stageTools "7za.exe") -Force
    Copy-Item -LiteralPath (Join-Path $Root "Tools\7-Zip-License.txt") -Destination $stageTools -Force
    Copy-Item -LiteralPath $sevenZa -Destination (Join-Path $Stage "7za.exe") -Force

    if (-not (Test-Path (Join-Path $stageTools "7za.exe"))) {
        throw "Failed to copy 7za.exe into stage Tools\"
    }
    if (-not (Test-Path (Join-Path $Stage "7za.exe"))) {
        throw "Failed to copy 7za.exe into stage root"
    }

    Write-Host "Staged files:" -ForegroundColor DarkGray
    Get-ChildItem -LiteralPath $Stage -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($Stage.Length).TrimStart('\','/')
        Write-Host ("  {0,-40} {1,8:N0} bytes" -f $rel, $_.Length) -ForegroundColor DarkGray
    }

    # Optional assets
    foreach ($extra in @("icon.png", "Resources", "Localization")) {
        $src = Join-Path $OutDir $extra
        if (-not (Test-Path $src)) { $src = Join-Path $Root $extra }
        if (Test-Path $src) {
            if ((Get-Item $src).PSIsContainer) {
                Copy-Item -LiteralPath $src -Destination (Join-Path $Stage $extra) -Recurse -Force
            } else {
                Copy-Item -LiteralPath $src -Destination $Stage -Force
            }
        }
    }

    $sdk = Join-Path $Stage "Playnite.SDK.dll"
    if (Test-Path $sdk) { Remove-Item -LiteralPath $sdk -Force }

    if (-not (Test-Path $DistDir)) {
        New-Item -ItemType Directory -Path $DistDir -Force | Out-Null
    }

    $pextPath = Join-Path $DistDir $pextName
    if (Test-Path $pextPath) { Remove-Item -LiteralPath $pextPath -Force }

    # Prefer .NET ZipFile (preserves folder structure)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $Stage,
        $pextPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)

    # Verify
    $zip = [System.IO.Compression.ZipFile]::OpenRead($pextPath)
    try {
        $entryNames = @($zip.Entries | ForEach-Object { $_.FullName })
        Write-Host "PEXT entries:" -ForegroundColor DarkGray
        $entryNames | ForEach-Object { Write-Host "  $_" -ForegroundColor DarkGray }

        $hasTools = $entryNames | Where-Object { $_ -replace '\\','/' -match '(?i)(^|/)Tools/7za\.exe$' }
        $hasRoot  = $entryNames | Where-Object { $_ -replace '\\','/' -match '(?i)^7za\.exe$' }

        if (-not $hasTools -and -not $hasRoot) {
            throw "Pack verification failed: no 7za.exe entry in $pextPath"
        }
        Write-Host "Verified: 7za.exe is inside the .pext" -ForegroundColor Green
    }
    finally {
        $zip.Dispose()
    }

    Write-Host ""
    Write-Host "Packed: $pextPath" -ForegroundColor Green
    Write-Host ("Size:   {0:N1} MB" -f ((Get-Item $pextPath).Length / 1MB)) -ForegroundColor DarkGray
}
finally {
    if (Test-Path $Stage) {
        Remove-Item -LiteralPath $Stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---------- install into Playnite ----------
if ($NoInstall) {
    Write-Host ""
    Write-Host "Skipped install (-NoInstall). Close Playnite, then install $pextPath." -ForegroundColor Yellow
    return
}

$playniteNames = @("Playnite.DesktopApp", "Playnite.FullscreenApp")
$running = @(Get-Process -Name $playniteNames -ErrorAction SilentlyContinue)
$playniteExe = $null
foreach ($proc in $running) {
    try { if ($proc.Path) { $playniteExe = $proc.Path } } catch { }
    if (-not [string]::IsNullOrWhiteSpace($playniteExe)) { break }

    # Get-Process.Path can be unavailable across elevation boundaries; CIM is a fallback.
    try {
        $processInfo = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId = $($proc.Id)" -ErrorAction Stop
        if (-not [string]::IsNullOrWhiteSpace($processInfo.ExecutablePath)) {
            $playniteExe = $processInfo.ExecutablePath
            break
        }
    } catch { }
}

# If Playnite was already closed, find a standard install so the builder can still
# launch it after installation. A running portable instance is handled above.
if ([string]::IsNullOrWhiteSpace($playniteExe)) {
    $playniteCandidates = @()
    if ($env:LOCALAPPDATA) {
        $playniteCandidates += (Join-Path $env:LOCALAPPDATA "Playnite\Playnite.DesktopApp.exe")
        $playniteCandidates += (Join-Path $env:LOCALAPPDATA "Programs\Playnite\Playnite.DesktopApp.exe")
    }
    if ($env:ProgramFiles) { $playniteCandidates += (Join-Path $env:ProgramFiles "Playnite\Playnite.DesktopApp.exe") }
    $programFilesX86 = [Environment]::GetFolderPath("ProgramFilesX86")
    if ($programFilesX86) { $playniteCandidates += (Join-Path $programFilesX86 "Playnite\Playnite.DesktopApp.exe") }

    foreach ($keyPath in @(
        "Registry::HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\App Paths\Playnite.DesktopApp.exe",
        "Registry::HKEY_LOCAL_MACHINE\Software\Microsoft\Windows\CurrentVersion\App Paths\Playnite.DesktopApp.exe",
        "Registry::HKEY_LOCAL_MACHINE\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\Playnite.DesktopApp.exe"
    )) {
        try {
            $key = Get-Item -LiteralPath $keyPath -ErrorAction Stop
            $registeredPath = [Environment]::ExpandEnvironmentVariables([string]$key.GetValue(""))
            if (-not [string]::IsNullOrWhiteSpace($registeredPath)) { $playniteCandidates += $registeredPath.Trim('"') }
        } catch { }
    }

    foreach ($candidate in $playniteCandidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $playniteExe = (Resolve-Path -LiteralPath $candidate).Path
            break
        }
    }
}

# Portable Playnite keeps its extensions next to the exe; the installed one uses %APPDATA%.
$extRoot = Join-Path $env:APPDATA "Playnite\Extensions"
if ($playniteExe) {
    $exeDir = Split-Path -Parent $playniteExe
    if (Test-Path -LiteralPath (Join-Path $exeDir "portable.dat")) { $extRoot = Join-Path $exeDir "Extensions" }
}
$target = Join-Path $extRoot $id

if ($running.Count -gt 0) {
    Write-Host "Closing Playnite..." -ForegroundColor Cyan
    foreach ($proc in $running) { try { [void]$proc.CloseMainWindow() } catch { } }
    $deadline = (Get-Date).AddSeconds(10)
    while ((Get-Process -Name $playniteNames -ErrorAction SilentlyContinue) -and ((Get-Date) -lt $deadline)) {
        Start-Sleep -Milliseconds 300
    }
    Get-Process -Name $playniteNames -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Seconds 1
}

Write-Host "Installing into $target" -ForegroundColor Cyan
New-Item -ItemType Directory -Path $target -Force | Out-Null
$tmpZip = Join-Path $env:TEMP ("optiscaler_injector_install_" + [Guid]::NewGuid().ToString("N") + ".zip")
try {
    Copy-Item -LiteralPath $pextPath -Destination $tmpZip -Force
    Expand-Archive -LiteralPath $tmpZip -DestinationPath $target -Force
}
finally {
    Remove-Item -LiteralPath $tmpZip -Force -ErrorAction SilentlyContinue
}

$builtHash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
$installedHash = (Get-FileHash -LiteralPath (Join-Path $target "OptiScalerInjector.dll") -Algorithm SHA256).Hash
if ($builtHash -ne $installedHash) {
    throw "Installed OptiScalerInjector.dll does not match the build. Close everything that uses Playnite and run pack.ps1 again."
}
Write-Host "Installed and verified (version $version)." -ForegroundColor Green

if ($playniteExe) {
    Write-Host "Starting Playnite..." -ForegroundColor Cyan
    # Explorer starts it with normal rights, even when this script runs as administrator.
    Start-Process -FilePath explorer.exe -ArgumentList "`"$playniteExe`""
}
else {
    Write-Host "Playnite was not running. Start it to load the new build." -ForegroundColor Yellow
}
